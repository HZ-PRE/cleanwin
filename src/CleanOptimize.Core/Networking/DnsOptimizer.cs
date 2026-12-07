using System.Globalization;
using System.Net;
using System.Text.Json;

namespace CleanOptimize.Core.Networking;

public sealed record DnsConfiguration(bool Automatic, string[] Servers)
{
    public bool SameAs(DnsConfiguration other) => Automatic == other.Automatic && Servers.SequenceEqual(other.Servers);
    public bool IsValid => Servers is { Length: <= 8 } && (Automatic ? Servers.Length == 0 : Servers.Length > 0) &&
        Servers.All(DnsOptimizer.IsIpv4) && Servers.Distinct().Count() == Servers.Length;
}

public sealed record DnsAdapter(string Id, string Name, int Index, string Address, string Gateway,
    DnsConfiguration Configuration, string[] EffectiveServers)
{
    public override string ToString() => $"{Name} · {Address}";
    public bool SameNetwork(DnsAdapter other) => Id == other.Id && Index == other.Index && Address == other.Address &&
        Gateway == other.Gateway && Configuration.SameAs(other.Configuration) && EffectiveServers.SequenceEqual(other.EffectiveServers);
}

public sealed record DnsProvider(string Name, string[] Servers);
public sealed record DnsMeasurement(DnsProvider Provider, int Successes, int Total, double Milliseconds)
{
    public bool Reliable => Total > 0 && Successes == Total;
}
public sealed record DnsChangeResult(bool Ok, string Error = "");
public sealed record DnsChangeRequest(DnsAdapter Expected, DnsConfiguration Target);

public interface IDnsPlatform
{
    DnsAdapter[] GetAdapters();
    Task<DnsChangeResult> ChangeAsync(DnsChangeRequest request);
}

/// <summary>User-triggered, bounded measurements. Region is an editable locale hint, never IP geolocation.</summary>
public sealed class DnsOptimizer
{
    public static bool MainlandHint => RegionInfo.CurrentRegion.TwoLetterISORegionName == "CN";
    public static DnsProvider[] Providers(bool mainland) => mainland
        ? [new("AliDNS", ["223.5.5.5", "223.6.6.6"]), new("DNSPod", ["119.29.29.29", "182.254.116.116"]),
           new("Cloudflare", ["1.1.1.1", "1.0.0.1"]), new("Google", ["8.8.8.8", "8.8.4.4"]), new("Quad9", ["9.9.9.9", "149.112.112.112"])]
        : Providers(true).Reverse().ToArray();

    public static bool IsIpv4(string value) => IPAddress.TryParse(value, out var ip) && ip.GetAddressBytes().Length == 4 &&
        ip.ToString() == value && ip.GetAddressBytes()[0] is > 0 and < 224 && !IPAddress.IsLoopback(ip) && value != "255.255.255.255";

    private readonly IDnsPlatform _platform;
    private readonly string _backupDirectory;
    private readonly Func<DnsAdapter, string, string, CancellationToken, Task<double?>> _probe;
    private readonly SemaphoreSlim _operation = new(1, 1);
    public DnsOptimizer(IDnsPlatform platform, string backupDirectory,
        Func<DnsAdapter, string, string, CancellationToken, Task<double?>>? probe = null)
    {
        _platform = platform; _backupDirectory = backupDirectory; _probe = probe ?? DnsProbe.MeasureAsync;
    }

    public DnsAdapter[] GetAdapters() => _platform.GetAdapters();
    private string BackupPath(string id) => Path.Combine(_backupDirectory, Guid.Parse(id).ToString("D") + ".json");
    public bool HasBackup(string id) => File.Exists(BackupPath(id));
    public DnsConfiguration ReadBackup(string id)
    {
        var path = BackupPath(id);
        if (!File.Exists(path) || new FileInfo(path).Length > 4096) throw new IOException("net.error.backup");
        var config = JsonSerializer.Deserialize<DnsConfiguration>(File.ReadAllText(path));
        if (config?.IsValid != true) throw new IOException("net.error.backup");
        return config;
    }

    public async Task<DnsMeasurement[]> MeasureAsync(DnsAdapter adapter, bool mainland, CancellationToken ct)
    {
        if (!await _operation.WaitAsync(0, ct)) throw new InvalidOperationException("net.error.busy");
        try
        {
            EnsureUnchanged(adapter);
            var current = adapter.EffectiveServers.Where(IsIpv4).Distinct().Take(8).ToArray();
            var candidates = Providers(mainland).ToList();
            if (current.Length > 0) candidates.Insert(0, new DnsProvider("current", current));
            using var slots = new SemaphoreSlim(4);
            // Reuse each endpoint measurement (including the existing configuration), avoiding duplicate traffic.
            var measurements = candidates.SelectMany(p => p.Servers).Distinct().ToDictionary(server => server, async server =>
            {
                await slots.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var results = new List<double?>();
                    foreach (var domain in DnsProbe.Domains)
                    {
                        ct.ThrowIfCancellationRequested();
                        results.Add(await _probe(adapter, server, domain, ct).ConfigureAwait(false));
                    }
                    return results.ToArray();
                }
                finally { slots.Release(); }
            });
            await Task.WhenAll(measurements.Values).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            EnsureUnchanged(adapter);
            return candidates.Select(provider =>
            {
                var samples = provider.Servers.SelectMany(s => measurements[s].Result).ToArray();
                var valid = samples.Where(x => x.HasValue && double.IsFinite(x.Value) && x.Value >= 0).Select(x => x!.Value).Order().ToArray();
                return new DnsMeasurement(provider, valid.Length, samples.Length,
                    valid.Length == 0 ? double.PositiveInfinity : valid.Average());
            }).OrderByDescending(r => r.Reliable).ThenBy(r => r.Milliseconds).ToArray();
        }
        finally { _operation.Release(); }
    }

    public static DnsMeasurement? Recommend(IEnumerable<DnsMeasurement> measurements) => measurements.FirstOrDefault(x => x.Reliable);

    private void EnsureUnchanged(DnsAdapter expected)
    {
        var current = GetAdapters().SingleOrDefault(x => x.Id == expected.Id);
        if (current == null || !expected.SameNetwork(current)) throw new InvalidOperationException("net.error.changed");
    }

    public async Task<DnsChangeResult> ApplyAsync(DnsAdapter adapter, DnsConfiguration target, bool restore = false)
    {
        if (!await _operation.WaitAsync(0)) return new(false, "net.error.busy");
        try
        {
            EnsureUnchanged(adapter);
            var path = BackupPath(adapter.Id);
            if (restore)
            {
                target = ReadBackup(adapter.Id);
            }
            if (target == null || !target.IsValid || !adapter.Configuration.IsValid) return new(false, "net.error.backup");
            if (!restore && !HasBackup(adapter.Id))
            {
                Directory.CreateDirectory(_backupDirectory);
                // Write atomically before UAC. Never replace the first original configuration.
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllText(temp, JsonSerializer.Serialize(adapter.Configuration)); File.Move(temp, path); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            var result = await _platform.ChangeAsync(new(adapter, target)).ConfigureAwait(false);
            if (result.Ok && restore) File.Delete(path);
            return result;
        }
        catch (Exception ex)
        {
            return new(false, ex.Message.StartsWith("net.error.", StringComparison.Ordinal) ? ex.Message : "net.error.backup");
        }
        finally { _operation.Release(); }
    }
}
