namespace Zentriq.Application.Discovery;

/// <summary>A well-known service on a TCP port or a UDP probe.</summary>
public sealed record ServiceEntry(int Port, string Protocol, string Name, string Category);

/// <summary>
/// The service-port catalogue used to name what answered on a port and to build port profiles (build 173). Categories:
/// remote administration, file sharing, directory services, databases, web, network management, printing,
/// virtualization, storage, remote access, mail, name and time services, voice and video.
/// </summary>
public static class ServiceCatalog
{
    public const string RemoteAdmin = "Remote administration", FileSharing = "File sharing", Directory = "Directory services",
        Database = "Database", Web = "Web", NetworkMgmt = "Network management", Printing = "Printing", Virtualization = "Virtualization",
        Storage = "Storage", RemoteAccess = "Remote access", Mail = "Mail", Names = "Name and time services", Voice = "Voice and video";

    public static readonly IReadOnlyList<ServiceEntry> Tcp =
    [
        new(22, "tcp", "SSH", RemoteAdmin), new(23, "tcp", "Telnet", RemoteAdmin), new(135, "tcp", "Microsoft RPC", RemoteAdmin),
        new(5985, "tcp", "WinRM (HTTP)", RemoteAdmin), new(5986, "tcp", "WinRM (HTTPS)", RemoteAdmin), new(830, "tcp", "NETCONF", NetworkMgmt),
        new(21, "tcp", "FTP", FileSharing), new(139, "tcp", "NetBIOS session (SMB)", FileSharing), new(445, "tcp", "SMB file sharing", FileSharing),
        new(548, "tcp", "AFP (Apple file sharing)", FileSharing), new(2049, "tcp", "NFS", FileSharing), new(111, "tcp", "RPC portmapper (NFS)", FileSharing),
        new(88, "tcp", "Kerberos", Directory), new(389, "tcp", "LDAP", Directory), new(636, "tcp", "LDAPS", Directory),
        new(3268, "tcp", "Global catalog (LDAP)", Directory), new(3269, "tcp", "Global catalog (LDAPS)", Directory),
        new(1433, "tcp", "Microsoft SQL Server", Database), new(1521, "tcp", "Oracle Database", Database), new(3306, "tcp", "MySQL / MariaDB", Database),
        new(5432, "tcp", "PostgreSQL", Database), new(27017, "tcp", "MongoDB", Database), new(6379, "tcp", "Redis", Database),
        new(80, "tcp", "HTTP", Web), new(443, "tcp", "HTTPS", Web), new(8080, "tcp", "HTTP (alternate)", Web), new(8443, "tcp", "HTTPS (alternate)", Web),
        new(4443, "tcp", "HTTPS (management)", Web), new(10443, "tcp", "HTTPS (management)", Web), new(9443, "tcp", "HTTPS (management)", Web),
        new(179, "tcp", "BGP", NetworkMgmt), new(8291, "tcp", "MikroTik Winbox", NetworkMgmt), new(8728, "tcp", "MikroTik API", NetworkMgmt),
        new(515, "tcp", "LPD printing", Printing), new(631, "tcp", "IPP printing", Printing), new(9100, "tcp", "Raw printing (JetDirect)", Printing),
        new(9101, "tcp", "Raw printing (JetDirect 2)", Printing), new(9102, "tcp", "Raw printing (JetDirect 3)", Printing),
        new(902, "tcp", "VMware ESXi host agent", Virtualization), new(5480, "tcp", "VMware appliance management", Virtualization),
        new(8006, "tcp", "Proxmox VE", Virtualization), new(2179, "tcp", "Hyper-V VM connect", Virtualization),
        new(3260, "tcp", "iSCSI", Storage), new(5000, "tcp", "NAS management (HTTP)", Storage), new(5001, "tcp", "NAS management (HTTPS)", Storage),
        new(3389, "tcp", "Remote Desktop", RemoteAccess), new(5900, "tcp", "VNC", RemoteAccess), new(1723, "tcp", "PPTP VPN", RemoteAccess),
        new(25, "tcp", "SMTP", Mail), new(110, "tcp", "POP3", Mail), new(143, "tcp", "IMAP", Mail), new(587, "tcp", "SMTP submission", Mail),
        new(993, "tcp", "IMAPS", Mail),
        new(53, "tcp", "DNS", Names),
        new(554, "tcp", "RTSP (cameras, video)", Voice), new(5060, "tcp", "SIP (IP phones)", Voice),
    ];

    /// <summary>UDP probes a port profile can enable. "snmp" uses the scan's SNMP credentials (and "public" when allowed).</summary>
    public static readonly IReadOnlyList<ServiceEntry> Udp =
    [
        new(161, "snmp", "SNMP", NetworkMgmt), new(137, "netbios", "NetBIOS name service", FileSharing), new(5353, "mdns", "mDNS (Bonjour)", Names),
        new(1900, "ssdp", "SSDP (UPnP)", Names), new(53, "dns", "DNS", Names), new(123, "ntp", "NTP", Names),
    ];

    public static readonly string[] UdpProbeNames = ["snmp", "netbios", "mdns", "ssdp", "dns", "ntp"];

    private static readonly Dictionary<int, ServiceEntry> ByPort = Tcp.GroupBy(e => e.Port).ToDictionary(g => g.Key, g => g.First());

    public static ServiceEntry? ForTcp(int port) => ByPort.GetValueOrDefault(port);
    public static ServiceEntry? ForUdp(string probe) => Udp.FirstOrDefault(u => u.Protocol == probe);

    /// <summary>Name shown for an open TCP port that is not in the catalogue.</summary>
    public static string NameOf(int port) => ForTcp(port)?.Name ?? $"TCP {port}";

    /// <summary>
    /// Parses a port list such as "22, 80, 443, 8000-8010" into distinct ports. Ranges are limited so a profile stays
    /// conservative; returns errors for anything that is not a port or range.
    /// </summary>
    public static (int[] Ports, List<string> Errors) ParsePorts(string? text, int maxPorts)
    {
        var errors = new List<string>();
        var ports = new SortedSet<int>();
        foreach (var raw in (text ?? "").Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var dash = raw.IndexOf('-');
            if (dash > 0 && int.TryParse(raw[..dash], out var a) && int.TryParse(raw[(dash + 1)..], out var b) && a is > 0 and < 65536 && b is > 0 and < 65536 && a <= b)
            {
                if (b - a + 1 > maxPorts) { errors.Add($"Range {raw} is larger than {maxPorts} ports."); continue; }
                for (var p = a; p <= b; p++) ports.Add(p);
            }
            else if (int.TryParse(raw, out var p) && p is > 0 and < 65536) ports.Add(p);
            else errors.Add($"'{raw}' is not a port (1-65535) or a range such as 8000-8010.");
        }
        if (ports.Count > maxPorts) errors.Add($"{ports.Count} ports is more than the limit of {maxPorts} per profile.");
        return (ports.ToArray(), errors);
    }
}
