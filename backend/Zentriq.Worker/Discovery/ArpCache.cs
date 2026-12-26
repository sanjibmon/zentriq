using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Zentriq.Worker.Discovery;

/// <summary>
/// The server's ARP (neighbour) table, read without sending anything: probing an address on a directly connected subnet
/// makes the operating system resolve it by ARP, so a device that drops every probe still leaves its MAC address here.
/// Entries that carry a gateway's MAC address are ignored for other addresses: routers and cloud networks that answer
/// ARP for every address (proxy ARP) would otherwise make empty addresses look present. Build 173.
/// </summary>
public sealed class ArpCache
{
    private readonly object _gate = new();
    private Dictionary<uint, string> _table = new();
    private DateTime _readAt = DateTime.MinValue;
    private LocalNetworks _networks = LocalNetworks.Read();

    /// <summary>The MAC address the server resolved for this address, or null.</summary>
    public string? Lookup(IPAddress ip)
    {
        if (!Protocols.IsIPv4(ip)) return null;
        Dictionary<uint, string> table;
        LocalNetworks nets;
        lock (_gate)
        {
            if ((DateTime.UtcNow - _readAt).TotalMilliseconds > 750)
            {
                _table = ReadTable();
                _readAt = DateTime.UtcNow;
                if ((DateTime.UtcNow - _networks.ReadAt).TotalSeconds > 60) _networks = LocalNetworks.Read();
            }
            table = _table;
            nets = _networks;
        }
        var key = Key(ip);
        if (!table.TryGetValue(key, out var mac)) return null;
        // A gateway's MAC address answering for another address is proxy ARP, not a device.
        foreach (var gw in nets.Gateways)
            if (Key(gw) != key && table.TryGetValue(Key(gw), out var gwMac) && gwMac == mac) return null;
        return mac;
    }

    public bool OnLocalSubnet(IPAddress ip)
    {
        LocalNetworks nets;
        lock (_gate) nets = _networks;
        return nets.Contains(ip);
    }

    private static uint Key(IPAddress ip) => Zentriq.Application.Discovery.TargetParser.ToUInt(ip);

    private static Dictionary<uint, string> ReadTable()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return ReadWindows();
            if (File.Exists("/proc/net/arp")) return ParseProcNetArp(File.ReadAllText("/proc/net/arp"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { }
        return new();
    }

    /// <summary>Complete entries of Linux /proc/net/arp (flags 0x2), keyed by address.</summary>
    public static Dictionary<uint, string> ParseProcNetArp(string text)
    {
        var map = new Dictionary<uint, string>();
        foreach (var line in text.Split('\n').Skip(1))
        {
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 4 || !IPAddress.TryParse(f[0], out var ip) || !Protocols.IsIPv4(ip)) continue;
            if (!int.TryParse(f[2].Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, null, out var flags) || (flags & 0x2) == 0) continue;
            if (Protocols.NormalizeMac(f[3]) is { } mac && Protocols.IsUsableMac(mac)) map[Key(ip)] = mac;
        }
        return map;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int GetIpNetTable(IntPtr table, ref int size, bool order);

    /// <summary>Dynamic and static entries of the Windows IPv4 ARP table (MIB_IPNETROW: 24 bytes each).</summary>
    private static Dictionary<uint, string> ReadWindows()
    {
        var map = new Dictionary<uint, string>();
        var size = 0;
        GetIpNetTable(IntPtr.Zero, ref size, false);
        if (size <= 0) return map;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetIpNetTable(buf, ref size, false) != 0) return map;
            var count = Marshal.ReadInt32(buf);
            var mac = new byte[8];
            for (var i = 0; i < count; i++)
            {
                var row = buf + 4 + i * 24;
                var len = Marshal.ReadInt32(row, 4);
                Marshal.Copy(row + 8, mac, 0, 8);
                var addr = (uint)Marshal.ReadInt32(row, 16);
                var type = Marshal.ReadInt32(row, 20);
                if (type is not (3 or 4) || len < 6) continue;              // 3 dynamic, 4 static; 2 = invalid
                var text = Protocols.MacFromBytes(mac.AsSpan(0, 6));
                if (!Protocols.IsUsableMac(text)) continue;
                var ip = new IPAddress(addr);                                // dwAddr is in network byte order
                map[Key(ip)] = text!;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return map;
    }
}

/// <summary>The IPv4 subnets the server is directly connected to and its default gateways.</summary>
public sealed record LocalNetworks(List<(uint Start, uint End)> Subnets, List<IPAddress> Gateways, DateTime ReadAt)
{
    public bool Contains(IPAddress ip)
    {
        if (!Protocols.IsIPv4(ip)) return false;
        var n = Zentriq.Application.Discovery.TargetParser.ToUInt(ip);
        return Subnets.Any(s => n >= s.Start && n <= s.End);
    }

    public static LocalNetworks Read()
    {
        var subnets = new List<(uint, uint)>();
        var gateways = new List<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = nic.GetIPProperties();
                foreach (var u in props.UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.PrefixLength is <= 0 or >= 32) continue;
                    var n = Zentriq.Application.Discovery.TargetParser.ToUInt(u.Address);
                    var mask = u.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - u.PrefixLength);
                    subnets.Add((n & mask, (n & mask) | ~mask));
                }
                gateways.AddRange(props.GatewayAddresses.Select(g => g.Address).Where(Protocols.IsIPv4));
            }
        }
        catch (NetworkInformationException) { }
        return new LocalNetworks(subnets, gateways.Distinct().ToList(), DateTime.UtcNow);
    }
}
