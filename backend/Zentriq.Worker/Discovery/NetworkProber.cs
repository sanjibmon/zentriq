using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Zentriq.Application.Discovery;

namespace Zentriq.Worker.Discovery;

/// <summary>What a scan probes on each address: ports, UDP probes, ping, timeouts and retries (from the port profile).</summary>
public sealed record ProbePlan(int[] TcpPorts, string[] UdpProbes, bool Icmp, int TimeoutMs, int Retries, IReadOnlyList<string> SnmpCommunities, IReadOnlyList<string>? SnmpV1Communities = null)
{
    public bool Has(string probe) => UdpProbes.Contains(probe);
}

public sealed record UdpAnswer(string Probe, int Port, string Summary, int Ms);

/// <summary>All evidence gathered for one address by <see cref="INetworkProber.ProbeAsync"/>.</summary>
public sealed class HostEvidence
{
    public required IPAddress Ip { get; init; }
    public bool IcmpReply { get; set; }
    public int? IcmpMs { get; set; }
    public bool IcmpHostUnreachable { get; set; }
    public bool IcmpProhibited { get; set; }
    public bool OnLocalSubnet { get; set; }
    public string? Mac { get; set; }
    public bool ArpReply { get; set; }
    public int[] OpenPorts { get; set; } = [];
    public Dictionary<int, int> PortMs { get; } = new();
    public bool TcpRefused { get; set; }
    /// <summary>The device itself answered a UDP probe with "port unreachable": it is present.</summary>
    public bool UdpRefused { get; set; }
    private readonly object _lock = new();
    private readonly List<UdpAnswer> _udp = new();
    /// <summary>UDP probes that were answered (a snapshot; probes run in parallel).</summary>
    public IReadOnlyList<UdpAnswer> Udp { get { lock (_lock) return _udp.ToList(); } }
    public void AddUdp(UdpAnswer answer) { lock (_lock) _udp.Add(answer); }
    public string? NetBiosName { get; set; }
    public string? Workgroup { get; set; }
    public string? MdnsHost { get; set; }
    public List<string> MdnsServices { get; } = new();   // written by the mDNS probe only
    public string? SsdpServer { get; set; }
    public string? SsdpLocation { get; set; }
    public string? SnmpDescription { get; set; }
    public bool MulticastAnswer { get; set; }
    public int DurationMs { get; set; }
    public string? Error { get; set; }

    /// <summary>Anything at all answered for the address.</summary>
    public bool Present => IcmpReply || ArpReply || IcmpProhibited || OpenPorts.Length > 0 || TcpRefused || UdpRefused || Udp.Count > 0 || MulticastAnswer;
    /// <summary>Only refused connections answered: often a router or firewall answering for an unused address.</summary>
    public bool RefusedOnly => (TcpRefused || UdpRefused) && OpenPorts.Length == 0 && Udp.Count == 0 && !IcmpReply && !ArpReply && !MulticastAnswer;

    public int? ResponseMs
    {
        get
        {
            var all = new List<int>();
            if (IcmpMs is { } i) all.Add(i);
            all.AddRange(PortMs.Values);
            all.AddRange(Udp.Select(u => u.Ms));
            return all.Count == 0 ? null : all.Min();
        }
    }

    public List<string> Methods()
    {
        var m = new List<string>();
        if (IcmpReply || IcmpProhibited) m.Add(DiscoveryMethods.Icmp);
        if (ArpReply) m.Add(DiscoveryMethods.Arp);
        if (OpenPorts.Length > 0 || TcpRefused) m.Add(DiscoveryMethods.Tcp);
        if (Udp.Count > 0 || UdpRefused) m.Add(DiscoveryMethods.Udp);
        if (Udp.Any(u => u.Probe == "netbios")) m.Add(DiscoveryMethods.NetBios);
        if (Udp.Any(u => u.Probe == "snmp")) m.Add(DiscoveryMethods.Snmp);
        if (MdnsHost is not null || MdnsServices.Count > 0 || Udp.Any(u => u.Probe == "mdns")) m.Add(DiscoveryMethods.Mdns);
        if (SsdpServer is not null || Udp.Any(u => u.Probe == "ssdp")) m.Add(DiscoveryMethods.Ssdp);
        return m;
    }
}

public interface INetworkProber
{
    Task<HostEvidence> ProbeAsync(IPAddress ip, ProbePlan plan, CancellationToken ct);
    Task<string?> ReverseLookupAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct);
    Task<IPAddress?> ResolveAsync(string host, TimeSpan timeout, CancellationToken ct);
    bool OnLocalSubnet(IPAddress ip);
}

/// <summary>
/// Probes one address with every method of the plan at once: ICMP echo, TCP connects to the profile's ports, UDP probes
/// (SNMP, NetBIOS, mDNS, SSDP, DNS, NTP) and, on directly connected subnets, the ARP table. Read-only: connections are
/// closed at once and only standard queries are sent. No raw sockets or administrator rights are needed. Build 173.
/// </summary>
public sealed class NetworkProber(ArpCache arp) : INetworkProber
{
    /// <summary>Most TCP connects in flight to one address.</summary>
    public const int PortParallelism = 64;

    public bool OnLocalSubnet(IPAddress ip) => arp.OnLocalSubnet(ip);

    public async Task<HostEvidence> ProbeAsync(IPAddress ip, ProbePlan plan, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var ev = new HostEvidence { Ip = ip, OnLocalSubnet = arp.OnLocalSubnet(ip) };
        var timeout = TimeSpan.FromMilliseconds(plan.TimeoutMs);
        var tasks = new List<Task>
        {
            TcpAsync(ev, plan.TcpPorts, timeout, ct),
        };
        if (plan.Icmp) tasks.Add(IcmpAsync(ev, timeout, plan.Retries, ct));
        if (plan.Has("netbios")) tasks.Add(NetBiosAsync(ev, timeout, plan.Retries, ct));
        if (plan.Has("mdns")) tasks.Add(MdnsAsync(ev, timeout, plan.Retries, ct));
        if (plan.Has("ssdp")) tasks.Add(SsdpAsync(ev, timeout, plan.Retries, ct));
        if (plan.Has("dns")) tasks.Add(DnsServerAsync(ev, timeout, plan.Retries, ct));
        if (plan.Has("ntp")) tasks.Add(NtpAsync(ev, timeout, plan.Retries, ct));
        if (plan.Has("snmp")) tasks.Add(SnmpAsync(ev, plan.SnmpCommunities.Select(c => (c, VersionCode.V2)).Concat((plan.SnmpV1Communities ?? []).Select(c => (c, VersionCode.V1))).ToList(), timeout, plan.Retries, ct));
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { ev.Error = ex.Message; }

        if (ev.OnLocalSubnet && arp.Lookup(ip) is { } mac)
        {
            ev.Mac ??= mac;
            ev.ArpReply = true;
        }
        ev.DurationMs = (int)sw.ElapsedMilliseconds;
        return ev;
    }

    // ---- ICMP --------------------------------------------------------------------------------------------------------

    private static async Task IcmpAsync(HostEvidence ev, TimeSpan timeout, int retries, CancellationToken ct)
    {
        for (var attempt = 0; attempt <= retries && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                using var ping = new Ping();
                var r = await ping.SendPingAsync(ev.Ip, (int)Math.Clamp(timeout.TotalMilliseconds, 200, 5000));
                switch (r.Status)
                {
                    case IPStatus.Success:
                        ev.IcmpReply = true;
                        ev.IcmpMs = (int)r.RoundtripTime;
                        return;
                    case IPStatus.DestinationHostUnreachable or IPStatus.DestinationNetworkUnreachable:
                        ev.IcmpHostUnreachable = true;
                        return;
                    case IPStatus.DestinationProhibited:
                        ev.IcmpProhibited = true;
                        return;
                }
            }
            catch (Exception ex) when (ex is PingException or InvalidOperationException or NotSupportedException) { return; }
        }
    }

    // ---- TCP ---------------------------------------------------------------------------------------------------------

    private static async Task TcpAsync(HostEvidence ev, int[] ports, TimeSpan timeout, CancellationToken ct)
    {
        if (ports.Length == 0) return;
        using var gate = new SemaphoreSlim(PortParallelism);
        var open = new System.Collections.Concurrent.ConcurrentBag<int>();
        var times = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
        var refused = 0;
        await Task.WhenAll(ports.Select(async port =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var sw = Stopwatch.StartNew();
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(ev.Ip, port), cts.Token);
                    open.Add(port);
                    times[port] = (int)sw.ElapsedMilliseconds;
                }
                catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionRefused) { Interlocked.Exchange(ref refused, 1); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (SocketException) { }
            }
            finally { gate.Release(); }
        }));
        ev.OpenPorts = open.Distinct().Order().ToArray();
        foreach (var (p, ms) in times) ev.PortMs[p] = ms;
        ev.TcpRefused = refused == 1;
    }

    // ---- UDP ---------------------------------------------------------------------------------------------------------

    /// <summary>Sends a datagram and waits for the first answer from the device, resending on silence.
    /// <paramref name="connect"/>: only answers from that port (and "port unreachable" is reported).</summary>
    private static async Task<(byte[]? Data, int Ms)> ExchangeAsync(HostEvidence ev, int port, byte[] payload, TimeSpan timeout, int retries, bool connect, CancellationToken ct)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var remote = new IPEndPoint(ev.Ip, port);
        if (connect) udp.Connect(remote);
        for (var attempt = 0; attempt <= retries && !ct.IsCancellationRequested; attempt++)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (connect) await udp.SendAsync(payload, ct);
                else await udp.SendAsync(payload, remote, ct);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                while (true)
                {
                    var r = await udp.ReceiveAsync(cts.Token);
                    if (!r.RemoteEndPoint.Address.Equals(ev.Ip)) continue;
                    return (r.Buffer, (int)sw.ElapsedMilliseconds);
                }
            }
            catch (SocketException se) when (se.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused)
            {
                ev.UdpRefused = true;
                return (null, (int)sw.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (SocketException) { return (null, 0); }
        }
        return (null, 0);
    }

    private static async Task NetBiosAsync(HostEvidence ev, TimeSpan timeout, int retries, CancellationToken ct)
    {
        var id = (ushort)Random.Shared.Next(1, 65535);
        var (data, ms) = await ExchangeAsync(ev, 137, Protocols.BuildNbstatQuery(id), timeout, retries, connect: true, ct);
        if (data is null || Protocols.ParseNbstat(data) is not { } nb) return;
        var (computer, workgroup) = Protocols.ReadNetBios(nb.Names);
        ev.NetBiosName = computer;
        ev.Workgroup = workgroup;
        if (nb.Mac is not null) ev.Mac ??= nb.Mac;
        ev.AddUdp(new UdpAnswer("netbios", 137, computer is null ? "NetBIOS answered" : $"NetBIOS name {computer}{(workgroup is null ? "" : $" ({workgroup})")}", ms));
    }

    private static async Task MdnsAsync(HostEvidence ev, TimeSpan timeout, int retries, CancellationToken ct)
    {
        var (data, ms) = await ExchangeAsync(ev, 5353, Protocols.BuildMdnsQuery(ev.Ip), timeout, retries, connect: true, ct);
        if (data is null || Protocols.ParseResponse(data) is not { } resp) return;
        var (host, services) = Protocols.ReadMdns(resp.Records);
        ev.MdnsHost ??= host;
        foreach (var svc in services.Where(x => !ev.MdnsServices.Contains(x))) ev.MdnsServices.Add(svc);
        ev.AddUdp(new UdpAnswer("mdns", 5353, $"mDNS{(host is null ? "" : " " + host)}{(services.Count > 0 ? ": " + string.Join(", ", services.Take(6)) : "")}", ms));
    }

    private static async Task SsdpAsync(HostEvidence ev, TimeSpan timeout, int retries, CancellationToken ct)
    {
        // UPnP devices answer from another port than 1900, so the socket is not connected.
        var (data, ms) = await ExchangeAsync(ev, 1900, Protocols.BuildMSearch(ev.Ip.ToString(), 1), timeout + TimeSpan.FromMilliseconds(500), retries, connect: false, ct);
        if (data is null || Protocols.ParseSsdp(data) is not { } headers) return;
        ev.SsdpServer ??= headers.GetValueOrDefault("SERVER");
        ev.SsdpLocation ??= headers.GetValueOrDefault("LOCATION");
        ev.AddUdp(new UdpAnswer("ssdp", 1900, "SSDP" + (ev.SsdpServer is { } s ? ": " + s : ""), ms));
    }

    private static async Task DnsServerAsync(HostEvidence ev, TimeSpan timeout, int retries, CancellationToken ct)
    {
        var (data, ms) = await ExchangeAsync(ev, 53, Protocols.BuildDnsServerProbe((ushort)Random.Shared.Next(1, 65535)), timeout, retries, connect: true, ct);
        if (data is null || Protocols.ParseResponse(data) is not { } resp) return;
        ev.AddUdp(new UdpAnswer("dns", 53, resp.Rcode == 0 ? "DNS server" : $"DNS server (answered with code {resp.Rcode})", ms));
    }

    private static async Task NtpAsync(HostEvidence ev, TimeSpan timeout, int retries, CancellationToken ct)
    {
        var (data, ms) = await ExchangeAsync(ev, 123, Protocols.BuildNtpRequest(), timeout, retries, connect: true, ct);
        if (data is null || Protocols.ParseNtp(data) is not { } stratum) return;
        ev.AddUdp(new UdpAnswer("ntp", 123, $"NTP server (stratum {stratum})", ms));
    }

    /// <summary>SNMP: a read-only GET of sysDescr with each community; else an unauthenticated SNMPv3 engine discovery,
    /// which any SNMPv3 agent answers without credentials.</summary>
    private static async Task SnmpAsync(HostEvidence ev, IReadOnlyList<(string Community, VersionCode Version)> communities, TimeSpan timeout, int retries, CancellationToken ct)
    {
        var endpoint = new IPEndPoint(ev.Ip, 161);
        var ms = (int)Math.Clamp(timeout.TotalMilliseconds, 300, 5000);
        await Task.Run(() =>
        {
            // v2c communities first, then the communities of SNMP v1 credentials (a v1-only agent ignores v2c requests).
            foreach (var (community, version) in communities.Take(6))
            {
                for (var attempt = 0; attempt <= retries && !ct.IsCancellationRequested; attempt++)
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var got = Messenger.Get(version, endpoint, new OctetString(community),
                            [new Variable(new ObjectIdentifier("1.3.6.1.2.1.1.1.0"))], ms);
                        var descr = got.FirstOrDefault()?.Data?.ToString();
                        ev.SnmpDescription = string.IsNullOrWhiteSpace(descr) ? null : descr.Trim();
                        ev.AddUdp(new UdpAnswer("snmp", 161, (version == VersionCode.V1 ? "SNMPv1" : "SNMP") + (ev.SnmpDescription is { } d ? ": " + (d.Length > 120 ? d[..120] + "…" : d) : ""), (int)sw.ElapsedMilliseconds));
                        return;
                    }
                    catch (Lextm.SharpSnmpLib.Messaging.TimeoutException) { }
                    catch (ErrorException) { break; }          // the agent answered with an error: try the next community
                    catch (SocketException se) when (se.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused) { ev.UdpRefused = true; return; }
                    catch (Exception ex) when (ex is SocketException or SnmpException or ArgumentException or InvalidOperationException) { break; }
                }
            }
            if (ct.IsCancellationRequested) return;
            try
            {
                var sw = Stopwatch.StartNew();
                var discovery = Messenger.GetNextDiscovery(SnmpType.GetRequestPdu);
                discovery.GetResponse(ms, endpoint);
                ev.AddUdp(new UdpAnswer("snmp", 161, "SNMPv3 agent (answered engine discovery)", (int)sw.ElapsedMilliseconds));
            }
            catch (Exception ex) when (ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or SocketException or SnmpException or ErrorException or InvalidOperationException or ArgumentException) { }
        }, ct);
    }

    // ---- DNS ---------------------------------------------------------------------------------------------------------

    public async Task<string?> ReverseLookupAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var entry = await Dns.GetHostEntryAsync(ip.ToString(), cts.Token);
            return string.IsNullOrWhiteSpace(entry.HostName) || entry.HostName == ip.ToString() ? null : entry.HostName.ToLowerInvariant();
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    public async Task<IPAddress?> ResolveAsync(string host, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cts.Token);
            return addrs.FirstOrDefault();
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }
}
