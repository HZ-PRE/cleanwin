using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CleanOptimize.Core.Networking;

/// <summary>Only fixed DNS A queries, UDP port 53; no files, identifiers, telemetry or location requests.</summary>
internal static class DnsProbe
{
    internal static readonly string[] Domains = ["www.microsoft.com", "www.baidu.com", "www.wikipedia.org"];

    internal static byte[] Query(string domain, ushort id)
    {
        if (!Domains.Contains(domain)) throw new ArgumentException(nameof(domain));
        var bytes = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var part in domain.Split('.')) { bytes.Add((byte)part.Length); bytes.AddRange(Encoding.ASCII.GetBytes(part)); }
        bytes.AddRange([0, 0, 1, 0, 1]);
        return bytes.ToArray();
    }

    internal static bool ValidResponse(byte[] query, byte[] response)
    {
        if (response.Length < query.Length || response.Length > 4096 || !response.AsSpan(0, 2).SequenceEqual(query.AsSpan(0, 2)) ||
            (response[2] & 0xFA) != 0x80 || (response[3] & 0x0F) != 0 || response[4] != 0 || response[5] != 1 ||
            !response.AsSpan(12, query.Length - 12).SequenceEqual(query.AsSpan(12))) return false;
        int count = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(6, 2)), offset = query.Length;
        if (count is 0 or > 64) return false;
        bool addressFound = false;
        for (int i = 0; i < count; i++)
        {
            if (!SkipName(response, ref offset) || offset + 10 > response.Length) return false;
            int type = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset, 2));
            int cls = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 2, 2));
            int size = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 8, 2));
            offset += 10;
            if (offset + size > response.Length) return false;
            if (type == 1 && cls == 1 && size == 4 && response[offset] is > 0 and < 224 && response[offset] != 127)
                addressFound = true;
            offset += size;
        }
        return addressFound;
    }

    private static bool SkipName(byte[] packet, ref int offset)
    {
        int position = offset, length = 0, end = -1;
        for (int hops = 0; hops < 128 && position < packet.Length; hops++)
        {
            int size = packet[position++];
            if (size == 0) { offset = end < 0 ? position : end; return true; }
            if ((size & 0xC0) == 0xC0)
            {
                if (position >= packet.Length) return false;
                int pointer = ((size & 0x3F) << 8) | packet[position++];
                if (pointer < 12 || pointer >= position - 2) return false;
                if (end < 0) end = position;
                position = pointer;
            }
            else
            {
                if (size > 63 || position + size > packet.Length || (length += size + 1) > 255) return false;
                position += size;
            }
        }
        return false;
    }

    internal static async Task<double?> MeasureAsync(DnsAdapter adapter, string server, string domain, CancellationToken ct)
    {
        if (!DnsOptimizer.IsIpv4(server) || !DnsOptimizer.IsIpv4(adapter.Address) || adapter.Index <= 0) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1200));
        try
        {
            using var client = new UdpClient(new IPEndPoint(IPAddress.Parse(adapter.Address), 0));
            // Windows IP_UNICAST_IF (31) expects the interface index in network byte order.
            client.Client.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(adapter.Index));
            client.Connect(IPAddress.Parse(server), 53);
            byte[] query = Query(domain, (ushort)RandomNumberGenerator.GetInt32(65536));
            var watch = Stopwatch.StartNew();
            await client.SendAsync(query, timeout.Token).ConfigureAwait(false);
            var response = await client.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            return ValidResponse(query, response.Buffer) ? watch.Elapsed.TotalMilliseconds : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (SocketException) { return null; }
    }
}
