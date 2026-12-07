using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using Microsoft.Win32;
using CleanOptimize.Core.Rules;

namespace CleanOptimize.Core.Networking;

public sealed class WindowsDnsPlatform : IDnsPlatform
{
    public DnsAdapter[] GetAdapters()
    {
        var result = new List<DnsAdapter>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211) ||
                !Guid.TryParse(adapter.Id, out var id)) continue;
            try
            {
                var properties = adapter.GetIPProperties();
                var address = properties.UnicastAddresses.Select(x => x.Address.ToString()).FirstOrDefault(DnsOptimizer.IsIpv4);
                var gateway = properties.GatewayAddresses.Select(x => x.Address.ToString()).FirstOrDefault(DnsOptimizer.IsIpv4);
                if (address == null || gateway == null || address.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + id.ToString("B"));
                if (key == null) continue;
                var text = key.GetValue("NameServer") as string ?? "";
                var servers = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                var config = new DnsConfiguration(servers.Length == 0, servers);
                if (!config.IsValid) continue;
                result.Add(new(id.ToString("D"), adapter.Name, properties.GetIPv4Properties().Index, address, gateway, config,
                    properties.DnsAddresses.Select(x => x.ToString()).Where(DnsOptimizer.IsIpv4).ToArray()));
            }
            catch (NetworkInformationException) { }
        }
        return result.ToArray();
    }

    public async Task<DnsChangeResult> ChangeAsync(DnsChangeRequest request)
    {
        var result = await ElevatedService.RunTaskWithResultAsync("configure-dns", JsonSerializer.Serialize(request)).ConfigureAwait(false);
        return new(result.Ok, result.Ok ? "" : result.Message.StartsWith("net.error.", StringComparison.Ordinal) ? result.Message : "net.error.elevation");
    }

    internal static DnsChangeResult Execute(DnsChangeRequest request) => ExecuteTransaction(request,
        id => new WindowsDnsPlatform().GetAdapters().SingleOrDefault(x => x.Id == id), WriteConfiguration);

    internal static DnsChangeResult ExecuteTransaction(DnsChangeRequest request, Func<string, DnsAdapter?> read,
        Action<DnsAdapter, DnsConfiguration> write)
    {
        if (request?.Expected == null || request.Target == null || !Guid.TryParseExact(request.Expected.Id, "D", out _) ||
            !request.Target.IsValid || request.Expected.Configuration == null || !request.Expected.Configuration.IsValid)
            return new(false, "net.error.backup");
        var original = read(request.Expected.Id);
        if (original == null || !request.Expected.SameNetwork(original)) return new(false, "net.error.changed");
        try
        {
            if (!original.Configuration.SameAs(request.Target)) write(original, request.Target);
            var actual = read(original.Id);
            if (actual == null || !actual.Configuration.SameAs(request.Target)) throw new IOException();
            return new(true);
        }
        catch
        {
            try
            {
                var current = read(original.Id);
                if (current == null || current.Index != original.Index) return new(false, "net.error.rollback");
                write(current, original.Configuration);
                if (read(original.Id)?.Configuration.SameAs(original.Configuration) != true) return new(false, "net.error.rollback");
                return new(false, "net.error.write");
            }
            catch { return new(false, "net.error.rollback"); }
        }
    }

    private static void WriteConfiguration(DnsAdapter adapter, DnsConfiguration configuration)
    {
        if (adapter.Index <= 0 || !configuration.IsValid) throw new ArgumentException();
        if (configuration.Automatic)
            RunNetsh(["interface", "ipv4", "set", "dnsservers", $"name={adapter.Index}", "source=dhcp"]);
        else
        {
            RunNetsh(["interface", "ipv4", "set", "dnsservers", $"name={adapter.Index}", "source=static", $"address={configuration.Servers[0]}", "validate=no"]);
            for (int i = 1; i < configuration.Servers.Length; i++)
                RunNetsh(["interface", "ipv4", "add", "dnsservers", $"name={adapter.Index}", $"address={configuration.Servers[i]}", $"index={i + 1}", "validate=no"]);
        }
    }

    private static void RunNetsh(string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(8000)) { process.Kill(entireProcessTree: true); process.WaitForExit(); throw new TimeoutException(); }
        Task.WhenAll(output, error).GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new IOException();
    }
}
