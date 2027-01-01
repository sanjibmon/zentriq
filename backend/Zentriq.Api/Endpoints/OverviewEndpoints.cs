using Npgsql;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Inventory;

namespace Zentriq.Api.Endpoints;

/// <summary>Everything the home dashboard draws, computed in one round of read-only queries.</summary>
public static class OverviewEndpoints
{
    public sealed record KeyCount(string Key, long Count)
    {
        /// <summary>The sum of the values after the largest ones, not a value that is called "Other" (phase 3.1).</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Rest { get; init; }
    }
    public sealed record Posture(string Key, long Yes, long No, long Unknown) { public string? Facet { get; init; } }
    public sealed record DayPoint(DateOnly Day, long New, long Total);

    /// <summary>Days without contact the dashboard and reports count devices for (build 170).</summary>
    public static readonly int[] OfflineThresholds = [7, 15, 30, 60, 90];

    public static void MapOverviewEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/dashboard/overview", async (NpgsqlDataSource ds, DeviceQuery device, CancellationToken ct) =>
        {
            DeviceFilter f = device;
            await using var conn = await ds.OpenConnectionAsync(ct);

            async Task<List<KeyCount>> Counts(string sql)
            {
                var list = new List<KeyCount>();
                await using var cmd = f.Apply(new NpgsqlCommand(sql, conn));
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) list.Add(new KeyCount(r.IsDBNull(0) ? "unknown" : r.GetString(0), r.GetInt64(1)) { Rest = r.FieldCount > 2 && r.GetBoolean(2) });
                return list;
            }
            async Task<List<KeyCount>> Unfiltered(string sql)
            {
                var list = new List<KeyCount>();
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) list.Add(new KeyCount(r.GetString(0), r.GetInt64(1)));
                return list;
            }
            async Task<long> Scalar(string sql)
            {
                await using var cmd = f.Apply(new NpgsqlCommand(sql, conn));
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0L);
            }

            const string Active = "FROM zentriq.assets a WHERE a.status = 'active'";
            const string HasAgent = "EXISTS (SELECT 1 FROM zentriq.agent_registrations r WHERE r.asset_id = a.id AND r.status = 'active')";

            var kpi = new Dictionary<string, long>
            {
                ["assets"] = await Scalar($"SELECT count(*) {Active}"),
                ["servers"] = await Scalar($"SELECT count(*) {Active} AND a.category = 'server'"),
                ["endpoints"] = await Scalar($"SELECT count(*) {Active} AND a.category = 'endpoint'"),
                ["networkDevices"] = await Scalar($"SELECT count(*) {Active} AND a.category IN ('network_device','printer','iot')"),
                ["inventoried"] = await Scalar($"SELECT count(*) {Active} AND a.inventory_status = 'success'"),
                ["withAgent"] = await Scalar($"SELECT count(*) {Active} AND {HasAgent}"),
                ["agentsOnline"] = await Scalar("SELECT count(*) FROM zentriq.agent_registrations WHERE status = 'active' AND online_until > now()"),
                ["agents"] = await Scalar("SELECT count(*) FROM zentriq.agent_registrations WHERE status = 'active'"),
                ["virtual"] = await Scalar($"SELECT count(*) {Active} AND EXISTS (SELECT 1 FROM zentriq.asset_inventory_documents d WHERE d.asset_id = a.id AND d.document #>> '{{hardware,isVirtual}}' = 'true')"),
                ["stale"] = await Scalar($"SELECT count(*) {Active} AND a.last_seen_at < now() - interval '30 days'"),
                ["newLast7"] = await Scalar($"SELECT count(*) {Active} AND a.first_seen_at > now() - interval '7 days'"),
                ["retired"] = await Scalar("SELECT count(*) FROM zentriq.assets WHERE status = 'retired'"),
                ["softwareTitles"] = await Scalar($"SELECT count(DISTINCT lower(s.name)) FROM zentriq.software_inventory s JOIN zentriq.assets a ON a.id = s.asset_id WHERE a.status = 'active'"),
                ["softwareInstalls"] = await Scalar($"SELECT count(*) FROM zentriq.software_inventory s JOIN zentriq.assets a ON a.id = s.asset_id WHERE a.status = 'active'"),
                ["scans30"] = await Scalar("SELECT count(*) FROM zentriq.discovery_scans WHERE created_at > now() - interval '30 days'"),
                ["lowDisk"] = await Scalar($$"""
                    SELECT count(*) {{Active}} AND EXISTS (SELECT 1 FROM zentriq.asset_inventory_documents d, jsonb_array_elements(COALESCE(d.document #> '{hardware,volumes}', '[]')) v
                        WHERE d.asset_id = a.id AND (v ->> 'sizeBytes')::numeric > 0 AND (v ->> 'freeBytes')::numeric / (v ->> 'sizeBytes')::numeric < 0.10)
                    """),
            };

            async Task<List<KeyCount>> Facet(string facet)
            {
                var top = AssetFacets.Top.GetValueOrDefault(facet);
                var expr = AssetFacets.Expr[facet];
                var sql = $"SELECT {expr} AS k, count(*) {AssetFacets.From} WHERE a.status = 'active' AND {expr} IS NOT NULL GROUP BY 1 ORDER BY 2 DESC, 1";
                if (top > 0)
                    // The rest is a row of its own: a department that is really called "Other" stays apart from it.
                    sql = $"SELECT CASE WHEN rn <= {top} THEN k ELSE 'Other' END, sum(n)::bigint, rn > {top} FROM (SELECT k, n, row_number() OVER (ORDER BY n DESC, k) rn FROM ({sql.Replace("count(*)", "count(*) AS n")}) t0) t GROUP BY 1, 3 ORDER BY 2 DESC, 3, 1";
                return await Counts(sql);
            }

            var facets = new Dictionary<string, List<KeyCount>>();
            foreach (var name in new[] { "category", "os", "inventory", "type", "vendor", "coverage", "health", "seen", "ram", "cores", "cpu", "disk", "free", "criticality", "department", "location" })
                facets[name] = await Facet(name);
            var byCategory = facets["category"];
            var byOs = facets["os"];
            var byInventory = facets["inventory"];
            var byCriticality = facets["criticality"];
            var byType = facets["type"];
            var byManufacturer = facets["vendor"];
            var coverage = facets["coverage"];
            var agentHealth = facets["health"];
            var ram = facets["ram"];
            var topSoftware = await Counts("""
                SELECT min(s.name), count(DISTINCT s.asset_id) FROM zentriq.software_inventory s JOIN zentriq.assets a ON a.id = s.asset_id
                 WHERE a.status = 'active' GROUP BY lower(s.name) ORDER BY 2 DESC, 1 LIMIT 10
                """);
            // Scans examine addresses, not devices: these figures are never limited by the device filter.
            var scanResults = await Unfiltered("""
                SELECT r.status, count(*) FROM zentriq.scan_results r JOIN zentriq.discovery_scans s ON s.id = r.scan_id
                 WHERE s.created_at > now() - interval '30 days' AND r.status <> 'unreachable' GROUP BY 1 ORDER BY 2 DESC
                """);

            // Security posture (Windows inventory): yes / no / unknown per control.
            var posture = new List<Posture>();
            foreach (var (key, facet) in new[] { ("Disk encryption", "encryption"), ("Firewall on", "firewall"), ("Secure Boot", "secureboot"), ("TPM present", "tpm"), ("Antivirus active", "antivirus") })
            {
                var c = await Facet(facet);
                long V(string k) => c.FirstOrDefault(x => x.Key == k)?.Count ?? 0;
                posture.Add(new Posture(key, V("yes"), V("no"), V("unknown")) { Facet = facet });
            }
            kpi["offline7"] = await Scalar($"SELECT count(*) {AssetFacets.From} WHERE a.status = 'active' AND {AssetFacets.OfflineDays} >= 7");
            // Build 170: devices offline more than 15, 30, 60 and 90 days (no agent check-in, scan or inventory), cumulative like offline7.
            foreach (var days in OfflineThresholds.Skip(1))
                kpi[$"offline{days}"] = await Scalar($"SELECT count(*) {AssetFacets.From} WHERE a.status = 'active' AND {AssetFacets.OfflineDays} >= {days}");

            var trend = new List<DayPoint>();
            await using (var cmd = f.Apply(new NpgsqlCommand("""
                SELECT d::date, (SELECT count(*) FROM zentriq.assets a WHERE a.first_seen_at::date = d::date),
                       (SELECT count(*) FROM zentriq.assets a WHERE a.first_seen_at < d::date + 1 AND (a.status = 'active' OR a.retired_at >= d::date + 1))
                  FROM generate_series(current_date - 29, current_date, interval '1 day') d ORDER BY 1
                """, conn)))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) trend.Add(new DayPoint(DateOnly.FromDateTime(r.GetDateTime(0)), r.GetInt64(1), r.GetInt64(2)));

            return Results.Ok(new
            {
                kpi, byCategory, byOs, byInventory, byCriticality, byType, byManufacturer, coverage, agentHealth, ram, topSoftware, scanResults, posture, trend,
                seen = facets["seen"], byDepartment = facets["department"], byLocation = facets["location"], cores = facets["cores"], cpu = facets["cpu"], disk = facets["disk"], free = facets["free"],
                offline = OfflineThresholds.Select(days => new { days, count = kpi[$"offline{days}"] }).ToArray(),
                generatedAt = DateTimeOffset.UtcNow,
            });
        }).WithTags("Dashboards").RequireModule(Modules.Dashboards).RequireAuthorization(Permissions.AssetsView);
    }
}
