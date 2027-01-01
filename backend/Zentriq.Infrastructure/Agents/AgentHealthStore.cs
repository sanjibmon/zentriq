using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Inventory;

namespace Zentriq.Infrastructure.Agents;

/// <summary>
/// Agent health (build 177): the report an agent sends with each check-in, what the server did with its last
/// inventory, and the evaluation (<see cref="AgentHealth"/>) shown in the console. A change between healthy, warning
/// and unhealthy is written to the audit log (<c>agent.health</c>).
/// </summary>
public static class AgentHealthStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task InventoryResultAsync(NpgsqlDataSource ds, Guid agentId, string result, string? error, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            UPDATE zentriq.agent_registrations SET last_inventory_result = @r, last_inventory_error = @e, last_inventory_result_at = now() WHERE id = @id
            """);
        cmd.Parameters.AddWithValue("id", agentId);
        cmd.Parameters.AddWithValue("r", result);
        cmd.Parameters.Add(new NpgsqlParameter("e", NpgsqlDbType.Text) { Value = (object?)(error is { Length: > 500 } ? error[..500] : error) ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task RecordAsync(NpgsqlDataSource ds, AuditWriter audit, Guid agentId, AgentHealthReport? report, string? latestVersion, CancellationToken ct)
    {
        try
        {
            if (report is not null)
            {
                if (report.CollectorErrorSamples is { Count: > 5 }) report.CollectorErrorSamples = report.CollectorErrorSamples.Take(5).ToList();
                await using var up = ds.CreateCommand("UPDATE zentriq.agent_registrations SET health = @h::jsonb, health_reported_at = now() WHERE id = @id");
                up.Parameters.AddWithValue("id", agentId);
                up.Parameters.AddWithValue("h", JsonSerializer.Serialize(report, Json));
                await up.ExecuteNonQueryAsync(ct);
            }
            var (input, previous, host) = await LoadAsync(ds, agentId, latestVersion, ct);
            if (input is null) return;
            input.Online = true;   // it is checking in now
            var result = AgentHealth.Evaluate(input, DateTimeOffset.UtcNow);
            if (result.Status == previous) return;
            await using (var st = ds.CreateCommand("UPDATE zentriq.agent_registrations SET health_status = @s, health_changed_at = now() WHERE id = @id"))
            {
                st.Parameters.AddWithValue("id", agentId);
                st.Parameters.AddWithValue("s", result.Status);
                await st.ExecuteNonQueryAsync(ct);
            }
            if (previous is not null || result.Status == "unhealthy")
                await audit.WriteAsync(new AuditActor(null, "Zentriq server", null), "agent.health", host ?? agentId.ToString(),
                    result.Status == "unhealthy" ? "Failure" : "Success",
                    new { agentId, from = previous, to = result.Status, problems = result.Problems, warnings = result.Warnings }, ct: ct);
        }
        catch (Exception ex) when (ex is NpgsqlException or JsonException) { /* health is informational; never fail a check-in */ }
    }

    /// <summary>The evaluation input of one agent, its stored health status and host name.</summary>
    public static async Task<(AgentHealthInput? Input, string? Previous, string? Host)> LoadAsync(NpgsqlDataSource ds, Guid agentId, string? latestVersion, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"{Select} WHERE r.id = @id");
        cmd.Parameters.AddWithValue("id", agentId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return (null, null, null);
        return (Read(r, latestVersion, 0), r.IsDBNull(15) ? null : r.GetString(15), r.IsDBNull(16) ? null : r.GetString(16));
    }

    /// <summary>Columns for <see cref="Read"/> (alias r = agent_registrations), then health_status, host name. The failed updates are
    /// collected once (IN), not searched again for every agent: asset_actions has no index on agent_id.</summary>
    public const string Select = """
        SELECT r.status, COALESCE(r.online_until > now(), false), r.last_checkin_at, r.last_inventory_at, r.inventory_minutes, r.checkin_minutes,
               r.cert_not_after, r.last_inventory_result, r.last_inventory_error, r.last_inventory_result_at, r.agent_version,
               r.id IN (SELECT x.agent_id FROM zentriq.asset_actions x WHERE x.agent_id IS NOT NULL AND x.kind = 'agent-update' AND x.status = 'failed' AND x.requested_at > now() - interval '7 days'
                         AND NOT EXISTS (SELECT 1 FROM zentriq.asset_actions y WHERE y.agent_id = x.agent_id AND y.kind = 'agent-update' AND y.requested_at > x.requested_at)),
               r.last_tamper_at, r.health::text, r.health_reported_at, r.health_status, r.hostname
          FROM zentriq.agent_registrations r
        """;

    public sealed record Row(AgentHealthResult Result, AgentHealthReport? Report, DateTimeOffset? ReportAt, string? InventoryResult, string? InventoryError,
        bool Online, bool UpdateAvailable, DateTimeOffset? LastCheckin, string Version, string Platform, object Identity);

    /// <summary>Health, synchronisation and identity of every agent registration.</summary>
    public static async Task<Dictionary<Guid, Row>> ListAsync(NpgsqlDataSource ds, IReadOnlyDictionary<string, string?> latestBy, CancellationToken ct, DeviceFilter? filter = null)
    {
        await using var cmd = ds.CreateCommand(Select.Replace("SELECT r.status,", """
            SELECT r.id, r.platform, r.cert_thumbprint, r.enrolled_at, a.serial_number, a.hostname,
                   (SELECT i.value FROM zentriq.asset_identifiers i WHERE i.asset_id = r.asset_id AND i.kind = 'smbios_uuid' LIMIT 1),
                   r.status,
            """).Replace("FROM zentriq.agent_registrations r", "FROM zentriq.agent_registrations r LEFT JOIN zentriq.assets a ON a.id = r.asset_id"));
        (filter ?? DeviceFilter.None).Apply(cmd);
        var map = new Dictionary<Guid, Row>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var now = DateTimeOffset.UtcNow;
        while (await r.ReadAsync(ct))
        {
            var platform = r.GetString(1);
            var input = Read(r, latestBy.GetValueOrDefault(platform), 7);
            var result = AgentHealth.Evaluate(input, now);
            var thumb = r.IsDBNull(2) ? null : r.GetString(2);
            var identity = new
            {
                agentId = r.GetGuid(0), certificateThumbprint = thumb, enrolledAt = r.GetFieldValue<DateTimeOffset>(3),
                serialNumber = r.IsDBNull(4) ? null : r.GetString(4), assetHostname = r.IsDBNull(5) ? null : r.GetString(5),
                smbiosUuid = r.IsDBNull(6) ? null : r.GetString(6),
            };
            map[r.GetGuid(0)] = new Row(result, input.Report, input.ReportAt, input.LastInventoryResult, input.LastInventoryError, input.Online,
                input.UpdateAvailable, input.LastCheckin, r.IsDBNull(17) ? "" : r.GetString(17), platform, identity);
        }
        return map;
    }

    public static AgentHealthInput Read(NpgsqlDataReader r, string? latestVersion, int o)
    {
        DateTimeOffset? D(int i) => r.IsDBNull(o + i) ? null : r.GetFieldValue<DateTimeOffset>(o + i);
        string? S(int i) => r.IsDBNull(o + i) ? null : r.GetString(o + i);
        AgentHealthReport? rep = null;
        if (S(13) is { } json) try { rep = JsonSerializer.Deserialize<AgentHealthReport>(json, Json); } catch (JsonException) { }
        return new AgentHealthInput
        {
            Status = r.GetString(o), Online = r.GetBoolean(o + 1), LastCheckin = D(2), LastInventory = D(3), InventoryMinutes = r.GetInt32(o + 4), CheckinMinutes = r.GetInt32(o + 5),
            CertificateExpires = D(6), LastInventoryResult = S(7), LastInventoryError = S(8), LastInventoryResultAt = D(9),
            UpdateAvailable = r.GetString(o + 0) == "active" && AgentProtocol.IsOlderVersion(S(10), latestVersion),
            UpdateFailed = r.GetBoolean(o + 11), LastTamperAt = D(12), Report = rep, ReportAt = D(14),
        };
    }
}
