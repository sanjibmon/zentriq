using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Zentriq.Worker.Discovery;

/// <summary>A device that answered the multicast mDNS or SSDP query on a directly connected segment.</summary>
public sealed class SegmentSighting
{
    public string? MdnsHost { get; set; }
    public List<string> MdnsServices { get; } = new();
    public string? SsdpServer { get; set; }
    public string? SsdpLocation { get; set; }
}

/// <summary>
/// Once per scan, asks the directly connected segments who is there: one mDNS query for the advertised services
/// (224.0.0.251:5353, answer by unicast) and one SSDP M-SEARCH (239.255.255.250:1900), from every IPv4 interface, then
/// listens for a few seconds. Only answers from addresses that are scan targets are used. Build 173.
/// </summary>
public static class SegmentListener
{
    private static readonly IPEndPoint MdnsGroup = new(IPAddress.Parse("224.0.0.251"), 5353);
    private static readonly IPEndPoint SsdpGroup = new(IPAddress.Parse("239.255.255.250"), 1900);

    public static async Task<Dictionary<IPAddress, SegmentSighting>> ListenAsync(bool mdns, bool ssdp, TimeSpan listen, Func<IPAddress, bool> isTarget, CancellationToken ct)
    {
        var found = new Dictionary<IPAddress, SegmentSighting>();
        if (!mdns && !ssdp) return found;
        var sockets = new List<UdpClient>();
        try
        {
            foreach (var local in LocalAddresses())
            {
                try
                {
                    var udp = new UdpClient(new IPEndPoint(local, 0));
                    udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                    udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                    sockets.Add(udp);
                    if (mdns) await udp.SendAsync(Protocols.BuildQuery(0, [("_services._dns-sd._udp.local", Protocols.TypePtr)], false, unicastResponse: true), MdnsGroup, ct);
                    if (ssdp) await udp.SendAsync(Protocols.BuildMSearch("239.255.255.250", 2), SsdpGroup, ct);
                }
                catch (SocketException) { }
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(listen);
            await Task.WhenAll(sockets.Select(async udp =>
            {
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        var r = await udp.ReceiveAsync(cts.Token);
                        var from = r.RemoteEndPoint.Address;
                        if (!Protocols.IsIPv4(from) || !isTarget(from)) continue;
                        lock (found)
                        {
                            if (!found.TryGetValue(from, out var s)) found[from] = s = new SegmentSighting();
                            if (r.RemoteEndPoint.Port == 5353 && Protocols.ParseResponse(r.Buffer) is { } resp)
                            {
                                var (host, services) = Protocols.ReadMdns(resp.Records);
                                s.MdnsHost ??= host;
                                foreach (var svc in services.Where(x => !s.MdnsServices.Contains(x))) s.MdnsServices.Add(svc);
                            }
                            else if (Protocols.ParseSsdp(r.Buffer) is { } h)
                            {
                                s.SsdpServer ??= h.GetValueOrDefault("SERVER");
                                s.SsdpLocation ??= h.GetValueOrDefault("LOCATION");
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (SocketException) { }
            }));
        }
        finally
        {
            foreach (var s in sockets) s.Dispose();
        }
        ct.ThrowIfCancellationRequested();
        return found;
    }

    private static List<IPAddress> LocalAddresses()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || !nic.SupportsMulticast) continue;
                foreach (var u in nic.GetIPProperties().UnicastAddresses)
                    if (Protocols.IsIPv4(u.Address) && !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal)) list.Add(u.Address);
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }
}
