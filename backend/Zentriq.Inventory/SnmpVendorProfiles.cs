using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory;

/// <summary>A value a vendor MIB adds to the device page (HA state, sessions, signed-in users …).</summary>
public sealed class SnmpFactDefinition
{
    public SnmpFactDefinition(string label, string oid, Func<string, string?>? format = null) { Label = label; Oid = oid; Format = format; }
    public string Label { get; }
    public string Oid { get; }
    public Func<string, string?>? Format { get; }
}

/// <summary>
/// What Zentriq reads from one vendor's devices over SNMP, on top of the standard MIBs: the vendor's own model, serial
/// number and firmware objects, how to read the firmware and model from sysDescr, which device type its product lines
/// are, extra tables (controller access-point lists) and values shown on the device page. Matched by the device's
/// sysObjectID (enterprise subtree), by words in sysDescr, or by a probe object that only that vendor answers.
/// Built-in profiles cover Cisco, HPE / Aruba, Juniper, Fortinet, Palo Alto Networks, MikroTik, Ubiquiti, Dell and
/// others; administrators add their own (custom profiles, stored in the database) for anything else.
/// </summary>
public sealed class SnmpVendorProfile
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "";
    public bool Builtin { get; set; } = true;
    /// <summary>sysObjectID prefixes ("1.3.6.1.4.1.12356."); the longest matching prefix of any profile wins.</summary>
    public string[] ObjectIdPrefixes { get; set; } = new string[0];
    /// <summary>Lower-case words in sysDescr that identify the vendor when the sysObjectID is generic (Net-SNMP on Linux).</summary>
    public string[] DescrWords { get; set; } = new string[0];
    /// <summary>A scalar only this vendor answers; asked when the sysObjectID is generic.</summary>
    public string? ProbeOid { get; set; }
    /// <summary>The device type when the probe object answered and nothing else says (a UniFi access point).</summary>
    public string? ProbeType { get; set; }
    public string? ModelOid { get; set; }
    public string? SerialOid { get; set; }
    public string? FirmwareOid { get; set; }
    public string? HardwareOid { get; set; }
    public Func<string, string?>? FirmwareFormat { get; set; }
    /// <summary>Firmware from sysDescr: the first non-empty capture group.</summary>
    public Regex? FirmwareFromDescr { get; set; }
    /// <summary>Model from sysDescr: the capture groups joined with a space.</summary>
    public Regex? ModelFromDescr { get; set; }
    /// <summary>Device type when nothing more specific matches (single-product vendors: firewall, load balancer …).</summary>
    public string? DefaultType { get; set; }
    public KeyValuePair<string, string>[] TypeByObjectId { get; set; } = new KeyValuePair<string, string>[0];
    /// <summary>(lower-case word in sysDescr, type), first match wins.</summary>
    public KeyValuePair<string, string>[] TypeByDescr { get; set; } = new KeyValuePair<string, string>[0];
    public SnmpFactDefinition[] Facts { get; set; } = new SnmpFactDefinition[0];
    /// <summary>Tables walked for this vendor only (wireless controller access-point tables).</summary>
    public string[] Columns { get; set; } = new string[0];
    /// <summary>CPU and memory scalars (percent) for devices without HOST-RESOURCES-MIB.</summary>
    public string? CpuOid { get; set; }
    public string? MemoryOid { get; set; }

    /// <summary>Scalars to GET once the profile is known.</summary>
    public IEnumerable<string> ScalarOids()
    {
        foreach (var o in new[] { ModelOid, SerialOid, FirmwareOid, HardwareOid, CpuOid, MemoryOid })
            if (o != null) yield return o;
        foreach (var f in Facts) yield return f.Oid;
    }

    public string? TypeFor(string? sysObjectId, string descrLower)
    {
        string? best = null; var len = -1;
        if (sysObjectId != null)
            foreach (var kv in TypeByObjectId)
                if (SnmpVendorProfiles.Under(sysObjectId, kv.Key) && kv.Key.Length > len) { best = kv.Value; len = kv.Key.Length; }
        if (best != null) return best;
        foreach (var kv in TypeByDescr)
            if (descrLower.Contains(kv.Key)) return kv.Value;
        return DefaultType;
    }
}

/// <summary>The result of applying a vendor profile to one device's SNMP values.</summary>
public sealed class VendorDetails
{
    public SnmpVendorProfile? Profile { get; set; }
    public string? Model { get; set; }
    public string? Serial { get; set; }
    public string? Firmware { get; set; }
    /// <summary>The firmware from the vendor's own object (preferred over ENTITY-MIB); null when only sysDescr gave one.</summary>
    public string? FirmwareFromObject { get; set; }
    public string? Hardware { get; set; }
    public string? DeviceType { get; set; }
    public int? CpuPercent { get; set; }
    public int? MemoryPercent { get; set; }
    public List<NetFact> Facts { get; set; } = new List<NetFact>();
}

public static class SnmpVendorProfiles
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static Regex R(string pattern) => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
    private static KeyValuePair<string, string> P(string k, string v) => new KeyValuePair<string, string>(k, v);

    // Wireless controller access-point tables (walked only for these vendors).
    /// <summary>AIRESPACE-WIRELESS-MIB bsnAPTable (Cisco AireOS / Catalyst 9800): index = the AP's base radio MAC (6 octets).</summary>
    public const string CiscoApName = "1.3.6.1.4.1.14179.2.2.1.1.3";
    public const string CiscoApModel = "1.3.6.1.4.1.14179.2.2.1.1.16";
    public const string CiscoApIp = "1.3.6.1.4.1.14179.2.2.1.1.19";
    /// <summary>WLSX-WLAN-MIB wlsxWlanAPTable (Aruba mobility controllers / gateways): index = the AP's MAC.</summary>
    public const string ArubaApIp = "1.3.6.1.4.1.14823.2.2.1.5.2.1.4.1.2";
    public const string ArubaApName = "1.3.6.1.4.1.14823.2.2.1.5.2.1.4.1.3";
    public const string ArubaApModel = "1.3.6.1.4.1.14823.2.2.1.5.2.1.4.1.13";
    public static readonly string[] IpColumns = { CiscoApIp, ArubaApIp };

    private static string? FortiVersion(string v)
    {
        // "v7.2.5,build1517,230606 (GA.F)" → "7.2.5 build 1517"
        var parts = v.Split(',');
        var ver = parts[0].Trim().TrimStart('v', 'V');
        if (ver.Length == 0) return null;
        var build = parts.Length > 1 && parts[1].Trim().StartsWith("build", StringComparison.OrdinalIgnoreCase) ? " build " + parts[1].Trim().Substring(5) : "";
        return ver + build;
    }

    private static string? FortiHa(string v) => v switch { "1" => "Standalone", "2" => "Active-active", "3" => "Active-passive", _ => null };
    private static string? Number(string v) => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n.ToString("N0", CultureInfo.InvariantCulture) : null;
    private static string? Text(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    public static readonly IReadOnlyList<SnmpVendorProfile> Builtin = new List<SnmpVendorProfile>
    {
        new SnmpVendorProfile
        {
            Key = "cisco", Name = "Cisco IOS, IOS XE, NX-OS, ASA and wireless controllers", Vendor = "Cisco",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.9." }, DescrWords = new[] { "cisco ios", "cisco nx-os", "cisco adaptive security" },
            FirmwareFromDescr = R(@"Version\s+([0-9][0-9A-Za-z.()\-:]*[0-9A-Za-z)])"),
            TypeByDescr = new[]
            {
                P("adaptive security appliance", "firewall"), P("firepower", "firewall"), P("cisco controller", "wireless_controller"),
                P("aireos", "wireless_controller"), P("catalyst 9800", "wireless_controller"), P("c9800", "wireless_controller"),
                P("ios xr", "router"), P("ios-xr", "router"),
            },
            Columns = new[] { CiscoApName, CiscoApModel, CiscoApIp },
        },
        new SnmpVendorProfile
        {
            Key = "hpe-aruba", Name = "HPE / Aruba switches (ArubaOS-Switch, AOS-CX) and Aruba controllers", Vendor = "HPE Aruba",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.11.2.3.7.", "1.3.6.1.4.1.47196.", "1.3.6.1.4.1.14823." },
            DescrWords = new[] { "procurve", "arubaos", "aruba os-cx", "aos-cx" },
            // "HP J9775A 2530-48G Switch, revision YA.16.02.0012, ROM …" · "Aruba JL659A 6300M … FL.10.08.1021" · "ArubaOS (MODEL: Aruba7010), Version 8.10.0.5"
            FirmwareFromDescr = R(@"revision\s+([A-Z]{1,3}\.[0-9][0-9.]*)|\b([A-Z]{2}\.[0-9]{2}\.[0-9]{2}\.[0-9]{4,})\b|ArubaOS.*?Version\s+([0-9][0-9.]*)"),
            ModelFromDescr = R(@"\b((?:JL|JH|JG|J|R)[0-9]{3,4}[A-Z])\s+([^,]+?)(?:\s+(?:Switch|Swch))?(?:,|\s+[A-Z]{2}\.[0-9])|MODEL:\s*([^)]+)\)"),
            TypeByObjectId = new[] { P("1.3.6.1.4.1.14823.1.1.", "wireless_controller") },
            TypeByDescr = new[] { P("arubaos (model", "wireless_controller"), P("instant", "access_point"), P("switch", "switch"), P("swch", "switch"), P("aos-cx", "switch") },
            Columns = new[] { ArubaApName, ArubaApModel, ArubaApIp },
        },
        new SnmpVendorProfile
        {
            Key = "juniper", Name = "Juniper Networks (Junos: EX, QFX, SRX, MX)", Vendor = "Juniper Networks",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.2636." }, DescrWords = new[] { "junos" },
            ModelOid = "1.3.6.1.4.1.2636.3.1.2.0",    // jnxBoxDescr
            SerialOid = "1.3.6.1.4.1.2636.3.1.3.0",   // jnxBoxSerialNo
            // "Juniper Networks, Inc. ex2300-24p Ethernet Switch, kernel JUNOS 21.4R3-S4.9, Build date …"
            FirmwareFromDescr = R(@"JUNOS\s+([0-9][0-9A-Za-z.\-]*[0-9A-Za-z])"),
            ModelFromDescr = R(@"Inc\.\s+([a-z]{2,4}[0-9][0-9a-z\-]*)"),
            TypeByDescr = new[] { P("srx", "firewall"), P("ethernet switch", "switch"), P("qfx", "switch"), P(" ex2", "switch"), P(" ex3", "switch"), P(" ex4", "switch"),
                P(" mx", "router"), P("ptx", "router"), P("acx", "router"), P("internet router", "router") },
        },
        new SnmpVendorProfile
        {
            Key = "fortinet", Name = "Fortinet (FortiGate, FortiSwitch, FortiAP)", Vendor = "Fortinet",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.12356." }, DescrWords = new[] { "fortigate", "fortios", "fortiswitch" },
            SerialOid = "1.3.6.1.4.1.12356.100.1.1.1.0",          // fnSysSerial
            FirmwareOid = "1.3.6.1.4.1.12356.101.4.1.1.0",        // fgSysVersion "v7.2.5,build1517,…"
            FirmwareFormat = FortiVersion,
            CpuOid = "1.3.6.1.4.1.12356.101.4.1.3.0",             // fgSysCpuUsage
            MemoryOid = "1.3.6.1.4.1.12356.101.4.1.4.0",          // fgSysMemUsage
            ModelFromDescr = R(@"(Forti(?:Gate|Switch|AP|WiFi)[- ]?[0-9A-Za-z\-]+)"),
            FirmwareFromDescr = R(@"v([0-9]+\.[0-9]+\.[0-9]+)"),
            DefaultType = "firewall",
            TypeByObjectId = new[] { P("1.3.6.1.4.1.12356.101.", "firewall"), P("1.3.6.1.4.1.12356.106.", "switch"), P("1.3.6.1.4.1.12356.120.", "access_point") },
            TypeByDescr = new[] { P("fortiswitch", "switch"), P("fortiap", "access_point") },
            Facts = new[]
            {
                new SnmpFactDefinition("HA mode", "1.3.6.1.4.1.12356.101.13.1.1.0", FortiHa),
                new SnmpFactDefinition("Active sessions", "1.3.6.1.4.1.12356.101.4.1.8.0", Number),
            },
        },
        new SnmpVendorProfile
        {
            Key = "paloalto", Name = "Palo Alto Networks (PAN-OS firewalls)", Vendor = "Palo Alto Networks",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.25461." }, DescrWords = new[] { "palo alto networks" },
            FirmwareOid = "1.3.6.1.4.1.25461.2.1.2.1.1.0",        // panSysSwVersion
            HardwareOid = "1.3.6.1.4.1.25461.2.1.2.1.2.0",        // panSysHwVersion
            SerialOid = "1.3.6.1.4.1.25461.2.1.2.1.3.0",          // panSysSerialNumber
            ModelOid = "1.3.6.1.4.1.25461.2.1.2.2.1.0",           // panChassisType
            ModelFromDescr = R(@"\b(PA-[0-9]+[A-Za-z]*|VM-[0-9]+)\b"),
            DefaultType = "firewall",
            Facts = new[]
            {
                new SnmpFactDefinition("HA state", "1.3.6.1.4.1.25461.2.1.2.1.11.0", Text),
                new SnmpFactDefinition("HA mode", "1.3.6.1.4.1.25461.2.1.2.1.13.0", Text),
                new SnmpFactDefinition("Active sessions", "1.3.6.1.4.1.25461.2.1.2.3.3.0", Number),
                new SnmpFactDefinition("GlobalProtect tunnels", "1.3.6.1.4.1.25461.2.1.2.5.1.3.0", Number),
            },
        },
        new SnmpVendorProfile
        {
            Key = "mikrotik", Name = "MikroTik (RouterOS routers, CRS switches, wireless)", Vendor = "MikroTik",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.14988." }, DescrWords = new[] { "routeros", "mikrotik" },
            FirmwareOid = "1.3.6.1.4.1.14988.1.1.4.4.0",          // mtxrLicVersion (RouterOS version)
            SerialOid = "1.3.6.1.4.1.14988.1.1.7.3.0",            // mtxrSerialNumber
            HardwareOid = "1.3.6.1.4.1.14988.1.1.7.4.0",          // mtxrFirmwareVersion (RouterBOOT)
            ModelOid = "1.3.6.1.4.1.14988.1.1.7.8.0",             // mtxrBoardName
            ModelFromDescr = R(@"RouterOS\s+([A-Za-z][^\s]*)"),
            FirmwareFromDescr = R(@"RouterOS\s+v?([0-9][0-9.]*)"),
            DefaultType = "router",
            TypeByDescr = new[] { P("routeros crs", "switch"), P("routeros cap", "access_point"), P("routeros wap", "access_point") },
            Facts = new[] { new SnmpFactDefinition("RouterBOOT", "1.3.6.1.4.1.14988.1.1.7.4.0", Text) },
        },
        new SnmpVendorProfile
        {
            Key = "ubiquiti", Name = "Ubiquiti (UniFi access points and switches, EdgeRouter, EdgeSwitch)", Vendor = "Ubiquiti",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.41112.", "1.3.6.1.4.1.10002." },
            DescrWords = new[] { "edgeswitch", "edgeos", "unifi", "usw-", "uap-", "u6-", "u7-", "udm" },
            ProbeOid = "1.3.6.1.4.1.41112.1.6.3.3.0",            // unifiApSystemModel
            ProbeType = "access_point",
            ModelOid = "1.3.6.1.4.1.41112.1.6.3.3.0",
            FirmwareOid = "1.3.6.1.4.1.41112.1.6.3.6.0",         // unifiApSystemVersion
            // "EdgeSwitch 24-Port Lite, 1.9.3.5175931, Linux …" · "USW-24-PoE, 6.5.59.14777, Linux …" · "EdgeOS v2.0.9-hotfix.6…"
            ModelFromDescr = R(@"^(EdgeSwitch [^,]+|USW-[A-Za-z0-9\-]+|UAP-[A-Za-z0-9\-]+|U[67]-[A-Za-z0-9\-]+)"),
            FirmwareFromDescr = R(@"EdgeOS\s+v([0-9][0-9A-Za-z.\-]*)|,\s*([0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)"),
            TypeByObjectId = new[] { P("1.3.6.1.4.1.41112.1.5.", "router"), P("1.3.6.1.4.1.41112.1.6.", "access_point") },
            TypeByDescr = new[] { P("edgeswitch", "switch"), P("usw-", "switch"), P("edgeos", "router"), P("udm", "router"),
                P("uap", "access_point"), P("u6-", "access_point"), P("u7-", "access_point") },
        },
        new SnmpVendorProfile
        {
            Key = "dell", Name = "Dell Networking (OS10, OS9 / Force10, N-Series, PowerConnect)", Vendor = "Dell",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.674.10895.", "1.3.6.1.4.1.674.11000.5000.", "1.3.6.1.4.1.6027." },
            DescrWords = new[] { "dell emc networking", "dell networking", "powerconnect" },
            // OS10: "…System Description: S5248F-ON … OS Version: 10.5.2.3" · N-Series: "Dell EMC Networking N3248TE-ON, 6.7.1.4, Linux …"
            // OS9: "Dell Networking OS … Application Software Version: 9.14(2.4)"
            FirmwareFromDescr = R(@"OS Version:\s*([0-9][0-9A-Za-z.\-]*)|Application Software Version:\s*([0-9][0-9A-Za-z.()]*)|,\s*([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)"),
            ModelFromDescr = R(@"System Description:\s*([A-Za-z0-9\-]+)|Networking\s+(N[0-9]{4}[A-Za-z0-9\-]*)|PowerConnect\s+([0-9]{4}[A-Za-z]*)|System Type:\s*([A-Za-z0-9\-]+)"),
            DefaultType = "switch",
        },
        new SnmpVendorProfile
        {
            Key = "arista", Name = "Arista Networks (EOS)", Vendor = "Arista",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.30065." }, DescrWords = new[] { "arista networks eos" },
            FirmwareFromDescr = R(@"EOS version\s+([0-9][0-9A-Za-z.\-]*)"),
            ModelFromDescr = R(@"running on an Arista Networks\s+([A-Za-z0-9\-]+)"),
            DefaultType = "switch",
        },
        new SnmpVendorProfile
        {
            Key = "extreme", Name = "Extreme Networks (ExtremeXOS, VOSS)", Vendor = "Extreme Networks",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.1916.", "1.3.6.1.4.1.2272." }, DescrWords = new[] { "extremexos" },
            FirmwareFromDescr = R(@"version\s+([0-9][0-9.]*)"),
            ModelFromDescr = R(@"ExtremeXOS\s*\(([^)]+)\)"),
            DefaultType = "switch",
        },
        new SnmpVendorProfile
        {
            Key = "huawei", Name = "Huawei (VRP switches, routers, firewalls)", Vendor = "Huawei",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.2011." }, DescrWords = new[] { "huawei versatile routing platform" },
            FirmwareFromDescr = R(@"\b(V[0-9]{3}R[0-9]{3}C[0-9]{2}[A-Za-z0-9]*)"),
            ModelFromDescr = R(@"\b((?:S|CE|AR|NE|USG)[0-9]{2,5}[A-Za-z0-9\-]*)"),
            TypeByDescr = new[] { P("usg", "firewall"), P("eudemon", "firewall") },
        },
        new SnmpVendorProfile
        {
            Key = "f5", Name = "F5 BIG-IP", Vendor = "F5",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.3375." }, DescrWords = new[] { "big-ip" },
            ModelOid = "1.3.6.1.4.1.3375.2.1.3.5.2.0",            // sysPlatformInfoMarketingName
            FirmwareOid = "1.3.6.1.4.1.3375.2.1.4.2.0",           // sysProductVersion
            SerialOid = "1.3.6.1.4.1.3375.2.1.3.3.3.0",           // sysGeneralChassisSerialNum
            DefaultType = "load_balancer",
        },
        new SnmpVendorProfile
        {
            Key = "citrix", Name = "Citrix / NetScaler ADC", Vendor = "Citrix",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.5951." }, DescrWords = new[] { "netscaler" },
            FirmwareFromDescr = R(@"NS([0-9][0-9.]*:\s*Build\s+[0-9][0-9.]*)"),
            DefaultType = "load_balancer",
        },
        new SnmpVendorProfile
        {
            Key = "adc", Name = "Other load balancers (Kemp, A10, Radware)", Vendor = "",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.12196.", "1.3.6.1.4.1.22610.", "1.3.6.1.4.1.89." },
            DescrWords = new[] { "loadmaster", "acos", "alteon" },
            FirmwareFromDescr = R(@"(?:version|ACOS)\s+([0-9][0-9A-Za-z.\-]*)"),
            DefaultType = "load_balancer",
        },
        new SnmpVendorProfile
        {
            Key = "sonicwall", Name = "SonicWall", Vendor = "SonicWall",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.8741." }, DescrWords = new[] { "sonicwall", "sonicos" },
            ModelOid = "1.3.6.1.4.1.8741.2.1.1.1.0", SerialOid = "1.3.6.1.4.1.8741.2.1.1.2.0", FirmwareOid = "1.3.6.1.4.1.8741.2.1.1.3.0",
            DefaultType = "firewall",
            TypeByDescr = new[] { P("secure mobile access", "vpn_gateway"), P("sma ", "vpn_gateway") },
        },
        new SnmpVendorProfile
        {
            Key = "checkpoint", Name = "Check Point", Vendor = "Check Point",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.2620." }, DescrWords = new[] { "check point" },
            DefaultType = "firewall",
        },
        new SnmpVendorProfile
        {
            Key = "vpn", Name = "VPN appliances (Ivanti / Pulse Connect Secure, OpenVPN Access Server, Array)", Vendor = "",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.12532." }, DescrWords = new[] { "pulse connect secure", "ivanti connect secure", "openvpn access server", "array networks ag" },
            FirmwareOid = "1.3.6.1.4.1.12532.6.0",                // productVersion (PULSESECURE-PSG-MIB)
            DefaultType = "vpn_gateway",
            Facts = new[] { new SnmpFactDefinition("Signed-in users", "1.3.6.1.4.1.12532.2.0", Number) },
        },
        new SnmpVendorProfile
        {
            Key = "wireless", Name = "Wireless controllers (Ruckus SmartZone, Cambium cnMaestro, Extreme)", Vendor = "",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.25053.1.4.", "1.3.6.1.4.1.25053.1.2." }, DescrWords = new[] { "smartzone", "zonedirector", "virtual smartzone" },
            DefaultType = "wireless_controller",
        },
        new SnmpVendorProfile
        {
            Key = "synology", Name = "Synology NAS", Vendor = "Synology",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.6574." }, DescrWords = new[] { "diskstation", "rackstation", "synology" },
            ProbeOid = "1.3.6.1.4.1.6574.1.5.1.0",
            ModelOid = "1.3.6.1.4.1.6574.1.5.1.0", SerialOid = "1.3.6.1.4.1.6574.1.5.2.0", FirmwareOid = "1.3.6.1.4.1.6574.1.5.3.0",
            DefaultType = "storage",
        },
        new SnmpVendorProfile
        {
            Key = "nas", Name = "Other NAS (QNAP, TrueNAS, Netgear ReadyNAS, Asustor)", Vendor = "",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.24681.", "1.3.6.1.4.1.50536." }, DescrWords = new[] { "qnap", "truenas", "freenas", "readynas", "asustor" },
            DefaultType = "storage",
        },
        new SnmpVendorProfile
        {
            Key = "netapp", Name = "NetApp ONTAP", Vendor = "NetApp",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.789." }, DescrWords = new[] { "netapp", "ontap" },
            FirmwareOid = "1.3.6.1.4.1.789.1.1.2.0", ModelOid = "1.3.6.1.4.1.789.1.1.5.0", SerialOid = "1.3.6.1.4.1.789.1.1.9.0",
            DefaultType = "san",
        },
        new SnmpVendorProfile
        {
            Key = "san", Name = "SAN storage and Fibre Channel switches (Brocade, Pure Storage, HPE 3PAR / Primera / Nimble, Dell EMC)", Vendor = "",
            ObjectIdPrefixes = new[] { "1.3.6.1.4.1.1588.", "1.3.6.1.4.1.40482.", "1.3.6.1.4.1.12925.", "1.3.6.1.4.1.37447.", "1.3.6.1.4.1.1139." },
            DescrWords = new[] { "fabric os", "purity", "3par", "primera", "nimble", "powerstore", "dell emc unity", "powervault", "storwize", "flashsystem", "eternus" },
            FirmwareOid = "1.3.6.1.4.1.1588.2.1.1.1.1.6.0",       // Brocade swFirmwareVersion (others: ENTITY-MIB or sysDescr)
            FirmwareFromDescr = R(@"(?:Fabric OS|Purity(?://FA)?|OS)\s+v?([0-9][0-9A-Za-z.\-]*)"),
            DefaultType = "san",
        },
    };

    private static volatile IReadOnlyList<SnmpVendorProfile> _custom = new List<SnmpVendorProfile>();

    /// <summary>Custom profiles from the database (the Worker reloads them at the start of every scan).</summary>
    public static IReadOnlyList<SnmpVendorProfile> Custom { get => _custom; set => _custom = value ?? new List<SnmpVendorProfile>(); }

    /// <summary>The OID is the prefix or lies under it.</summary>
    public static bool Under(string oid, string prefix)
    {
        var p = prefix.TrimEnd('.');
        return oid == p || oid.StartsWith(p + ".", StringComparison.Ordinal);
    }

    /// <summary>
    /// The profile for a device: the longest sysObjectID prefix (a custom profile wins a tie), else words in sysDescr,
    /// else a probe object the device answered. Null when no profile fits (standard MIBs only).
    /// </summary>
    public static SnmpVendorProfile? Match(string? sysObjectId, string? sysDescr, IReadOnlyDictionary<string, string>? values = null, IReadOnlyList<SnmpVendorProfile>? custom = null)
    {
        var all = (custom ?? Custom).Concat(Builtin).ToList();
        SnmpVendorProfile? best = null; var len = -1;
        if (!string.IsNullOrEmpty(sysObjectId))
            foreach (var p in all)
                foreach (var prefix in p.ObjectIdPrefixes)
                    if (Under(sysObjectId!, prefix) && prefix.TrimEnd('.').Length > len) { best = p; len = prefix.TrimEnd('.').Length; }
        if (best != null) return best;
        var d = (sysDescr ?? "").ToLowerInvariant();
        if (d.Length > 0)
            foreach (var p in all)
                if (p.DescrWords.Any(w => d.Contains(w))) return p;
        if (values != null)
            foreach (var p in all)
                if (p.ProbeOid != null && values.TryGetValue(p.ProbeOid, out var pv) && !string.IsNullOrWhiteSpace(pv)) return p;
        return null;
    }

    /// <summary>Probe objects to ask a device whose sysObjectID names no vendor profile (Net-SNMP on a NAS or access point).</summary>
    public static IEnumerable<string> ProbeOids() => Builtin.Concat(Custom).Where(p => p.ProbeOid != null).Select(p => p.ProbeOid!).Distinct();

    public static VendorDetails Apply(SnmpVendorProfile? profile, IReadOnlyDictionary<string, string> v, string? sysObjectId, string? sysDescr)
    {
        var r = new VendorDetails { Profile = profile };
        if (profile == null) return r;
        string? Get(string? oid) => oid != null && v.TryGetValue(oid, out var s) && !string.IsNullOrWhiteSpace(s) && !s.StartsWith("NoSuch", StringComparison.Ordinal) ? s.Trim() : null;
        var descr = sysDescr ?? "";
        r.Model = Clean(Get(profile.ModelOid)) ?? Clean(FirstGroups(profile.ModelFromDescr, descr, joinAll: true));
        r.Serial = Clean(Get(profile.SerialOid));
        var fw = Get(profile.FirmwareOid);
        if (fw != null && profile.FirmwareFormat != null) fw = profile.FirmwareFormat(fw);
        r.FirmwareFromObject = Clean(fw);
        r.Firmware = r.FirmwareFromObject ?? Clean(FirstGroups(profile.FirmwareFromDescr, descr, joinAll: false));
        r.Hardware = Clean(Get(profile.HardwareOid));
        r.DeviceType = profile.TypeFor(sysObjectId, descr.ToLowerInvariant());
        if (r.DeviceType == null && profile.ProbeType != null && Get(profile.ProbeOid) != null) r.DeviceType = profile.ProbeType;
        if (int.TryParse(Get(profile.CpuOid), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cpu) && cpu >= 0 && cpu <= 100) r.CpuPercent = cpu;
        if (int.TryParse(Get(profile.MemoryOid), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mem) && mem >= 0 && mem <= 100) r.MemoryPercent = mem;
        foreach (var f in profile.Facts)
        {
            var raw = Get(f.Oid);
            if (raw == null) continue;
            var text = f.Format != null ? f.Format(raw) : raw;
            if (!string.IsNullOrWhiteSpace(text)) r.Facts.Add(new NetFact { Label = f.Label, Value = text!.Length > 120 ? text.Substring(0, 120) : text });
        }
        if (r.Hardware != null && profile.Key != "mikrotik") r.Facts.Add(new NetFact { Label = "Hardware version", Value = r.Hardware });
        return r;
    }

    /// <summary>A firmware version from sysDescr for devices without a vendor profile ("… Version 3.2.1 …").</summary>
    public static string? GenericFirmware(string? sysDescr) => Clean(FirstGroups(GenericVersion, sysDescr ?? "", joinAll: false));
    private static readonly Regex GenericVersion = R(@"\b(?:version|ver\.?|firmware|software)[:\s]+v?([0-9]+(?:\.[0-9A-Za-z()\-]+)+)");

    private static string? FirstGroups(Regex? rx, string text, bool joinAll)
    {
        if (rx == null || text.Length == 0) return null;
        try
        {
            var m = rx.Match(text);
            if (!m.Success) return null;
            var groups = new List<string>();
            for (var i = 1; i < m.Groups.Count; i++)
                if (m.Groups[i].Success && m.Groups[i].Value.Trim().Length > 0) groups.Add(m.Groups[i].Value.Trim());
            if (groups.Count == 0) return null;
            return joinAll ? string.Join(" ", groups) : groups[0];
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static string? Clean(string? s)
    {
        if (s == null) return null;
        var t = s.Trim().Trim('\0', '"').Trim();
        if (t.Length == 0 || t == "0" || t.Equals("unknown", StringComparison.OrdinalIgnoreCase) || t.Equals("n/a", StringComparison.OrdinalIgnoreCase)) return null;
        return t.Length > 120 ? t.Substring(0, 120) : t;
    }

    /// <summary>A custom profile as an administrator defined it (the database row).</summary>
    public static SnmpVendorProfile FromCustom(string key, string name, string? vendor, string objectIdPrefix, string? deviceType,
        string? modelOid, string? serialOid, string? firmwareOid, string? firmwareRegex)
    {
        Regex? rx = null;
        if (!string.IsNullOrWhiteSpace(firmwareRegex))
            try { rx = R(firmwareRegex!); } catch (ArgumentException) { rx = null; }
        return new SnmpVendorProfile
        {
            Key = key, Name = name, Vendor = vendor ?? "", Builtin = false, ObjectIdPrefixes = new[] { objectIdPrefix.Trim().TrimEnd('.') },
            DefaultType = string.IsNullOrWhiteSpace(deviceType) ? null : deviceType, ModelOid = NullIfEmpty(modelOid), SerialOid = NullIfEmpty(serialOid),
            FirmwareOid = NullIfEmpty(firmwareOid), FirmwareFromDescr = rx,
        };
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s!.Trim();

    /// <summary>A numeric OID (at least 5 arcs), e.g. 1.3.6.1.4.1.9 or 1.3.6.1.4.1.9.2.1.3.0.</summary>
    public static bool IsOid(string? s, int minArcs = 5)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var parts = s!.Trim().TrimStart('.').Split('.');
        if (parts.Length < minArcs || parts.Length > 64) return false;
        foreach (var p in parts)
            if (p.Length == 0 || p.Length > 10 || !p.All(char.IsDigit)) return false;
        return true;
    }
}
