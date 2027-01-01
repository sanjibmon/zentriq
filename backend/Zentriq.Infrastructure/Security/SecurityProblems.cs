using Npgsql;
using Zentriq.Domain;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Patches;

namespace Zentriq.Infrastructure.Security;

/// <summary>A reason why a device counts as having a security problem. The query returns the IDs of active devices (id).</summary>
public sealed record SecurityReason(string Key, string Label, string Definition, string Module, string Permission, string Sql);

/// <summary>
/// Different devices with a security problem, and the reasons (phase 3.1). Each reason uses the definition of its module, so its
/// number is the one the module shows. A device counts once in the total, whatever the number of its reasons or findings.
/// </summary>
public static class SecurityProblems
{
    private const string Open = """
        SELECT f.asset_id AS id FROM zentriq.vuln_findings f JOIN zentriq.vuln_cves c ON c.cve_id = f.cve_id JOIN zentriq.assets a ON a.id = f.asset_id
         WHERE a.status = 'active' AND f.status IN ('open','in_progress')
        """;

    /// <summary>A Windows control that the inventory reports as off (unknown is not a problem; it is not known).</summary>
    private static string Off(string expression) => $"""
        SELECT a.id FROM zentriq.assets a JOIN zentriq.asset_inventory_documents d ON d.asset_id = a.id
         WHERE a.status = 'active' AND a.os_family = 'windows' AND {expression}
        """;

    public static readonly IReadOnlyList<SecurityReason> All =
    [
        new("vuln_critical", "Critical vulnerability", "At least one open or in-progress finding of critical severity", Modules.Vulnerability, Permissions.VulnView, $"{Open} AND c.severity = 'critical'"),
        new("vuln_high", "High vulnerability", "At least one open or in-progress finding of high severity", Modules.Vulnerability, Permissions.VulnView, $"{Open} AND c.severity = 'high'"),
        new("vuln_exploited", "Known exploited vulnerability", "At least one open or in-progress finding that is known to be exploited, of any severity", Modules.Vulnerability, Permissions.VulnView, $"{Open} AND (c.kev OR c.ms_exploited)"),
        new("config", "Failed high-severity check", "Fails at least one high-severity check of the default security baseline", Modules.Configuration, Permissions.SecurityView, """
            SELECT s.asset_id AS id FROM zentriq.sec_scores s JOIN zentriq.assets a ON a.id = s.asset_id
             WHERE a.status = 'active' AND s.failed_high > 0 AND s.score IS NOT NULL
               AND s.baseline_id = (SELECT b.id FROM zentriq.sec_baselines b ORDER BY b.built_in DESC, b.enabled DESC, b.name LIMIT 1)
            """),
        new("patch", "Missing security update", "Misses at least one critical or security update, or its installation failed", Modules.Patch, Permissions.PatchView, $"""
            SELECT a.id FROM zentriq.assets a
             WHERE a.status = 'active'
               AND EXISTS (SELECT 1 FROM zentriq.agent_registrations r WHERE r.asset_id = a.id AND r.status = 'active' AND '{PatchStore.Capability}' = ANY(r.capabilities))
               AND EXISTS (SELECT 1 FROM zentriq.asset_patches ap JOIN zentriq.patches p ON p.id = ap.patch_id
                            WHERE ap.asset_id = a.id AND ap.state IN ('missing','failed') AND (p.classification IN ('critical','security') OR p.severity IN ('critical','important')))
            """),
        new("encryption", "Disk encryption off", "The inventory reports that disk encryption is off (Windows)", Modules.Dashboards, Permissions.AssetsView, Off("d.document #>> '{security,diskEncryption}' = 'false'")),
        new("firewall", "Firewall off", "The inventory reports that the firewall is off (Windows)", Modules.Dashboards, Permissions.AssetsView, Off("d.document #>> '{security,firewallEnabled}' = 'false'")),
        new("antivirus", "Antivirus not active", "The inventory reports antivirus software, and none of it is active (Windows)", Modules.Dashboards, Permissions.AssetsView, Off(AntivirusOff)),
        new("admins", "Administrator to remove", "Has at least one local administrator that the privilege policy does not allow", Modules.SecurityPack, Permissions.PrivilegeView, """
            SELECT m.asset_id AS id FROM zentriq.device_local_admins m JOIN zentriq.assets a ON a.id = m.asset_id WHERE a.status = 'active' AND m.status = 'to_remove'
            """),
    ];

    private const string AntivirusOff = """
        CASE WHEN jsonb_typeof(d.document #> '{security,antivirus}') IS DISTINCT FROM 'array' THEN false
              WHEN jsonb_array_length(d.document #> '{security,antivirus}') = 0 THEN false
              ELSE NOT EXISTS (SELECT 1 FROM jsonb_array_elements(d.document #> '{security,antivirus}') x WHERE x ->> 'enabled' = 'true') END
        """;

    public static SecurityReason? Find(string key) => All.FirstOrDefault(r => r.Key == key);

    private static string Union(IEnumerable<SecurityReason> reasons) => string.Join(" UNION ALL ", reasons.Select(r => $"SELECT '{r.Key}'::text AS k, q.id FROM ({r.Sql}) q"));

    /// <summary>The different devices with at least one of the reasons.</summary>
    public static string DevicesSql(IReadOnlyCollection<SecurityReason> reasons) => $"SELECT DISTINCT p.id FROM ({Union(reasons)}) p";

    public sealed record ReasonCount(string Key, string Label, string Definition, long Devices, long OnlyReason);
    /// <summary><paramref name="Checked"/>: active devices. <paramref name="ByReasons"/>: devices with exactly 1, 2, 3 … reasons; they add up to Affected.</summary>
    public sealed record Summary(long Checked, long Affected, IReadOnlyList<ReasonCount> Reasons, IReadOnlyList<long> ByReasons);

    public static async Task<Summary> LoadAsync(NpgsqlConnection conn, IReadOnlyCollection<SecurityReason> reasons, DeviceFilter filter, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"""
            WITH p AS MATERIALIZED (SELECT DISTINCT u.k, u.id FROM ({Union(reasons)}) u),
                 n AS MATERIALIZED (SELECT p.id, count(*) AS c FROM p GROUP BY p.id)
            SELECT 'reason', p.k, count(*), count(*) FILTER (WHERE n.c = 1) FROM p JOIN n ON n.id = p.id GROUP BY p.k
            UNION ALL SELECT 'number', n.c::text, count(*), 0 FROM n GROUP BY n.c
            UNION ALL SELECT 'active', '', count(*), 0 FROM zentriq.assets a WHERE a.status = 'active'
            """, conn) { CommandTimeout = 60 };
        filter.Apply(cmd);
        var found = new Dictionary<string, (long All, long Only)>();
        var numbers = new SortedDictionary<int, long>();
        long active = 0;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            switch (r.GetString(0))
            {
                case "reason": found[r.GetString(1)] = (r.GetInt64(2), r.GetInt64(3)); break;
                case "number": numbers[int.Parse(r.GetString(1), System.Globalization.CultureInfo.InvariantCulture)] = r.GetInt64(2); break;
                default: active = r.GetInt64(2); break;
            }
        }
        return new Summary(active, numbers.Values.Sum(),
            reasons.Select(x => new ReasonCount(x.Key, x.Label, x.Definition, found.GetValueOrDefault(x.Key).All, found.GetValueOrDefault(x.Key).Only)).ToList(),
            Enumerable.Range(1, numbers.Count == 0 ? 0 : numbers.Keys.Max()).Select(i => numbers.GetValueOrDefault(i)).ToList());
    }
}
