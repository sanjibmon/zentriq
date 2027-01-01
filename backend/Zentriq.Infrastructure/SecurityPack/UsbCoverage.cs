using Npgsql;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Inventory;

namespace Zentriq.Infrastructure.SecurityPack;

/// <summary>
/// Which USB policy each device gets, and what the devices report about it (phase 3.1). The policy is chosen as in
/// <see cref="SecurityPackStore.PolicyForAsync"/>: the strictest policy of the device's groups, otherwise the policy for all
/// devices. A policy in the console is not proof that a device enforces it, so four things are kept apart: the policy was not
/// fetched yet, it was fetched, the device reported that it acted on a drive, or the device reported that it could not.
/// </summary>
public static class UsbCoverage
{
    /// <summary>Policy states and report states that devices can be listed by. "unsupported": Windows devices whose agent cannot control USB drives, or without an agent.</summary>
    public static readonly string[] States = ["enabled", "disabled", "notconfigured", "audit", "readonly", "block", "enforced", "failed", "unproven", "monitoring", "waiting", "unsupported"];

    /// <summary>One row for each device: id, mode (null: not configured), proof (enforced, failed, unproven, monitoring, waiting; null: nothing to enforce).</summary>
    private const string Rows = $$"""
        dev AS MATERIALIZED (
          SELECT a.id, a.department_id, a.location_id, a.os_family, max(r.secpack_revision) AS revision
            FROM zentriq.assets a JOIN zentriq.agent_registrations r ON r.asset_id = a.id AND r.status = 'active' AND 'security-pack' = ANY(COALESCE(r.capabilities, ARRAY[]::text[]))
           WHERE a.status = 'active' GROUP BY a.id, a.department_id, a.location_id, a.os_family),
        pol AS MATERIALIZED (
          SELECT p.group_id, p.updated_at, CASE WHEN p.settings ->> 'mode' IN ('audit','readonly','block') THEN p.settings ->> 'mode' ELSE 'off' END AS mode
            FROM zentriq.secpack_policies p WHERE p.area = 'usb'),
        eff AS (
          SELECT a.id, a.revision, COALESCE(gp.mode, ap.mode) AS mode, COALESCE(gp.updated_at, ap.updated_at) AS since
            FROM dev a
            LEFT JOIN LATERAL (SELECT pol.mode, pol.updated_at FROM pol JOIN zentriq.device_groups g ON g.id = pol.group_id WHERE {{AppControlStore.MemberSql}}
                                ORDER BY array_position(ARRAY['block','readonly','audit','off'], pol.mode), pol.updated_at LIMIT 1) gp ON true
            LEFT JOIN pol ap ON ap.group_id IS NULL),
        cur AS (SELECT COALESCE((SELECT (s.value ->> 'revision')::bigint FROM zentriq.system_settings s WHERE s.key = 'securitypack.revision'), 1) AS revision),
        cov AS MATERIALIZED (
          SELECT eff.id, eff.mode,
                 CASE WHEN eff.mode IS NULL OR eff.mode = 'off' THEN NULL
                      WHEN eff.revision IS DISTINCT FROM cur.revision THEN 'waiting'
                      WHEN eff.mode = 'audit' THEN 'monitoring'
                      ELSE COALESCE((SELECT CASE WHEN e.kind = 'failed' THEN 'failed' ELSE 'enforced' END FROM zentriq.usb_events e
                                      WHERE e.asset_id = eff.id AND e.kind IN ('blocked','readonly','allowed','failed') AND e.at >= eff.since ORDER BY e.at DESC, e.id DESC LIMIT 1), 'unproven') END AS proof
            FROM eff CROSS JOIN cur)
        """;

    private const string Unsupported = """
        SELECT a.id FROM zentriq.assets a WHERE a.status = 'active' AND a.os_family = 'windows' AND NOT EXISTS (SELECT 1 FROM dev WHERE dev.id = a.id)
        """;

    /// <summary>The devices of a state (@state).</summary>
    public const string DevicesSql = $"""
        WITH {Rows}
        SELECT cov.id FROM cov WHERE cov.mode = @state OR cov.proof = @state OR (@state = 'enabled' AND cov.mode <> 'off') OR (@state = 'disabled' AND cov.mode = 'off') OR (@state = 'notconfigured' AND cov.mode IS NULL)
        UNION ALL SELECT x.id FROM ({Unsupported}) x WHERE @state = 'unsupported'
        """;

    public sealed record Coverage(long Devices, long Enabled, long Disabled, long NotConfigured, long Audit, long Readonly, long Block,
        long Enforced, long Failed, long Unproven, long Monitoring, long Waiting, long Unsupported);

    public static async Task<Coverage> LoadAsync(NpgsqlConnection conn, DeviceFilter filter, CancellationToken ct)
    {
        await using var cmd = filter.Apply(new NpgsqlCommand($"""
            WITH {Rows}
            SELECT count(*), count(*) FILTER (WHERE mode <> 'off'), count(*) FILTER (WHERE mode = 'off'), count(*) FILTER (WHERE mode IS NULL),
                   count(*) FILTER (WHERE mode = 'audit'), count(*) FILTER (WHERE mode = 'readonly'), count(*) FILTER (WHERE mode = 'block'),
                   count(*) FILTER (WHERE proof = 'enforced'), count(*) FILTER (WHERE proof = 'failed'), count(*) FILTER (WHERE proof = 'unproven'),
                   count(*) FILTER (WHERE proof = 'monitoring'), count(*) FILTER (WHERE proof = 'waiting'), (SELECT count(*) FROM ({Unsupported}) x)
              FROM cov
            """, conn));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        long L(int i) => r.GetInt64(i);
        return new Coverage(L(0), L(1), L(2), L(3), L(4), L(5), L(6), L(7), L(8), L(9), L(10), L(11), L(12));
    }

    /// <summary>Policy and report state of every device, for comparison with <see cref="SecurityPackStore.PolicyForAsync"/> in tests.</summary>
    public static async Task<Dictionary<Guid, (string? Mode, string? Proof)>> DevicesAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"WITH {Rows} SELECT id, mode, proof FROM cov", conn);
        var map = new Dictionary<Guid, (string?, string?)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) map[r.GetGuid(0)] = (r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
        return map;
    }
}
