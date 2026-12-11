using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace CrossBeam.Core.Network;

/// <summary>Lightweight async UDP multicast DNS responder for &lt;machine&gt;.local on port 5353.</summary>
public sealed class MdnsResponder : IDisposable
{
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("224.0.0.251");
    private const int MdnsPort = 5353;

    private readonly string _fqdn;
    private readonly Func<IPAddress> _ipProvider;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public MdnsResponder(string machineSlug, Func<IPAddress> ipProvider)
    {
        _fqdn = $"{machineSlug.Trim('.').ToLowerInvariant()}.local";
        _ipProvider = ipProvider;
    }

    public void Start()
    {
        if (_cts is not null)
            return;

        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));

            bool joinedAny = false;
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    {
                        try
                        {
                            udp.JoinMulticastGroup(MulticastAddress, ua.Address);
                            joinedAny = true;
                        }
                        catch { }
                    }
                }
            }
            if (!joinedAny)
                udp.JoinMulticastGroup(MulticastAddress);

            _udp = udp;
            _cts = new CancellationTokenSource();
            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
        }
        catch
        {
            // Non-fatal: Windows dnscache already resolves <machine>.local on most systems.
            Stop();
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _udp?.Dispose(); } catch { }
        _udp = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _udp is not null)
        {
            try
            {
                var result = await _udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (IsQueryForHost(result.Buffer, _fqdn))
                {
                    var ip = _ipProvider();
                    if (!IPAddress.IsLoopback(ip))
                    {
                        var response = BuildARecordResponse(_fqdn, ip);
                        await _udp.SendAsync(response, new IPEndPoint(MulticastAddress, MdnsPort), ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Ignore malformed multicast packets on LAN.
            }
        }
    }

    internal static bool IsQueryForHost(byte[] packet, string targetFqdn)
    {
        if (packet.Length < 12)
            return false;

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2, 2));
        if ((flags & 0x8000) != 0)
            return false; // Response, not query

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4, 2));
        int offset = 12;
        for (int q = 0; q < qdCount && offset < packet.Length; q++)
        {
            var name = ReadDnsName(packet, ref offset);
            if (offset + 4 > packet.Length)
                return false;

            ushort qType = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset, 2));
            offset += 4;

            if ((qType == 1 || qType == 255) &&
                string.Equals(name, targetFqdn, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string ReadDnsName(byte[] packet, ref int offset)
    {
        var labels = new List<string>();
        int guard = 0;
        while (offset < packet.Length && guard++ < 64)
        {
            byte len = packet[offset++];
            if (len == 0)
                break;
            if ((len & 0xC0) == 0xC0)
            {
                if (offset < packet.Length) offset++;
                break;
            }
            if (offset + len > packet.Length)
                break;
            labels.Add(Encoding.ASCII.GetString(packet, offset, len));
            offset += len;
        }
        return string.Join('.', labels);
    }

    private static byte[] BuildARecordResponse(string fqdn, IPAddress ip)
    {
        var ipBytes = ip.GetAddressBytes();
        using var ms = new MemoryStream(128);
        Span<byte> hdr = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(hdr[2..4], 0x8400); // Authoritative response
        BinaryPrimitives.WriteUInt16BigEndian(hdr[6..8], 1);      // 1 Answer
        ms.Write(hdr);

        foreach (var label in fqdn.Split('.'))
        {
            var lb = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)lb.Length);
            ms.Write(lb);
        }
        ms.WriteByte(0);

        Span<byte> tail = stackalloc byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(tail[0..2], 1);      // Type A
        BinaryPrimitives.WriteUInt16BigEndian(tail[2..4], 0x8001); // Class IN + cache flush
        BinaryPrimitives.WriteUInt32BigEndian(tail[4..8], 60);     // TTL 60s
        BinaryPrimitives.WriteUInt16BigEndian(tail[8..10], 4);     // RDLENGTH 4
        ms.Write(tail);
        ms.Write(ipBytes);

        return ms.ToArray();
    }
}
