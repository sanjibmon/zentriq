namespace Zentriq.Application.Discovery;

/// <summary>
/// Reachability of one IP address after a scan, decided from all evidence gathered for it (build 173).
/// Filtered and unresponsive addresses are never treated as offline: only a definite negative answer is.
/// </summary>
public static class Reachability
{
    /// <summary>Answered a service probe (TCP port, UDP service, mDNS, SSDP, NetBIOS) or was inventoried, and something identifies it.</summary>
    public const string Online = "online";
    /// <summary>Answered, but nothing identifies the device: no name, no MAC address, no recognised type, no inventory.</summary>
    public const string Partial = "partial";
    /// <summary>Present (answered ARP or ping, or a router reported it administratively prohibited) but every probed port is silent.</summary>
    public const string Filtered = "filtered";
    /// <summary>Nothing answered and nothing says no device exists (for example a remote subnet that drops probes).</summary>
    public const string Unresponsive = "unresponsive";
    /// <summary>A definite negative: no ARP answer on a directly connected subnet, or a router answered "host unreachable".</summary>
    public const string Offline = "offline";
    /// <summary>The probe itself failed (local error, name not resolvable).</summary>
    public const string Error = "error";

    public static readonly string[] All = [Online, Partial, Filtered, Unresponsive, Offline, Error];

    /// <summary>Whether a device is present at the address (anything answered).</summary>
    public static bool IsPresent(string reachability) => reachability is Online or Partial or Filtered;
}

/// <summary>Methods that produced evidence for an address, stored in scan_results.methods.</summary>
public static class DiscoveryMethods
{
    public const string Icmp = "icmp", Arp = "arp", Tcp = "tcp", Udp = "udp", Dns = "dns", ReverseDns = "rdns",
        Http = "http", Mdns = "mdns", Ssdp = "ssdp", NetBios = "netbios", Snmp = "snmp", Inventory = "inventory";
}

/// <summary>Everything a probe learned about one address; input of <see cref="ReachabilityClassifier"/>.</summary>
public sealed record ReachabilityEvidence
{
    public bool IcmpReply { get; init; }
    /// <summary>A router answered "destination host / network unreachable" for the address.</summary>
    public bool IcmpHostUnreachable { get; init; }
    /// <summary>A router answered "administratively prohibited": something is there, a firewall blocks it.</summary>
    public bool IcmpProhibited { get; init; }
    public bool ArpReply { get; init; }
    /// <summary>The address is on a subnet the Zentriq server is directly connected to (ARP applies).</summary>
    public bool OnLocalSubnet { get; init; }
    public int OpenTcpPorts { get; init; }
    public bool TcpRefused { get; init; }
    public int UdpServices { get; init; }
    public bool MulticastAnswer { get; init; }
    public bool Inventoried { get; init; }
    public bool HasName { get; init; }
    public bool HasMac { get; init; }
    public bool Recognised { get; init; }
    public bool ProbeError { get; init; }
}

public static class ReachabilityClassifier
{
    public static string Classify(ReachabilityEvidence e)
    {
        if (e.Inventoried) return Reachability.Online;
        var service = e.OpenTcpPorts > 0 || e.UdpServices > 0 || e.MulticastAnswer;
        if (service) return e.HasName || e.HasMac || e.Recognised ? Reachability.Online : Reachability.Partial;
        if (e.IcmpReply || e.ArpReply || e.IcmpProhibited) return Reachability.Filtered;
        // Only refused connections (TCP reset): a host, or a router or firewall answering for the address.
        if (e.TcpRefused) return Reachability.Partial;
        if (e.IcmpHostUnreachable || (e.OnLocalSubnet && !e.ArpReply)) return Reachability.Offline;
        if (e.ProbeError) return Reachability.Error;
        return Reachability.Unresponsive;
    }

    /// <summary>One sentence explaining the result, shown with the scan result.</summary>
    public static string Explain(string reachability, ReachabilityEvidence e) => reachability switch
    {
        Reachability.Online => e.Inventoried ? "Online: inventory collected." : "Online: answered on a service and identified.",
        Reachability.Partial => e.TcpRefused && e.OpenTcpPorts == 0 && e.UdpServices == 0 && !e.MulticastAnswer
            ? "Partially identified: only refused connections; a host, or a router or firewall answering for the address."
            : "Partially identified: answered, but no name, MAC address or recognised type identifies the device.",
        Reachability.Filtered => "Filtered: the device is present (" + string.Join(", ", new[]
            {
                e.ArpReply ? "answered ARP" : null, e.IcmpReply ? "answers ping" : null, e.IcmpProhibited ? "a router reports it administratively prohibited" : null,
            }.Where(x => x is not null)) + ") but every probed port is blocked by a firewall.",
        Reachability.Offline => e.IcmpHostUnreachable ? "Offline: a router answered that the host is unreachable."
            : "Offline: no answer to ARP on a directly connected subnet, so no device has this address now.",
        Reachability.Error => "Discovery error: the address could not be probed.",
        _ => "Unresponsive: nothing answered. The device may be off, or a firewall may drop every probe; this does not prove it is offline.",
    };
}
