using System.Net;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
using Zentriq.Inventory;

namespace Zentriq.Worker.Agentless;

/// <summary>
/// Agentless inventory of network devices, printers, storage and UPS units over SNMP v1, v2c or v3 (UDP 161).
/// Read-only GET and bounded GETBULK / GETNEXT walks of standard MIBs (SNMPv2-MIB, IF-MIB, IP-MIB, ENTITY-MIB, BRIDGE-MIB,
/// Q-BRIDGE-MIB, LLDP-MIB, POWER-ETHERNET-MIB, Printer-MIB, UPS-MIB, HOST-RESOURCES-MIB), Cisco CDP/VTP MIBs and the
/// vendor profile's own objects (SnmpVendorProfiles: Cisco, HPE / Aruba, Juniper, Fortinet, Palo Alto, MikroTik, Ubiquiti, Dell …).
/// SNMPv3 with authPriv (SHA-2 + AES) is recommended; v1/v2c send the community in clear text and should be limited to
/// management networks. A v2c community that gets no answer is retried with v1 (older printers and switches).
/// </summary>
public static class SnmpCollector
{
    private const int DefaultRowsPerColumn = 600;

    private static IEnumerable<(string Column, int Max)> Columns(SnmpVendorProfile? profile) =>
        SnmpMapper.WalkColumns.Append(SnmpMapper.UpsIdentModel).Select(c => (c, DefaultRowsPerColumn))
            .Concat(NetworkSnmp.WalkColumns.Select(kv => (kv.Key, kv.Value)))
            .Concat((profile?.Columns ?? []).Select(c => (c, 4096)))
            .GroupBy(c => c.Item1).Select(g => (g.Key, g.Max(x => x.Item2)));

    /// <summary>
    /// SNMP v1 (community; one unknown object fails a whole v1 request, so objects are asked one by one), v2c (community,
    /// falls back to v1 when the agent does not answer v2c) or v3 (USM: noAuthNoPriv, authNoPriv or authPriv with
    /// MD5 / SHA-1 / SHA-256 / SHA-384 / SHA-512 and DES / 3DES / AES-128 / AES-192 / AES-256, optional context name).
    /// </summary>
    public static InventoryDocument? Collect(IPAddress ip, ScanCredential cred, TimeSpan timeout, string version)
    {
        var endpoint = new IPEndPoint(ip, cred.Int("port", 161));
        var ms = (int)timeout.TotalMilliseconds;
        var values = new Dictionary<string, string>();
        var systemOids = SnmpMapper.SystemOids.Concat(NetworkSnmp.GetOids).Distinct().ToList();
        string used;
        SnmpVendorProfile? profile;

        if (cred.Kind is "snmp_v2c" or "snmp_v1")
        {
            var community = new OctetString(cred.Secret.Community ?? "public");
            var code = cred.Kind == "snmp_v1" ? VersionCode.V1 : VersionCode.V2;
            if (code == VersionCode.V2)
            {
                IList<Variable>? got = null;
                try { got = Messenger.Get(code, endpoint, community, Vars(systemOids), ms); }
                catch (Lextm.SharpSnmpLib.Messaging.TimeoutException) { }
                catch (ErrorException) { }
                if (got is null || got.All(x => x.Data.TypeCode is SnmpType.NoSuchObject or SnmpType.NoSuchInstance)) code = VersionCode.V1;
                else Add(values, got);
            }
            if (code == VersionCode.V1)
            {
                // SNMPv1 agents: one unknown OID fails the whole request, so ask for the system group, then one object at a time.
                try { Add(values, Messenger.Get(code, endpoint, community, Vars(SnmpMapper.SystemOids.Take(6)), ms)); }
                catch (Exception ex) when (ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or ErrorException) { return null; }
                if (values.Count == 0) return null;
                foreach (var o in systemOids.Skip(6)) GetOne(code, endpoint, community, o, ms, values);
            }
            if (values.Count == 0) return null;
            used = code == VersionCode.V1 ? "v1" : "v2c";
            profile = VendorScalars(values, oids =>
            {
                if (code == VersionCode.V1) { foreach (var o in oids) GetOne(code, endpoint, community, o, ms, values); return; }
                try { Add(values, Messenger.Get(code, endpoint, community, Vars(oids), ms)); }
                catch (Exception ex) when (ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or ErrorException) { }
            });
            foreach (var (col, max) in Columns(profile))
            {
                var list = new List<Variable>();
                try
                {
                    if (code == VersionCode.V1) Messenger.Walk(code, endpoint, community, new ObjectIdentifier(col), list, ms, WalkMode.WithinSubtree);
                    else Messenger.BulkWalk(code, endpoint, community, OctetString.Empty, new ObjectIdentifier(col), list, ms, 25, WalkMode.WithinSubtree, null, null);
                }
                catch (Exception ex) when (ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or ErrorException) { }
                Add(values, list.Take(max));
            }
        }
        else
        {
            var user = new OctetString(cred.Username ?? "");
            var context = new OctetString(cred.Str("context") ?? "");
            var priv = Privacy(cred);
            var discovery = Messenger.GetNextDiscovery(SnmpType.GetRequestPdu);
            ReportMessage report;
            try { report = discovery.GetResponse(ms, endpoint); }
            catch (Lextm.SharpSnmpLib.Messaging.TimeoutException) { return null; }
            void Get3(IEnumerable<string> oids)
            {
                var list = Vars(oids);
                for (var attempt = 0; ; attempt++)
                {
                    var request = new GetRequestMessage(VersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, user, context, list, priv, Messenger.MaxMessageSize, report);
                    ISnmpMessage reply;
                    try { reply = request.GetResponse(ms, endpoint); }
                    catch (Lextm.SharpSnmpLib.Messaging.TimeoutException)
                    {
                        // The agent answered engine discovery, so it is there: agents drop a request they cannot decrypt.
                        throw new InvalidOperationException("SNMPv3: the device answered engine discovery but not the request: usually a wrong privacy (decryption) key or protocol.");
                    }
                    if (reply.Pdu().TypeCode == SnmpType.ReportPdu)
                    {
                        // The agent refused the request and said why (RFC 3414 / 3413 counters).
                        var why = ReportReason(reply.Pdu().Variables.FirstOrDefault()?.Id.ToString());
                        if (why == NotInTime && attempt == 0) { report = discovery.GetResponse(ms, endpoint); continue; }
                        throw new InvalidOperationException(why);
                    }
                    if (reply.Pdu().ErrorStatus.ToInt32() != 0) throw new InvalidOperationException($"SNMP error status {reply.Pdu().ErrorStatus.ToInt32()}.");
                    Add(values, reply.Pdu().Variables);
                    return;
                }
            }
            Get3(systemOids);
            used = "v3";
            profile = VendorScalars(values, oids =>
            {
                try { Get3(oids); }
                catch (Exception ex) when (ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or ErrorException or InvalidOperationException) { }
            });
            foreach (var (col, max) in Columns(profile))
            {
                var list = new List<Variable>();
                try { Messenger.BulkWalk(VersionCode.V3, endpoint, user, context, new ObjectIdentifier(col), list, ms, 25, WalkMode.WithinSubtree, priv, report); }
                catch (Exception ex) when (ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or ErrorException) { }
                Add(values, list.Take(max));
            }
        }
        if (!values.ContainsKey(SnmpMapper.SysDescr) && !values.ContainsKey(SnmpMapper.SysName)) return null;
        var doc = SnmpMapper.Map(values, ip.ToString(), version);
        if (doc.NetworkDevice is not null) doc.NetworkDevice.SnmpVersion = used;
        return doc;
    }

    private const string NotInTime = "SNMPv3: the device's time window did not match (retried after a new engine discovery).";

    /// <summary>The reason in an SNMPv3 report (usmStats… and snmpUnknownContexts counters).</summary>
    internal static string ReportReason(string? oid) => oid?.TrimStart('.') switch
    {
        "1.3.6.1.6.3.15.1.1.1.0" => "SNMPv3: the device does not support this security level (authNoPriv / authPriv).",
        "1.3.6.1.6.3.15.1.1.2.0" => NotInTime,
        "1.3.6.1.6.3.15.1.1.3.0" => "SNMPv3 authentication failed: unknown user name.",
        "1.3.6.1.6.3.15.1.1.4.0" => "SNMPv3: unknown engine ID.",
        "1.3.6.1.6.3.15.1.1.5.0" => "SNMPv3 authentication failed: wrong authentication key or protocol.",
        "1.3.6.1.6.3.15.1.1.6.0" => "SNMPv3 decryption failed: wrong privacy key or protocol.",
        "1.3.6.1.6.3.12.1.4.0" => "SNMPv3: the context is unavailable on the device.",
        "1.3.6.1.6.3.12.1.5.0" => "SNMPv3: unknown context name.",
        _ => $"SNMPv3: the device refused the request (report {oid ?? "without a reason"}).",
    };

    /// <summary>
    /// Reads the vendor profile's own objects (model, serial, firmware, CPU, memory, facts). A device whose sysObjectID
    /// names no profile is asked the probe objects first (UniFi access points and Synology NAS answer as Net-SNMP).
    /// </summary>
    private static SnmpVendorProfile? VendorScalars(Dictionary<string, string> values, Action<List<string>> get)
    {
        values.TryGetValue(SnmpMapper.SysObjectId, out var oid);
        values.TryGetValue(SnmpMapper.SysDescr, out var descr);
        var profile = SnmpVendorProfiles.Match(oid?.TrimStart('.'), descr);
        if (profile is null)
        {
            var probes = SnmpVendorProfiles.ProbeOids().ToList();
            if (probes.Count > 0) get(probes);
            profile = SnmpVendorProfiles.Match(oid?.TrimStart('.'), descr, values);
        }
        var oids = profile?.ScalarOids().Where(o => !values.ContainsKey(o)).Distinct().ToList() ?? [];
        if (oids.Count > 0) get(oids);
        return profile;
    }

    private static List<Variable> Vars(IEnumerable<string> oids) => oids.Select(o => new Variable(new ObjectIdentifier(o))).ToList();

    private static void GetOne(VersionCode code, IPEndPoint endpoint, OctetString community, string oid, int ms, Dictionary<string, string> values)
    {
        try { Add(values, Messenger.Get(code, endpoint, community, Vars([oid]), ms)); }
        catch (Exception ex) when (ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or ErrorException) { }
    }

    private static IPrivacyProvider Privacy(ScanCredential cred)
    {
        var level = (cred.Str("securityLevel") ?? "authPriv").ToLowerInvariant();
        var authName = (cred.Str("authProtocol") ?? "sha1").ToLowerInvariant();
        if (level == "noauthnopriv" || authName == "none") return new DefaultPrivacyProvider(DefaultAuthenticationProvider.Instance);
        var authPass = new OctetString(cred.Secret.AuthPassword ?? "");
        IAuthenticationProvider auth = authName switch
        {
            "md5" => new MD5AuthenticationProvider(authPass),
            "sha256" => new SHA256AuthenticationProvider(authPass),
            "sha384" => new SHA384AuthenticationProvider(authPass),
            "sha512" => new SHA512AuthenticationProvider(authPass),
            _ => new SHA1AuthenticationProvider(authPass),
        };
        var privName = level == "authnopriv" ? "none" : (cred.Str("privProtocol") ?? "aes").ToLowerInvariant();
        var privPass = new OctetString(cred.Secret.PrivPassword ?? cred.Secret.AuthPassword ?? "");
        return privName switch
        {
            "none" => new DefaultPrivacyProvider(auth),
            "des" => new DESPrivacyProvider(privPass, auth),
            "3des" => new TripleDESPrivacyProvider(privPass, auth),
            "aes192" => new AES192PrivacyProvider(privPass, auth),
            "aes256" => new AES256PrivacyProvider(privPass, auth),
            _ => new AESPrivacyProvider(privPass, auth),
        };
    }

    /// <summary>Values as text; binary octet strings (MAC addresses, chassis ids, packed IPs) as hex.</summary>
    public static void Add(Dictionary<string, string> values, IEnumerable<Variable> vars)
    {
        foreach (var v in vars)
        {
            if (v.Data.TypeCode is SnmpType.NoSuchObject or SnmpType.NoSuchInstance or SnmpType.EndOfMibView) continue;
            var id = v.Id.ToString();
            values[id] = v.Data switch
            {
                OctetString os when NetworkSnmp.HexColumns.Any(h => id.StartsWith(h, StringComparison.Ordinal)) || !Printable(os.GetRaw()) => os.ToHexString(),
                TimeTicks tt => tt.ToUInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => v.Data.ToString() ?? "",
            };
        }
    }

    private static bool Printable(byte[] raw)
    {
        if (raw.Length == 0) return true;
        var n = raw.Length > 0 && raw[^1] == 0 ? raw.Length - 1 : raw.Length; // a trailing NUL is common
        for (var i = 0; i < n; i++)
        {
            var b = raw[i];
            if (b < 0x20 && b != 0x09 && b != 0x0A && b != 0x0D) return false;
        }
        return true;
    }

    public static bool IsAuthFailure(Exception ex) =>
        ex.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("unknown user", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("decryption", StringComparison.OrdinalIgnoreCase);
}
