using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Zentriq.Worker.Discovery;

/// <summary>A DNS / mDNS resource record: name, type and its data as text (PTR, SRV and CNAME targets; A addresses).</summary>
public sealed record DnsRecord(string Name, ushort Type, string Data);

/// <summary>
/// Packets of the UDP discovery probes (build 173): DNS and mDNS queries, NetBIOS node status, SSDP M-SEARCH and NTP.
/// Builders and parsers only, no sockets, so they are tested with recorded packets. Every probe is a read-only query.
/// </summary>
public static class Protocols
{
    public const ushort TypeA = 1, TypePtr = 12, TypeTxt = 16, TypeSrv = 33, TypeNs = 2, TypeNbstat = 0x21;

    // ---- MAC addresses -----------------------------------------------------------------------------------------------

    /// <summary>"aa-bb-cc-dd-ee-ff", "aabb.ccdd.eeff" or 6 bytes → "AA:BB:CC:DD:EE:FF"; null for anything else.</summary>
    public static string? NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return null;
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) return null;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2).ToUpperInvariant()));
    }

    public static string? MacFromBytes(ReadOnlySpan<byte> b) => b.Length < 6 ? null : string.Join(":", b[..6].ToArray().Select(x => x.ToString("X2")));

    /// <summary>A MAC address that identifies one adapter: not all zeros, not broadcast, not a multicast address.</summary>
    public static bool IsUsableMac(string? mac)
    {
        var n = NormalizeMac(mac);
        if (n is null || n == "00:00:00:00:00:00" || n == "FF:FF:FF:FF:FF:FF") return false;
        return (Convert.ToByte(n[..2], 16) & 1) == 0;
    }

    // ---- DNS and mDNS ------------------------------------------------------------------------------------------------

    public static string ReverseName(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return $"{b[3]}.{b[2]}.{b[1]}.{b[0]}.in-addr.arpa";
    }

    /// <summary>A DNS query. <paramref name="unicastResponse"/> sets the mDNS "QU" bit (answer by unicast).</summary>
    public static byte[] BuildQuery(ushort id, IEnumerable<(string Name, ushort Type)> questions, bool recursionDesired, bool unicastResponse = false)
    {
        var qs = questions.ToList();
        var buf = new List<byte>(64);
        void U16(int v) { buf.Add((byte)(v >> 8)); buf.Add((byte)v); }
        U16(id); U16(recursionDesired ? 0x0100 : 0); U16(qs.Count); U16(0); U16(0); U16(0);
        foreach (var (name, type) in qs)
        {
            foreach (var label in name.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var bytes = Encoding.UTF8.GetBytes(label);
                if (bytes.Length > 63) throw new ArgumentException("DNS label too long.", nameof(questions));
                buf.Add((byte)bytes.Length);
                buf.AddRange(bytes);
            }
            buf.Add(0);
            U16(type);
            U16(unicastResponse ? 0x8001 : 0x0001);
        }
        return buf.ToArray();
    }

    /// <summary>The mDNS query a scan sends to one device (legacy unicast): its reverse name and the services it offers.</summary>
    public static byte[] BuildMdnsQuery(IPAddress ip) =>
        BuildQuery(0, [(ReverseName(ip), TypePtr), ("_services._dns-sd._udp.local", TypePtr)], false, unicastResponse: true);

    /// <summary>Response code (0 = no error) and every answer, authority and additional record; null when not a DNS response.</summary>
    public static (int Rcode, List<DnsRecord> Records)? ParseResponse(byte[] b)
    {
        try
        {
            if (b.Length < 12 || (b[2] & 0x80) == 0) return null;   // QR bit: must be a response
            var rcode = b[3] & 0x0F;
            int qd = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(4)), an = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(6)),
                ns = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(8)), ar = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(10));
            var pos = 12;
            for (var i = 0; i < qd; i++) { ReadName(b, ref pos); pos += 4; }
            var records = new List<DnsRecord>();
            for (var i = 0; i < an + ns + ar && pos + 10 <= b.Length; i++)
            {
                var name = ReadName(b, ref pos);
                var type = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos));
                var len = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos + 8));
                var data = pos + 10;
                if (data + len > b.Length) break;
                string text = "";
                switch (type)
                {
                    case TypeA when len == 4: text = new IPAddress(b.AsSpan(data, 4)).ToString(); break;
                    case TypePtr or 5 or TypeNs: { var p = data; text = ReadName(b, ref p); break; }
                    case TypeSrv when len >= 7: { var p = data + 6; text = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(data + 4)) + " " + ReadName(b, ref p); break; }
                }
                records.Add(new DnsRecord(name, type, text));
                pos = data + len;
            }
            return (rcode, records);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or FormatException) { return null; }
    }

    private static string ReadName(byte[] b, ref int pos)
    {
        var labels = new List<string>();
        var p = pos;
        var jumped = false;
        for (var jumps = 0; ; )
        {
            if (p >= b.Length) throw new FormatException("Name runs past the packet.");
            int len = b[p];
            if (len == 0) { p++; break; }
            if ((len & 0xC0) == 0xC0)
            {
                if (p + 1 >= b.Length || ++jumps > 32) throw new FormatException("Bad name pointer.");
                var target = ((len & 0x3F) << 8) | b[p + 1];
                if (!jumped) pos = p + 2;
                jumped = true;
                p = target;
                continue;
            }
            if (p + 1 + len > b.Length) throw new FormatException("Label runs past the packet.");
            labels.Add(Encoding.UTF8.GetString(b, p + 1, len));
            p += 1 + len;
        }
        if (!jumped) pos = p;
        return string.Join('.', labels);
    }

    /// <summary>What an mDNS answer says about a device: its .local host name and the service types it announces.</summary>
    public static (string? Host, List<string> Services) ReadMdns(IEnumerable<DnsRecord> records)
    {
        string? host = null;
        var services = new List<string>();
        foreach (var r in records)
        {
            if (r.Type == TypePtr && r.Name.EndsWith(".in-addr.arpa", StringComparison.OrdinalIgnoreCase) && r.Data.Length > 0) host ??= r.Data.TrimEnd('.');
            else if (r.Type == TypePtr && r.Name.Equals("_services._dns-sd._udp.local", StringComparison.OrdinalIgnoreCase) && r.Data.Length > 0) services.Add(r.Data.TrimEnd('.'));
            else if (r.Type == TypePtr && r.Name.StartsWith('_') && r.Name.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) services.Add(r.Name.TrimEnd('.'));
            else if (r.Type == TypeA && r.Name.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) host ??= r.Name.TrimEnd('.');
            else if (r.Type == TypeSrv && r.Data.Split(' ') is [_, var target] && target.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) host ??= target.TrimEnd('.');
        }
        return (host, services.Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList());
    }

    // ---- NetBIOS node status (UDP 137) -----------------------------------------------------------------------------

    public static byte[] BuildNbstatQuery(ushort id)
    {
        var b = new byte[50];
        BinaryPrimitives.WriteUInt16BigEndian(b, id);
        b[5] = 1;                                   // one question
        b[12] = 0x20;                               // encoded name length
        // "*" padded with NUL to 16 bytes, first-level encoded (each nibble + 'A').
        var raw = new byte[16];
        raw[0] = (byte)'*';
        for (var i = 0; i < 16; i++)
        {
            b[13 + i * 2] = (byte)('A' + (raw[i] >> 4));
            b[14 + i * 2] = (byte)('A' + (raw[i] & 0x0F));
        }
        b[45] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(46), TypeNbstat);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(48), 1);
        return b;
    }

    public sealed record NetBiosName(string Name, byte Suffix, bool Group);

    /// <summary>Names registered by the computer and the MAC address of its adapter (null when the device reports zeros).</summary>
    public static (List<NetBiosName> Names, string? Mac)? ParseNbstat(byte[] b)
    {
        try
        {
            if (b.Length < 57 || (b[2] & 0x80) == 0) return null;
            var pos = 12;
            ReadName(b, ref pos);
            var type = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos));
            if (type != TypeNbstat) return null;
            pos += 10;                              // type, class, TTL, data length
            int count = b[pos++];
            var names = new List<NetBiosName>();
            for (var i = 0; i < count && pos + 18 <= b.Length; i++, pos += 18)
            {
                var name = Encoding.ASCII.GetString(b, pos, 15).TrimEnd(' ', '\0');
                var flags = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos + 16));
                names.Add(new NetBiosName(name, b[pos + 15], (flags & 0x8000) != 0));
            }
            var mac = pos + 6 <= b.Length ? MacFromBytes(b.AsSpan(pos, 6)) : null;
            return (names, IsUsableMac(mac) ? mac : null);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or FormatException) { return null; }
    }

    /// <summary>The computer name (unique workstation name, suffix 0x00) and the workgroup or domain (group name, suffix 0x00).</summary>
    public static (string? Computer, string? Workgroup) ReadNetBios(IEnumerable<NetBiosName> names)
    {
        var list = names.ToList();
        return (list.FirstOrDefault(n => n.Suffix == 0 && !n.Group)?.Name, list.FirstOrDefault(n => n.Suffix == 0 && n.Group)?.Name);
    }

    // ---- SSDP (UPnP, UDP 1900) -------------------------------------------------------------------------------------

    public static byte[] BuildMSearch(string host, int mx) => Encoding.ASCII.GetBytes(
        $"M-SEARCH * HTTP/1.1\r\nHOST: {host}:1900\r\nMAN: \"ssdp:discover\"\r\nMX: {mx}\r\nST: ssdp:all\r\nUSER-AGENT: Zentriq/1.0 UPnP/1.1 Zentriq-Discovery/1.0\r\n\r\n");

    /// <summary>Headers of an SSDP answer (case-insensitive); null when it is not an HTTP-over-UDP answer.</summary>
    public static Dictionary<string, string>? ParseSsdp(byte[] b)
    {
        var text = Encoding.UTF8.GetString(b);
        if (!text.StartsWith("HTTP/1.", StringComparison.Ordinal) && !text.StartsWith("NOTIFY", StringComparison.Ordinal)) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split("\r\n").Skip(1))
        {
            var i = line.IndexOf(':');
            if (i > 0) headers.TryAdd(line[..i].Trim(), line[(i + 1)..].Trim());
        }
        return headers;
    }

    // ---- NTP (UDP 123) -----------------------------------------------------------------------------------------------

    public static byte[] BuildNtpRequest()
    {
        var b = new byte[48];
        b[0] = 0x1B;                                // version 3, client mode
        return b;
    }

    /// <summary>The stratum of an NTP server answer; null when not a server answer.</summary>
    public static int? ParseNtp(byte[] b) => b.Length >= 48 && (b[0] & 0x07) is 4 or 5 ? b[1] : null;

    // ---- DNS server (UDP 53) -----------------------------------------------------------------------------------------

    /// <summary>A query for the root name servers: any answer, even "refused", proves a DNS service.</summary>
    public static byte[] BuildDnsServerProbe(ushort id) => BuildQuery(id, [(".", TypeNs)], recursionDesired: false);

    // ---- helpers -----------------------------------------------------------------------------------------------------

    public static bool IsIPv4(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetwork;
}
