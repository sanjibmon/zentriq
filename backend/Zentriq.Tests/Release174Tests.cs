using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Application.Licensing;
using Zentriq.Domain.Licensing;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Inventory;
using Zentriq.Worker.Agentless;

namespace Zentriq.Tests;

/// <summary>Build 174 (Phase 3): SNMP vendor profiles, VLAN membership, controller AP tables, evidence-backed topology.</summary>
public sealed class Release174Tests
{
    internal static Dictionary<string, string> Sys(string descr, string oid, string name) => new()
    {
        [SnmpMapper.SysDescr] = descr, [SnmpMapper.SysObjectId] = oid, [SnmpMapper.SysName] = name, [SnmpMapper.SysUpTime] = "8640000",
        [SnmpMapper.SysLocation] = "Kolkata DC, rack 4", [SnmpMapper.SysContact] = "noc@example.com",
    };

    internal static void Port(Dictionary<string, string> v, int i, string name, string mac, string oper = "1")
    {
        v[$"{SnmpMapper.IfDescr}.{i}"] = name; v[$"{NetworkSnmp.IfName}.{i}"] = name; v[$"{SnmpMapper.IfType}.{i}"] = "6";
        v[$"{SnmpMapper.IfOperStatus}.{i}"] = oper; v[$"{NetworkSnmp.IfAdminStatus}.{i}"] = "1"; v[$"{NetworkSnmp.IfHighSpeed}.{i}"] = "1000";
        v[$"{SnmpMapper.IfPhysAddress}.{i}"] = mac.Replace(":", ""); v[$"{NetworkSnmp.Dot1dBasePortIfIndex}.{i}"] = i.ToString();
    }

    [Fact]
    public void Fortinet_firewall_switch_and_access_point_are_told_apart_with_firmware_serial_and_ha()
    {
        var v = Sys("FortiGate-100F", "1.3.6.1.4.1.12356.101.1.1003", "FW-HQ");
        v["1.3.6.1.4.1.12356.101.4.1.1.0"] = "v7.2.5,build1517,230606 (GA.F)";
        v["1.3.6.1.4.1.12356.100.1.1.1.0"] = "FG100FTK20000001";
        v["1.3.6.1.4.1.12356.101.13.1.1.0"] = "3";
        v["1.3.6.1.4.1.12356.101.4.1.3.0"] = "12";
        v["1.3.6.1.4.1.12356.101.4.1.4.0"] = "41";
        var d = SnmpMapper.Map(v, "10.0.0.254", "1");
        Assert.Equal(("firewall", "Fortinet", "FortiGate-100F", "7.2.5 build 1517", "FG100FTK20000001"),
            (d.Device.Chassis, d.Device.Manufacturer, d.Device.Model, d.Os.Version, d.Device.SerialNumber));
        Assert.Equal("1.3.6.1.4.1.12356.101.1.1003", d.Device.SysObjectId);
        var n = d.NetworkDevice!;
        Assert.Equal(("fortinet", 12, 41), (n.VendorProfile, n.CpuPercent, n.MemoryPercent));
        Assert.Contains(n.Facts, f => f.Label == "HA mode" && f.Value == "Active-passive");

        var sw = SnmpMapper.Map(Sys("FortiSwitch-248E-FPOE v7.2.3,build0424", "1.3.6.1.4.1.12356.106.1.248", "FSW-1"), "10.0.0.20", "1");
        Assert.Equal(("switch", "FortiSwitch-248E-FPOE", "7.2.3"), (sw.Device.Chassis, sw.Device.Model, sw.Os.Version));
        var ap = SnmpMapper.Map(Sys("FortiAP-431F v7.2.2", "1.3.6.1.4.1.12356.120.10.431", "FAP-1"), "10.0.0.30", "1");
        Assert.Equal("access_point", ap.Device.Chassis);
    }

    [Fact]
    public void Palo_alto_juniper_cisco_and_hpe_aruba_models_and_firmware()
    {
        var pan = Sys("Palo Alto Networks PA-3200 series firewall", "1.3.6.1.4.1.25461.2.3.38", "PA-HQ");
        pan["1.3.6.1.4.1.25461.2.1.2.1.1.0"] = "10.2.4-h4";
        pan["1.3.6.1.4.1.25461.2.1.2.1.2.0"] = "2.0";
        pan["1.3.6.1.4.1.25461.2.1.2.1.3.0"] = "016201001234";
        pan["1.3.6.1.4.1.25461.2.1.2.2.1.0"] = "PA-3220";
        pan["1.3.6.1.4.1.25461.2.1.2.1.11.0"] = "active";
        pan["1.3.6.1.4.1.25461.2.1.2.3.3.0"] = "1523";
        var p = SnmpMapper.Map(pan, "10.0.0.253", "1");
        Assert.Equal(("firewall", "Palo Alto Networks", "PA-3220", "10.2.4-h4", "016201001234"), (p.Device.Chassis, p.Device.Manufacturer, p.Device.Model, p.Os.Version, p.Device.SerialNumber));
        Assert.Contains(p.NetworkDevice!.Facts, f => f.Label == "HA state" && f.Value == "active");
        Assert.Contains(p.NetworkDevice.Facts, f => f.Label == "Active sessions" && f.Value == "1,523");
        Assert.Contains(p.NetworkDevice.Facts, f => f.Label == "Hardware version" && f.Value == "2.0");

        var ex = Sys("Juniper Networks, Inc. ex2300-24p Ethernet Switch, kernel JUNOS 21.4R3-S4.9, Build date: 2023-05-12 01:23:45 UTC Copyright (c) 1996-2023 Juniper Networks, Inc.",
            "1.3.6.1.4.1.2636.1.1.1.2.132", "EX-1");
        ex["1.3.6.1.4.1.2636.3.1.2.0"] = "Juniper EX2300-24P Switch";
        ex["1.3.6.1.4.1.2636.3.1.3.0"] = "JW3619AF0123";
        var j = SnmpMapper.Map(ex, "10.0.1.2", "1");
        Assert.Equal(("switch", "Juniper EX2300-24P Switch", "21.4R3-S4.9", "JW3619AF0123"), (j.Device.Chassis, j.Device.Model, j.Os.Version, j.Device.SerialNumber));
        var srx = SnmpMapper.Map(Sys("Juniper Networks, Inc. srx345 internet router, kernel JUNOS 22.4R2.8", "1.3.6.1.4.1.2636.1.1.1.2.135", "SRX-1"), "10.0.1.1", "1");
        Assert.Equal(("firewall", "srx345", "22.4R2.8"), (srx.Device.Chassis, srx.Device.Model, srx.Os.Version));

        var cat = Sys("Cisco IOS Software [Cupertino], Catalyst L3 Switch Software (CAT9K_IOSXE), Version 17.9.4a, RELEASE SOFTWARE (fc5)", "1.3.6.1.4.1.9.1.2494", "C9300-1");
        cat[SnmpMapper.Dot1dBaseBridgeAddress] = "00AABB000001";
        Assert.Equal(("switch", "17.9.4a"), (SnmpMapper.Map(cat, "10.0.2.1", "1").Device.Chassis, SnmpMapper.Map(cat, "10.0.2.1", "1").Os.Version));
        var asa = SnmpMapper.Map(Sys("Cisco Adaptive Security Appliance Version 9.16(4)", "1.3.6.1.4.1.9.1.2313", "ASA-1"), "10.0.2.254", "1");
        Assert.Equal(("firewall", "9.16(4)"), (asa.Device.Chassis, asa.Os.Version));

        var hp = SnmpMapper.Map(Sys("HP J9775A 2530-48G Switch, revision YA.16.02.0012, ROM YA.15.20 (/ws/swbuildm/rel_yakima_qaoff/code/build/lakes)", "1.3.6.1.4.1.11.2.3.7.11.181", "HP-1"), "10.0.3.1", "1");
        Assert.Equal(("switch", "J9775A 2530-48G", "YA.16.02.0012"), (hp.Device.Chassis, hp.Device.Model, hp.Os.Version));
        var cx = SnmpMapper.Map(Sys("Aruba JL659A 6300M 48SR5 CL6 PoE 4SFP56 Swch FL.10.08.1021", "1.3.6.1.4.1.47196.4.1.1.1.200", "CX-1"), "10.0.3.2", "1");
        Assert.Equal(("switch", "JL659A 6300M 48SR5 CL6 PoE 4SFP56", "FL.10.08.1021"), (cx.Device.Chassis, cx.Device.Model, cx.Os.Version));
        var md = SnmpMapper.Map(Sys("ArubaOS (MODEL: Aruba7010), Version 8.10.0.5 (86412)", "1.3.6.1.4.1.14823.1.1.36", "MD-1"), "10.0.3.3", "1");
        Assert.Equal(("wireless_controller", "Aruba7010", "8.10.0.5"), (md.Device.Chassis, md.Device.Model, md.Os.Version));
    }

    [Fact]
    public void Mikrotik_ubiquiti_dell_and_other_vendors()
    {
        var mt = Sys("RouterOS RB4011iGS+", "1.3.6.1.4.1.14988.1", "MT-1");
        mt["1.3.6.1.4.1.14988.1.1.4.4.0"] = "7.12.1";
        mt["1.3.6.1.4.1.14988.1.1.7.3.0"] = "HD0123456789";
        mt["1.3.6.1.4.1.14988.1.1.7.4.0"] = "7.12.1";
        mt["1.3.6.1.4.1.14988.1.1.7.8.0"] = "RB4011iGS+5HacQ2HnD";
        var m = SnmpMapper.Map(mt, "10.0.4.1", "1");
        Assert.Equal(("router", "MikroTik", "RB4011iGS+5HacQ2HnD", "7.12.1", "HD0123456789"), (m.Device.Chassis, m.Device.Manufacturer, m.Device.Model, m.Os.Version, m.Device.SerialNumber));
        Assert.Contains(m.NetworkDevice!.Facts, f => f.Label == "RouterBOOT");
        Assert.Equal("switch", SnmpMapper.Map(Sys("RouterOS CRS326-24G-2S+", "1.3.6.1.4.1.14988.1", "CRS-1"), "10.0.4.2", "1").Device.Chassis);

        // UniFi access points answer as Net-SNMP on Linux: recognised by sysDescr (or the UniFi probe object), not taken for a Linux server.
        var u = Sys("Linux U6-Pro 4.4.153 #1 SMP PREEMPT Wed Nov 8 2023 aarch64", "1.3.6.1.4.1.8072.3.2.10", "AP-LOBBY");
        u["1.3.6.1.4.1.41112.1.6.3.3.0"] = "U6-Pro";
        u["1.3.6.1.4.1.41112.1.6.3.6.0"] = "6.5.62.14789";
        var uap = SnmpMapper.Map(u, "10.0.5.10", "1");
        Assert.Equal(("access_point", "network_device", "Ubiquiti", "U6-Pro", "6.5.62.14789"), (uap.Device.Chassis, uap.Device.Category, uap.Device.Manufacturer, uap.Device.Model, uap.Os.Version));
        var probe = Sys("Linux 4.4.153 #1 SMP aarch64", "1.3.6.1.4.1.8072.3.2.10", "AP-2");
        probe["1.3.6.1.4.1.41112.1.6.3.3.0"] = "UAP-AC-Pro";
        Assert.Equal(("access_point", "UAP-AC-Pro"), (SnmpMapper.Map(probe, "10.0.5.11", "1").Device.Chassis, SnmpMapper.Map(probe, "10.0.5.11", "1").Device.Model));
        var es = SnmpMapper.Map(Sys("EdgeSwitch 24-Port Lite, 1.9.3.5175931, Linux 3.6.5-f4a26ed5, 1.0.0.4857129", "1.3.6.1.4.1.4413", "ES-1"), "10.0.5.2", "1");
        Assert.Equal(("switch", "EdgeSwitch 24-Port Lite", "1.9.3.5175931"), (es.Device.Chassis, es.Device.Model, es.Os.Version));
        var er = SnmpMapper.Map(Sys("EdgeOS v2.0.9-hotfix.6.5574651.230118.0855", "1.3.6.1.4.1.41112.1.5", "ER-1"), "10.0.5.1", "1");
        Assert.Equal("router", er.Device.Chassis);
        Assert.StartsWith("2.0.9-hotfix.6", er.Os.Version);

        var os10 = SnmpMapper.Map(Sys("Dell EMC Networking OS10 Enterprise.\r\nCopyright (c) 1999-2021 by Dell Inc. All Rights Reserved.\r\nSystem Description: S5248F-ON\r\nOS Version: 10.5.2.3\r\nBuild Version: 10.5.2.3.220",
            "1.3.6.1.4.1.674.11000.5000.100.2.1.7", "DELL-LEAF-1"), "10.0.6.1", "1");
        Assert.Equal(("switch", "S5248F-ON", "10.5.2.3"), (os10.Device.Chassis, os10.Device.Model, os10.Os.Version));
        var n3 = SnmpMapper.Map(Sys("Dell EMC Networking N3248TE-ON, 6.7.1.4, Linux 4.14.174", "1.3.6.1.4.1.674.10895.3089", "DELL-N3"), "10.0.6.2", "1");
        Assert.Equal(("switch", "N3248TE-ON", "6.7.1.4"), (n3.Device.Chassis, n3.Device.Model, n3.Os.Version));

        var f5 = Sys("Linux f5-bigip 3.10.0-862.14.4.el7.ve.x86_64", "1.3.6.1.4.1.3375.2.1.3.4.43", "LB-1");
        f5["1.3.6.1.4.1.3375.2.1.4.2.0"] = "16.1.3";
        f5["1.3.6.1.4.1.3375.2.1.3.5.2.0"] = "BIG-IP i5800";
        var lb = SnmpMapper.Map(f5, "10.0.7.1", "1");
        Assert.Equal(("load_balancer", "network_device", "BIG-IP i5800", "16.1.3"), (lb.Device.Chassis, lb.Device.Category, lb.Device.Model, lb.Os.Version));

        var vpn = Sys("Pulse Connect Secure,PSA-5000,9.1R18", "1.3.6.1.4.1.12532.254.1.1", "VPN-1");
        vpn["1.3.6.1.4.1.12532.6.0"] = "9.1R18";
        vpn["1.3.6.1.4.1.12532.2.0"] = "214";
        var g = SnmpMapper.Map(vpn, "10.0.7.2", "1");
        Assert.Equal(("vpn_gateway", "network_device", "9.1R18"), (g.Device.Chassis, g.Device.Category, g.Os.Version));
        Assert.Contains(g.NetworkDevice!.Facts, f => f.Label == "Signed-in users" && f.Value == "214");

        var na = Sys("NetApp Release 9.12.1P2: Tue Feb 28 2023", "1.3.6.1.4.1.789.2.5", "NETAPP-1");
        na["1.3.6.1.4.1.789.1.1.5.0"] = "AFF-A250";
        na["1.3.6.1.4.1.789.1.1.2.0"] = "NetApp Release 9.12.1P2";
        var san = SnmpMapper.Map(na, "10.0.8.1", "1");
        Assert.Equal(("san", "server", "AFF-A250"), (san.Device.Chassis, san.Device.Category, san.Device.Model));
        var syn = Sys("Linux DiskStation 4.4.302+ #69057 SMP x86_64", "1.3.6.1.4.1.8072.3.2.10", "NAS-1");
        syn["1.3.6.1.4.1.6574.1.5.1.0"] = "DS920+";
        syn["1.3.6.1.4.1.6574.1.5.2.0"] = "2080PDN123456";
        syn["1.3.6.1.4.1.6574.1.5.3.0"] = "DSM 7.2.1-69057";
        var nas = SnmpMapper.Map(syn, "10.0.8.2", "1");
        Assert.Equal(("storage", "Synology", "DS920+", "DSM 7.2.1-69057", "2080PDN123456"), (nas.Device.Chassis, nas.Device.Manufacturer, nas.Device.Model, nas.Os.Version, nas.Device.SerialNumber));

        // No profile: standard MIBs, firmware from a generic "version" in sysDescr.
        var other = SnmpMapper.Map(Sys("Acme Switch OS version 3.2.1 (build 77)", "1.3.6.1.4.1.99999.1", "ACME-1"), "10.0.9.1", "1");
        Assert.Equal("3.2.1", other.Os.Version);
        Assert.Null(other.NetworkDevice!.VendorProfile);
    }

    [Fact]
    public void Custom_profiles_win_over_built_in_ones_of_the_same_length_and_read_their_objects()
    {
        var custom = SnmpVendorProfiles.FromCustom("custom:1", "Acme VPN", "Acme", "1.3.6.1.4.1.99999", "vpn_gateway", "1.3.6.1.4.1.99999.1.1.0", null, null, @"AcmeOS ([0-9.]+)");
        var v = Sys("AcmeOS 4.2.1 secure gateway", "1.3.6.1.4.1.99999.5.1", "ACME-VPN");
        v["1.3.6.1.4.1.99999.1.1.0"] = "AG-500";
        var p = SnmpVendorProfiles.Match("1.3.6.1.4.1.99999.5.1", v[SnmpMapper.SysDescr], v, [custom]);
        Assert.Same(custom, p);
        var d = SnmpVendorProfiles.Apply(p, v, "1.3.6.1.4.1.99999.5.1", v[SnmpMapper.SysDescr]);
        Assert.Equal(("vpn_gateway", "AG-500", "4.2.1"), (d.DeviceType, d.Model, d.Firmware));
        // A product line under a vendor (longer prefix) wins over the vendor's whole subtree.
        var line = SnmpVendorProfiles.FromCustom("custom:2", "Fortinet FortiADC", "Fortinet", "1.3.6.1.4.1.12356.112", "load_balancer", null, null, null, null);
        Assert.Same(line, SnmpVendorProfiles.Match("1.3.6.1.4.1.12356.112.1.1", "FortiADC-200F", null, [line]));
        Assert.Equal("fortinet", SnmpVendorProfiles.Match("1.3.6.1.4.1.12356.101.1.1", "FortiGate-60F", null, [line])!.Key);
        Assert.True(SnmpVendorProfiles.IsOid("1.3.6.1.4.1.9.2.1.3.0", 7));
        Assert.False(SnmpVendorProfiles.IsOid("1.3.6.x", 3));
        // Every built-in vendor of the brief has a profile.
        foreach (var key in new[] { "cisco", "hpe-aruba", "juniper", "fortinet", "paloalto", "mikrotik", "ubiquiti", "dell" })
            Assert.Contains(SnmpVendorProfiles.Builtin, b => b.Key == key);
    }

    [Fact]
    public void Vlan_membership_from_qbridge_egress_maps_and_cisco_trunk_bitmaps()
    {
        Assert.Equal(new[] { 1, 16 }, NetworkSnmp.Bits("80 01").ToArray());
        var v = Sys("Generic L2 switch", "1.3.6.1.4.1.99999.9", "SW-V");
        for (var i = 1; i <= 5; i++) Port(v, i, $"p{i}", $"00:00:00:00:09:0{i}");
        v[SnmpMapper.Dot1dBaseBridgeAddress] = "000000000900";
        v[$"{NetworkSnmp.Dot1qVlanStaticName}.10"] = "USERS"; v[$"{NetworkSnmp.Dot1qVlanStaticName}.20"] = "VOICE"; v[$"{NetworkSnmp.Dot1qVlanStaticName}.99"] = "MGMT";
        v[$"{NetworkSnmp.Dot1qVlanStaticEgressPorts}.10"] = "F0";       // ports 1-4
        v[$"{NetworkSnmp.Dot1qVlanStaticEgressPorts}.20"] = "30";       // ports 3, 4
        v[$"{NetworkSnmp.Dot1qVlanStaticEgressPorts}.99"] = "10";       // port 4
        v[$"{NetworkSnmp.Dot1qPvid}.1"] = "10"; v[$"{NetworkSnmp.Dot1qPvid}.4"] = "99";
        // Port 5: a Cisco trunk allowing VLANs 1, 10 and 20 (VLAN n = bit n of the bitmap).
        v[$"{NetworkSnmp.VlanTrunkPortDynamicStatus}.5"] = "1";
        v[$"{NetworkSnmp.CiscoTrunkVlans1k}.5"] = "402008";
        var n = SnmpMapper.Map(v, "10.0.0.9", "1").NetworkDevice!;
        int[] Vl(int i) => n.Interfaces.Single(x => x.Index == i).Vlans.ToArray();
        Assert.Equal(new[] { 10 }, Vl(1));
        Assert.Equal(new[] { 10, 20 }, Vl(3));
        Assert.Equal(new[] { 10, 20, 99 }, Vl(4));
        Assert.True(n.Interfaces.Single(x => x.Index == 4).Trunk);
        Assert.NotEqual(true, n.Interfaces.Single(x => x.Index == 1).Trunk);
        Assert.Equal(new[] { 10, 20 }, Vl(5));                               // VLAN 1 is not defined on the switch
    }

    [Fact]
    public void Wireless_controller_access_point_table_becomes_neighbours_and_the_controller_type()
    {
        var v = Sys("Cisco Controller", "1.3.6.1.4.1.9.1.2170", "WLC-1");
        Port(v, 1, "Port 1", "00:aa:00:00:00:01");
        v[$"{SnmpVendorProfiles.CiscoApName}.0.17.34.51.68.85"] = "AP-FLOOR1";
        v[$"{SnmpVendorProfiles.CiscoApModel}.0.17.34.51.68.85"] = "C9120AXI-E";
        v[$"{SnmpVendorProfiles.CiscoApIp}.0.17.34.51.68.85"] = "10.0.20.11";
        v[$"{SnmpVendorProfiles.CiscoApName}.0.17.34.51.68.86"] = "AP-FLOOR2";
        var d = SnmpMapper.Map(v, "10.0.20.2", "1");
        Assert.Equal("wireless_controller", d.Device.Chassis);
        var aps = d.NetworkDevice!.Neighbors.Where(x => x.Protocol == "wlc").ToList();
        Assert.Equal(2, aps.Count);
        var a1 = aps.Single(x => x.RemoteName == "AP-FLOOR1");
        Assert.Equal(("00:11:22:33:44:55", "10.0.20.11", "C9120AXI-E"), (a1.RemoteChassisId!, a1.RemoteAddress!, a1.RemotePlatform!));
        Assert.Equal(new[] { "wlan-ap" }, a1.Capabilities);
    }

    // ---- topology from evidence ----------------------------------------------------------------------------------

    private static readonly Guid S1 = Guid.Parse("10000000-0000-0000-0000-000000000001"), S2 = Guid.Parse("20000000-0000-0000-0000-000000000002"),
        R1 = Guid.Parse("30000000-0000-0000-0000-000000000003"), W1 = Guid.Parse("40000000-0000-0000-0000-000000000004"),
        A1 = Guid.Parse("50000000-0000-0000-0000-000000000005"), PC = Guid.Parse("60000000-0000-0000-0000-000000000006"),
        PH = Guid.Parse("70000000-0000-0000-0000-000000000007");

    [Fact]
    public void Links_are_created_only_from_evidence_and_both_sides_confirm_them()
    {
        var devices = new List<TopoDevice>
        {
            new(S1, "switch", true), new(S2, "switch", true), new(R1, "router", true), new(W1, "wireless_controller", true),
            new(A1, "access_point", false), new(PC, "desktop", false), new(PH, "ip_phone", false),
        };
        var ports = new List<TopoPort>
        {
            new(S1, 1, "Gi1/0/1", null, null, 1, [1, 10, 20]), new(S1, 4, "Gi1/0/4", null, null, 1, [1, 10]), new(S1, 2, "Gi1/0/2", null, null, null, []),
            new(S2, 48, "Gi1/0/48", null, null, 1, [1, 10, 20, 30]), new(S2, 47, "Gi1/0/47", null, null, 1, [1, 10]),
            new(S2, 7, "Gi1/0/7", null, null, 30, [30]), new(S2, 9, "Gi1/0/9", null, null, 20, [20]), new(S2, 5, "Gi1/0/5", null, null, null, []),
            new(R1, 3, "ge-0/0/3", null, null, null, []),
        };
        var neighbors = new List<TopoNeighbor>
        {
            // Two parallel links between S1 and S2, each reported from both sides: paired by their ports, not crossed.
            new(S1, "lldp", 1, "Gi1/0/1", S2, "SW-2", null, null, "Gi1/0/48", ["bridge"]),
            new(S1, "cdp", 1, "Gi1/0/1", S2, "SW-2", null, null, "GigabitEthernet1/0/48", ["bridge"]),
            new(S2, "lldp", 48, "Gi1/0/48", S1, "SW-1", null, null, "Gi1/0/1", ["bridge"]),
            new(S1, "lldp", 4, "Gi1/0/4", S2, "SW-2", null, null, "Gi1/0/47", ["bridge"]),
            new(S2, "lldp", 47, "Gi1/0/47", S1, "SW-1", null, null, "Gi1/0/4", ["bridge"]),
            // The router is not managed over LLDP: only the switch reports it.
            new(S1, "cdp", 2, "Gi1/0/2", R1, "rtr-1", null, "10.0.0.1", "ge-0/0/3", ["router"]),
            // A neighbour that is not in the inventory.
            new(S2, "lldp", 5, "Gi1/0/5", null, "core-9.corp", "aa:bb:cc:00:00:09", null, "Te1/1/1", ["bridge", "router"]),
            // The controller's AP table.
            new(W1, "wlc", null, null, A1, "AP-1", "00:11:22:33:44:55", "10.0.20.11", null, ["wlan-ap"]),
            // An IP phone reported over LLDP and learned on the same port.
            new(S2, "lldp", 9, "Gi1/0/9", PH, "SEP0011", null, null, "Port 1", ["phone"]),
        };
        var endpoints = new List<TopoEndpoint> { new(S2, 7, "Gi1/0/7", PC, 30, false), new(S2, 9, "Gi1/0/9", PH, 20, false) };

        var links = TopologyStore.Build(devices, neighbors, ports, endpoints);
        Assert.Equal(7, links.Count);
        var s12 = links.Where(l => l.Kind == "switch-switch").OrderBy(l => l.IfIndex).ToList();
        Assert.Equal(2, s12.Count);
        Assert.All(s12, l => Assert.Equal("confirmed", l.Confidence));
        Assert.Equal((1, 48), (s12[0].AssetId == S1 ? s12[0].IfIndex : s12[0].PeerIfIndex!.Value, s12[0].AssetId == S1 ? s12[0].PeerIfIndex!.Value : s12[0].IfIndex));
        Assert.Equal(new[] { 1, 10, 20 }, s12.Single(l => l.Vlans.Contains(20)).Vlans);
        Assert.Contains("lldp:a", s12[0].Evidence); Assert.Contains("lldp:b", s12[0].Evidence);
        Assert.Contains(links, l => l.Kind == "switch-switch" && l.Evidence.Contains("cdp:a") || l.Evidence.Contains("cdp:b"));
        Assert.Equal(1, s12.Single(l => l.Vlans.Contains(20)).NativeVlan);

        var rt = links.Single(l => l.PeerAssetId == R1);
        Assert.Equal(("reported", "router-switch", S1, 3), (rt.Confidence, rt.Kind, rt.AssetId, rt.PeerIfIndex!.Value));
        var ext = links.Single(l => l.PeerAssetId is null);
        Assert.Equal(("reported", "n:aa:bb:cc:00:00:09", "core-9.corp", "router-switch"), (ext.Confidence, ext.PeerKey, ext.PeerName!, ext.Kind));
        var ap = links.Single(l => l.Kind == "wireless_controller-access_point");
        Assert.Equal(("reported", 0), (ap.Confidence, ap.IfIndex));
        Assert.Equal(new[] { "wlc:a" }, ap.Evidence);
        var pc = links.Single(l => l.PeerAssetId == PC);
        Assert.Equal(("learned", "switch-endpoint", "Gi1/0/7"), (pc.Confidence, pc.Kind, pc.Port!));
        Assert.Equal(new[] { 30 }, pc.Vlans);
        var phone = links.Single(l => l.PeerAssetId == PH);
        Assert.Equal(new[] { "lldp:a", "mac:a" }, phone.Evidence.ToArray());   // one link: LLDP and the MAC address table agree
        Assert.Equal("reported", phone.Confidence);
    }

    [Fact]
    public void Ports_that_contradict_each_other_are_two_one_sided_links_and_vlans_that_differ_are_flagged()
    {
        var devices = new List<TopoDevice> { new(S1, "switch", true), new(S2, "switch", true) };
        var ports = new List<TopoPort> { new(S1, 1, "p1", null, null, 10, [10]), new(S2, 2, "p2", null, null, 20, [20]), new(S2, 3, "p3", null, null, 10, [10]) };
        var neighbors = new List<TopoNeighbor>
        {
            new(S1, "lldp", 1, "p1", S2, "SW-2", null, null, "p2", ["bridge"]),
            new(S2, "lldp", 3, "p3", S1, "SW-1", null, null, "p9", ["bridge"]),   // S2 says another port of S1: not the same link
        };
        var links = TopologyStore.Build(devices, neighbors, ports, []);
        Assert.Equal(2, links.Count);
        Assert.All(links, l => Assert.Equal("reported", l.Confidence));
        var a = links.Single(l => l.AssetId == S1);
        Assert.Empty(a.Vlans);
        Assert.Contains("vlan_mismatch", a.Evidence);
        Assert.Null(a.NativeVlan);
    }
}

/// <summary>Topology stored from collected devices: links, evidence and VLANs in network_links.</summary>
public sealed class Release174DatabaseTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    internal static InventoryStore Store() => new(new LicensingService(null!, null!, null!, null!, null!));
    internal static LicenseStatus Trial() => new(LicenseMode.Trial, "trial", null, 14, ["*"], new Dictionary<string, int> { ["devices"] = 100 }, null, null);

    /// <summary>Two access switches linked on Gi1/0/48 ↔ Gi1/0/1 (LLDP both ways, VLANs 10 and 20 tagged), a router SW-1 reports over CDP, a PC learned on SW-2.</summary>
    internal static (Dictionary<string, string> Sw1, Dictionary<string, string> Sw2, Dictionary<string, string> Rtr) Network()
    {
        Dictionary<string, string> Switch(string name, string prefix, int uplink, string peer, int peerPort)
        {
            var v = Release174Tests.Sys("Cisco IOS Software, C9200L Software, Version 17.9.4", "1.3.6.1.4.1.9.1.2685", name);
            v[SnmpMapper.Dot1dBaseBridgeAddress] = prefix + "FF";
            v[SnmpMapper.SysServices] = "2";
            foreach (var i in new[] { 1, 3, 48 }) Release174Tests.Port(v, i, $"Gi1/0/{i}", $"{prefix}{i:X2}");
            v[$"{NetworkSnmp.Dot1qVlanStaticName}.10"] = "USERS"; v[$"{NetworkSnmp.Dot1qVlanStaticName}.20"] = "VOICE";
            // Egress bitmaps over 48 ports (6 octets): VLAN 10 on 1, 3, 48; VLAN 20 on the uplink only.
            string Map(params int[] ports) { var b = new byte[6]; foreach (var p in ports) b[(p - 1) / 8] |= (byte)(0x80 >> ((p - 1) % 8)); return Convert.ToHexString(b); }
            v[$"{NetworkSnmp.Dot1qVlanStaticEgressPorts}.10"] = Map(1, 3, 48);
            v[$"{NetworkSnmp.Dot1qVlanStaticEgressPorts}.20"] = Map(uplink);
            v[$"{NetworkSnmp.Dot1qPvid}.3"] = "10";
            v[$"{NetworkSnmp.LldpLocPortId}.{uplink}"] = $"Gi1/0/{uplink}";
            v[$"{NetworkSnmp.LldpRemSysName}.0.{uplink}.1"] = peer;
            v[$"{NetworkSnmp.LldpRemPortId}.0.{uplink}.1"] = $"Gi1/0/{peerPort}";
            v[$"{NetworkSnmp.LldpRemSysCapEnabled}.0.{uplink}.1"] = "20";   // bridge
            return v;
        }
        var sw1 = Switch("SW-1", "00AA000100", 48, "SW-2", 1);
        var sw2 = Switch("SW-2", "00AA000200", 1, "SW-1", 48);
        // SW-1 port 3: CDP neighbour RTR-1 (a router that runs no LLDP); SW-2 port 3: the PC.
        sw1[$"{NetworkSnmp.CdpCacheDeviceId}.3.1"] = "RTR-1";
        sw1[$"{NetworkSnmp.CdpCacheDevicePort}.3.1"] = "GigabitEthernet0/0/1";
        sw1[$"{NetworkSnmp.CdpCacheCapabilities}.3.1"] = "00000001";
        sw2[$"{NetworkSnmp.Dot1qTpFdbPort}.10.16.0.0.0.0.119"] = "3";        // 10:00:00:00:00:77
        sw2[$"{NetworkSnmp.Dot1qTpFdbPort}.10.0.170.0.1.0.48"] = "1";       // SW-1's port MAC on the uplink
        var rtr = Release174Tests.Sys("Cisco IOS XE Software, ISR4331, Version 17.6.5", "1.3.6.1.4.1.9.1.1861", "RTR-1");
        rtr[SnmpMapper.IpForwarding] = "1"; rtr[SnmpMapper.SysServices] = "78";
        Release174Tests.Port(rtr, 1, "GigabitEthernet0/0/1", "00:aa:00:03:00:01");
        return (sw1, sw2, rtr);
    }

    internal static async Task<(Guid Sw1, Guid Sw2, Guid Rtr, Guid Pc)> StoreAsync(NpgsqlConnection c, InventoryDocument sw1, InventoryDocument sw2, InventoryDocument rtr)
    {
        var pc = Guid.NewGuid();
        await using (var ins = new NpgsqlCommand("INSERT INTO zentriq.assets (id, hostname, primary_ip, mac_address, category, device_type, source) VALUES (@pc, 'PC-77', '10.0.10.77', '10:00:00:00:00:77', 'endpoint', 'desktop', 'agent')", c))
        {
            ins.Parameters.AddWithValue("pc", pc);
            await ins.ExecuteNonQueryAsync();
        }
        var r1 = await Store().ApplyAsync(c, sw1, new MatchHints(Ip: System.Net.IPAddress.Parse("10.0.0.11")), Trial(), default);
        var r2 = await Store().ApplyAsync(c, sw2, new MatchHints(Ip: System.Net.IPAddress.Parse("10.0.0.12")), Trial(), default);
        var r3 = await Store().ApplyAsync(c, rtr, new MatchHints(Ip: System.Net.IPAddress.Parse("10.0.0.1")), Trial(), default);
        await NetworkStore.RefreshAsync(c, null, default);
        return (r1.AssetId!.Value, r2.AssetId!.Value, r3.AssetId!.Value, pc);
    }

    internal static async Task AssertLinksAsync(NpgsqlConnection c, Guid sw1, Guid sw2, Guid rtr, Guid pc)
    {
        var rows = new List<(Guid A, int If, string? Port, Guid? Peer, string? PeerPort, string Kind, string[] Ev, string Conf, int[] Vlans)>();
        await using (var cmd = new NpgsqlCommand("SELECT asset_id, if_index, port, peer_asset_id, peer_port, kind, evidence, confidence, vlans FROM zentriq.network_links", c))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
                rows.Add((r.GetGuid(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetString(5), r.GetFieldValue<string[]>(6), r.GetString(7), r.GetFieldValue<int[]>(8)));
        var detail = string.Join(" | ", rows.Select(x => $"{x.A}:{x.If} {x.Port} -> {x.Peer} {x.PeerPort} {x.Kind} {x.Conf} [{string.Join(",", x.Ev)}] vlans {string.Join(",", x.Vlans)}"));
        Assert.True(rows.Count == 3, detail);
        var core = rows.Single(x => x.Kind == "switch-switch");
        Assert.True(core.Conf == "confirmed", detail);
        Assert.Equal(new[] { sw1, sw2 }.OrderBy(x => x), new[] { core.A, core.Peer!.Value }.OrderBy(x => x));
        Assert.Equal(new[] { 10, 20 }, core.Vlans);
        Assert.Equal(core.A == sw1 ? ("Gi1/0/48", "Gi1/0/1") : ("Gi1/0/1", "Gi1/0/48"), (core.Port, core.PeerPort));
        var router = rows.Single(x => x.Kind == "router-switch");
        Assert.Equal(("reported", sw1, rtr), (router.Conf, router.A, router.Peer!.Value));
        Assert.Equal(new[] { "cdp:a" }, router.Ev);
        var desk = rows.Single(x => x.Peer == pc);
        Assert.Equal(("learned", "switch-endpoint", sw2, "Gi1/0/3"), (desk.Conf, desk.Kind, desk.A, desk.Port));
        Assert.Equal(new[] { 10 }, desk.Vlans);
    }

    [DbFact]
    public async Task Topology_from_stored_switches_router_and_a_pc_with_evidence_and_vlans()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var (v1, v2, v3) = Network();
        var ids = await StoreAsync(c, SnmpMapper.Map(v1, "10.0.0.11", "1"), SnmpMapper.Map(v2, "10.0.0.12", "1"), SnmpMapper.Map(v3, "10.0.0.1", "1"));
        await AssertLinksAsync(c, ids.Sw1, ids.Sw2, ids.Rtr, ids.Pc);
        // Ports keep their VLAN membership; the first-seen time of a link survives a rebuild.
        await using (var cmd = new NpgsqlCommand("SELECT vlans FROM zentriq.network_interfaces WHERE asset_id = @a AND if_index = 48", c))
        {
            cmd.Parameters.AddWithValue("a", ids.Sw1);
            Assert.Equal(new[] { 10, 20 }, (int[])(await cmd.ExecuteScalarAsync())!);
        }
        DateTime First() { using var cmd = new NpgsqlCommand("SELECT min(first_seen) FROM zentriq.network_links WHERE kind = 'switch-switch'", c); return (DateTime)cmd.ExecuteScalar()!; }
        var first = First();
        await Task.Delay(50);
        await NetworkStore.RefreshAsync(c, null, default);
        Assert.Equal(first, First());
        // SNMP v1 credentials are accepted by the schema; custom vendor profiles validate their prefix.
        await using (var cmd = new NpgsqlCommand("INSERT INTO zentriq.credentials (name, kind, secret_protected) VALUES ('v1', 'snmp_v1', 'x')", c))
            await cmd.ExecuteNonQueryAsync();
        await using (var bad = new NpgsqlCommand("INSERT INTO zentriq.snmp_vendor_profiles (name, sys_object_prefix) VALUES ('bad', '1.2.3')", c))
            await Assert.ThrowsAsync<PostgresException>(() => bad.ExecuteNonQueryAsync());
    }
}

public sealed class SnmpdFactAttribute : FactAttribute
{
    public SnmpdFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SNMPD")))
            Skip = "ZENTRIQ_TEST_SNMPD not set (SNMPv3 privacy against Net-SNMP's snmpd).";
    }
}

public sealed class SnmpSimDbFactAttribute : FactAttribute
{
    public SnmpSimDbFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SNMPSIM")) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG")))
            Skip = "ZENTRIQ_TEST_SNMPSIM and ZENTRIQ_TEST_PG are needed (live SNMP topology against snmpsim).";
    }
}

/// <summary>
/// The collector against snmpsim (an SNMP agent simulator): vendor devices over SNMP v1, v2c and v3 (SHA-256 and SHA-512
/// authNoPriv), a small network whose topology is built from what was read; and SNMPv3 authPriv (SHA-1 / SHA-256 / SHA-512
/// with AES-128) against Net-SNMP's agent, including the errors for a wrong key or user.
/// </summary>
public sealed class Release174SnmpLiveTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "zq-snmpsim174-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<System.Diagnostics.Process> _sims = [];
    private readonly StringBuilder _log = new();
    private readonly TestDatabase _db = new();

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 } && Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SNMPSIM") is { Length: > 0 })
        {
            await _db.InitializeAsync();
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        }
    }

    public async Task DisposeAsync()
    {
        foreach (var p in _sims)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            p.Dispose();
        }
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 } && Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SNMPSIM") is { Length: > 0 })
            await _db.DisposeAsync();
    }

    /// <summary>snmprec lines (OID|type|value, in OID order); hex columns as 4x, IP addresses as 64, sysObjectID as 6.</summary>
    private static string Rec(Dictionary<string, string> v)
    {
        static int[] Parts(string oid) => oid.Split('.').Select(int.Parse).ToArray();
        var ipCols = SnmpVendorProfiles.IpColumns;
        var lines = new List<(int[] Key, string Line)>();
        foreach (var (oid, value) in v)
        {
            string type, val = value;
            if (NetworkSnmp.HexColumns.Any(h => oid == h || oid.StartsWith(h + ".", StringComparison.Ordinal))) { type = "4x"; val = value.Replace(" ", "").Replace(":", "").ToLowerInvariant(); }
            else if (ipCols.Any(h => oid.StartsWith(h + ".", StringComparison.Ordinal))) type = "64";
            else if (oid == SnmpMapper.SysObjectId) type = "6";
            else if (oid == SnmpMapper.SysUpTime) type = "67";
            else if (oid.StartsWith(NetworkSnmp.IfHighSpeed + ".", StringComparison.Ordinal)) type = "66";
            else if (long.TryParse(value, out var n) && n is >= int.MinValue and <= int.MaxValue && !value.StartsWith('0') || value == "0") type = "2";
            else type = "4";
            lines.Add((Parts(oid), $"{oid}|{type}|{val}"));
        }
        lines.Sort((a, b) =>
        {
            for (var i = 0; i < Math.Min(a.Key.Length, b.Key.Length); i++) if (a.Key[i] != b.Key[i]) return a.Key[i].CompareTo(b.Key[i]);
            return a.Key.Length.CompareTo(b.Key.Length);
        });
        return string.Join("\n", lines.Select(l => l.Line)) + "\n";
    }

    private void Start(int port, Dictionary<string, Dictionary<string, string>> files, params string[] v3)
    {
        var data = Path.Combine(_dir, port.ToString(), "data");
        Directory.CreateDirectory(data);
        foreach (var (name, values) in files) File.WriteAllText(Path.Combine(data, name + ".snmprec"), Rec(values));
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SNMPSIM")!)
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("--data-dir=" + data);
        psi.ArgumentList.Add("--cache-dir=" + Path.Combine(_dir, port.ToString(), "cache"));
        psi.ArgumentList.Add($"--agent-udpv4-endpoint=127.0.0.1:{port}");
        foreach (var a in v3) psi.ArgumentList.Add(a);
        var p = System.Diagnostics.Process.Start(psi)!;
        p.OutputDataReceived += (_, e) => { lock (_log) _log.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { lock (_log) _log.AppendLine(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        _sims.Add(p);
    }

    private static ScanCredential Cred(string kind, int port, string? community = null, string? user = null, string? auth = null, string? priv = null, string options = "")
        => new(Guid.NewGuid(), "sim", kind, user, new Zentriq.Infrastructure.Secrets.CredentialSecret { Community = community, AuthPassword = auth, PrivPassword = priv },
            System.Text.Json.JsonDocument.Parse($$"""{"port":{{port}}{{options}}}""").RootElement, []);

    private async Task<InventoryDocument> CollectAsync(ScanCredential cred)
    {
        InventoryDocument? doc = null;
        for (var i = 0; i < 30 && doc is null; i++)
        {
            foreach (var p in _sims) if (p.HasExited) Assert.Fail("snmpsim exited: " + Log());
            try { doc = await Task.Run(() => SnmpCollector.Collect(System.Net.IPAddress.Loopback, cred, TimeSpan.FromSeconds(2), "1")); }
            catch (Exception ex) when (i < 29) { lock (_log) _log.AppendLine("collector: " + ex.Message); }
            if (doc is null) await Task.Delay(1000);
        }
        if (doc is null) Assert.Fail($"No SNMP answer ({cred.Kind}): {Log()}");
        return doc!;
    }

    // The simulator writes to the log from its output threads: read it under the same lock.
    private string Log() { lock (_log) return _log.ToString(); }

    /// <summary>snmpsim addresses a data file by its path as the v1/v2c community and by the path's MD5 as the SNMPv3 context name.</summary>
    private static string Context(string file) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(file))).ToLowerInvariant();

    private static Dictionary<string, string> Mikrotik()
    {
        var v = Release174Tests.Sys("RouterOS RB4011iGS+", "1.3.6.1.4.1.14988.1", "MT-1");
        v["1.3.6.1.4.1.14988.1.1.4.4.0"] = "7.12.1";
        v["1.3.6.1.4.1.14988.1.1.7.3.0"] = "HD0123456789";
        v["1.3.6.1.4.1.14988.1.1.7.8.0"] = "RB4011iGS+5HacQ2HnD";
        Release174Tests.Port(v, 1, "ether1", "48:8f:5a:00:00:01");
        Release174Tests.Port(v, 2, "ether2", "48:8f:5a:00:00:02", oper: "2");
        v[SnmpMapper.IpForwarding] = "1";
        return v;
    }

    private static Dictionary<string, string> Fortigate()
    {
        var v = Release174Tests.Sys("FortiGate-100F", "1.3.6.1.4.1.12356.101.1.1003", "FW-HQ");
        v["1.3.6.1.4.1.12356.101.4.1.1.0"] = "v7.2.5,build1517,230606 (GA.F)";
        v["1.3.6.1.4.1.12356.100.1.1.1.0"] = "FG100FTK20000001";
        v["1.3.6.1.4.1.12356.101.13.1.1.0"] = "3";
        Release174Tests.Port(v, 1, "wan1", "00:09:0f:00:00:01");
        return v;
    }

    private static Dictionary<string, string> PaloAlto()
    {
        var v = Release174Tests.Sys("Palo Alto Networks PA-3200 series firewall", "1.3.6.1.4.1.25461.2.3.38", "PA-HQ");
        v["1.3.6.1.4.1.25461.2.1.2.1.1.0"] = "10.2.4-h4";
        v["1.3.6.1.4.1.25461.2.1.2.1.3.0"] = "016201001234";
        v["1.3.6.1.4.1.25461.2.1.2.2.1.0"] = "PA-3220";
        return v;
    }

    private static Dictionary<string, string> CiscoWlc()
    {
        var v = Release174Tests.Sys("Cisco Controller", "1.3.6.1.4.1.9.1.2170", "WLC-1");
        Release174Tests.Port(v, 1, "Port 1", "00:aa:00:00:00:01");
        v[$"{SnmpVendorProfiles.CiscoApName}.0.17.34.51.68.85"] = "AP-FLOOR1";
        v[$"{SnmpVendorProfiles.CiscoApModel}.0.17.34.51.68.85"] = "C9120AXI-E";
        v[$"{SnmpVendorProfiles.CiscoApIp}.0.17.34.51.68.85"] = "10.0.20.11";
        v[$"{SnmpMapper.EntPhysicalClass}.1"] = "3";
        v[$"{SnmpMapper.EntPhysicalModelName}.1"] = "C9800-40-K9";
        v[$"{SnmpMapper.EntPhysicalSerialNum}.1"] = "TTM2233X0AB";
        v[$"{SnmpMapper.EntPhysicalSoftwareRev}.1"] = "17.9.4a";
        return v;
    }

    [SnmpSimFact]
    public async Task Vendor_devices_over_snmp_v1_v2c_and_v3()
    {
        const int port = 11171;
        Start(port, new() { ["mikrotik"] = Mikrotik(), ["fortigate"] = Fortigate(), ["paloalto"] = PaloAlto(), ["cisco"] = CiscoWlc() },
            // snmpsim's SNMPv3 privacy (pysnmp 7.1) answers every encrypted request with a decryption error, also to Net-SNMP's
            // snmpget: encryption is tested against Net-SNMP's agent (Snmpv3_privacy_against_the_net_snmp_agent).
            "--v3-user=zq-v3", "--v3-auth-key=zq-auth-key-174", "--v3-auth-proto=SHA256");

        var mt = await CollectAsync(Cred("snmp_v1", port, community: "mikrotik"));
        Assert.Equal(("v1", "router", "RB4011iGS+5HacQ2HnD", "7.12.1", "HD0123456789"), (mt.NetworkDevice!.SnmpVersion, mt.Device.Chassis, mt.Device.Model, mt.Os.Version, mt.Device.SerialNumber));
        Assert.Equal(2, mt.NetworkDevice.Interfaces.Count);
        Assert.Equal(("ether1", "up", "48:8F:5A:00:00:01"), (mt.NetworkDevice.Interfaces[0].Name!, mt.NetworkDevice.Interfaces[0].Oper!, mt.NetworkDevice.Interfaces[0].Mac!));

        var fg = await CollectAsync(Cred("snmp_v2c", port, community: "fortigate"));
        Assert.Equal(("v2c", "firewall", "7.2.5 build 1517", "FG100FTK20000001"), (fg.NetworkDevice!.SnmpVersion, fg.Device.Chassis, fg.Os.Version, fg.Device.SerialNumber));
        Assert.Contains(fg.NetworkDevice.Facts, f => f.Label == "HA mode" && f.Value == "Active-passive");
        Assert.Equal(("Kolkata DC, rack 4", "noc@example.com"), (fg.Device.Location!, fg.Device.Contact!));
        Assert.NotNull(fg.Os.LastBoot);                                              // up time

        var pa = await CollectAsync(Cred("snmp_v2c", port, community: "paloalto"));
        Assert.Equal(("firewall", "PA-3220", "10.2.4-h4"), (pa.Device.Chassis, pa.Device.Model, pa.Os.Version));

        var wlc = await CollectAsync(Cred("snmp_v3", port, user: "zq-v3", auth: "zq-auth-key-174",
            options: $$""","securityLevel":"authNoPriv","authProtocol":"sha256","context":"{{Context("cisco")}}" """));
        Assert.Equal(("v3", "wireless_controller", "C9800-40-K9", "17.9.4a", "TTM2233X0AB"), (wlc.NetworkDevice!.SnmpVersion, wlc.Device.Chassis, wlc.Device.Model, wlc.Os.Version, wlc.Device.SerialNumber));
        var ap = wlc.NetworkDevice.Neighbors.Single(x => x.Protocol == "wlc");
        Assert.Equal(("AP-FLOOR1", "10.0.20.11", "00:11:22:33:44:55"), (ap.RemoteName!, ap.RemoteAddress!, ap.RemoteChassisId!));

    }

    [SnmpdFact]
    public async Task Snmpv3_privacy_against_the_net_snmp_agent()
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SNMPD")!);
        foreach (var (user, auth, key) in new[] { ("zqsha256", "sha256", "256"), ("zqsha512", "sha512", "512"), ("zqsha1", "sha1", "160") })
        {
            var cred = Cred("snmp_v3", port, user: user, auth: $"zq-auth-key-{key}", priv: $"zq-priv-key-{key}",
                options: $$""","securityLevel":"authPriv","authProtocol":"{{auth}}","privProtocol":"aes" """);
            var doc = await Task.Run(() => SnmpCollector.Collect(System.Net.IPAddress.Loopback, cred, TimeSpan.FromSeconds(3), "1"));
            Assert.True(doc is not null, $"{user}: no answer");
            Assert.Equal(("zq-snmpd", "Zentriq CI runner", "ci@example.com"), (doc!.Device.Hostname!, doc.Device.Location!, doc.Device.Contact!));
            Assert.NotEmpty(doc.Network);
        }
        // Mistakes are named, not reported as "no answer".
        async Task<string> Fails(ScanCredential c)
        {
            var ex = await Record.ExceptionAsync(() => Task.Run(() => SnmpCollector.Collect(System.Net.IPAddress.Loopback, c, TimeSpan.FromSeconds(3), "1")));
            return ex?.Message ?? "no error";
        }
        var wrongPriv = await Fails(Cred("snmp_v3", port, user: "zqsha256", auth: "zq-auth-key-256", priv: "wrong-priv-key-0", options: ""","authProtocol":"sha256","privProtocol":"aes" """));
        Assert.Contains("decryption", wrongPriv, StringComparison.OrdinalIgnoreCase);
        var wrongAuth = await Fails(Cred("snmp_v3", port, user: "zqsha256", auth: "wrong-auth-key-0", priv: "zq-priv-key-256", options: ""","authProtocol":"sha256","privProtocol":"aes" """));
        Assert.Contains("authentication", wrongAuth, StringComparison.OrdinalIgnoreCase);
        var unknown = await Fails(Cred("snmp_v3", port, user: "nobody", auth: "zq-auth-key-256", priv: "zq-priv-key-256", options: ""","authProtocol":"sha256","privProtocol":"aes" """));
        Assert.Contains("unknown user", unknown, StringComparison.OrdinalIgnoreCase);
        Assert.True(SnmpCollector.IsAuthFailure(new InvalidOperationException(wrongAuth)) && SnmpCollector.IsAuthFailure(new InvalidOperationException(unknown)));
    }

    [SnmpSimFact]
    public async Task Snmp_v3_auth_no_priv_with_sha512()
    {
        const int port = 11172;
        Start(port, new() { ["fortigate"] = Fortigate() },
            "--v3-user=zq-sha512", "--v3-auth-key=zq-auth-key-512", "--v3-auth-proto=SHA512");
        var fg = await CollectAsync(Cred("snmp_v3", port, user: "zq-sha512", auth: "zq-auth-key-512",
            options: $$""","securityLevel":"authNoPriv","authProtocol":"sha512","context":"{{Context("fortigate")}}" """));
        Assert.Equal(("v3", "firewall", "FG100FTK20000001"), (fg.NetworkDevice!.SnmpVersion, fg.Device.Chassis, fg.Device.SerialNumber));
    }

    [SnmpSimDbFact]
    public async Task Topology_from_simulated_switches_and_router_over_snmp()
    {
        const int port = 11173;
        var (sw1, sw2, rtr) = Release174DatabaseTests.Network();
        Start(port, new() { ["sw1"] = sw1, ["sw2"] = sw2, ["rtr"] = rtr });
        var d1 = await CollectAsync(Cred("snmp_v2c", port, community: "sw1"));
        var d2 = await CollectAsync(Cred("snmp_v2c", port, community: "sw2"));
        var d3 = await CollectAsync(Cred("snmp_v2c", port, community: "rtr"));
        Assert.Equal(("switch", "switch", "router"), (d1.Device.Chassis, d2.Device.Chassis, d3.Device.Chassis));
        Assert.Equal(new[] { 10, 20 }, d1.NetworkDevice!.Interfaces.Single(i => i.Index == 48).Vlans);
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var ids = await Release174DatabaseTests.StoreAsync(c, d1, d2, d3);
        await Release174DatabaseTests.AssertLinksAsync(c, ids.Sw1, ids.Sw2, ids.Rtr, ids.Pc);
    }
}
