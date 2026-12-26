using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Application.Discovery;
using Zentriq.Domain;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Discovery;
using Zentriq.Infrastructure.Jobs;

namespace Zentriq.Api.Endpoints;

public static class DiscoveryEndpoints
{
    public sealed record DeleteScansBody(Guid[]? Ids, int? OlderThanDays);
    public sealed record JobEventDto(DateTimeOffset OccurredAt, string Level, string Message);
    public sealed record ProfileBody(string Name, string? Description, ScanRequest Config, bool Shared, bool? Enabled = null, DiscoverySchedule? Schedule = null);
    public sealed record PortProfileBody(string Name, string? Description, string? TcpPorts, string[]? UdpProbes, bool? Icmp, bool? IsDefault);
    public sealed record NetworkBody(string Name, string Targets, string? Exclusions, Guid? LocationId, int? Vlan, string? Segment, string? Description);

    public static readonly JsonSerializerOptions JsonOpts = ScanFactory.JsonOpts;

    public static void MapDiscoveryEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/discovery").WithTags("Discovery").RequireModule(Modules.Discovery);

        g.MapGet("/safeguards", async (ZentriqDbContext db, CancellationToken ct) => Results.Ok(await ScanFactory.LoadSafeguardsAsync(db, ct)))
            .RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/scans/validate", async (ScanRequest body, ZentriqDbContext db, JobQueue jobs, CancellationToken ct) =>
        {
            var sg = await ScanFactory.LoadSafeguardsAsync(db, ct);
            var r = await ScanFactory.CreateAsync(body, null, null, db, jobs, ct, validateOnly: true);
            return Results.Ok(new { valid = r.Ok, errors = r.Errors, totalAddresses = r.Total, confirmAbove = sg.ConfirmAbove });
        }).RequireAuthorization(Permissions.ScansRun);

        // Ad hoc scan: no profile or schedule required.
        g.MapPost("/scans", async (ScanRequest body, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct) =>
        {
            var (scan, error) = await CreateScanAsync(body, null, db, jobs, rc, ct);
            return error ?? Results.Accepted($"/api/v1/discovery/scans/{scan!.Id}", ScanDto(scan, null, null));
        }).RequireAuthorization(Permissions.ScansRun);

        g.MapGet("/scans", async (ZentriqDbContext db, string? status, int? page, int? pageSize, CancellationToken ct) =>
        {
            var (p, ps) = Paging.Normalize(page, pageSize);
            var q = db.DiscoveryScans.AsNoTracking().AsQueryable();
            if (status == "active") q = q.Where(s => s.Status == "queued" || s.Status == "running" || s.Status == "cancelling");
            else if (!string.IsNullOrEmpty(status) && status != "all") q = q.Where(s => s.Status == status);
            var total = await q.CountAsync(ct);
            var scans = await q.OrderByDescending(s => s.CreatedAt).Skip((p - 1) * ps).Take(ps).ToListAsync(ct);
            var ids = scans.Select(s => s.Id).ToList();
            var counts = await db.ScanResults.AsNoTracking().Where(r => ids.Contains(r.ScanId))
                .GroupBy(r => new { r.ScanId, r.Status }).Select(x => new { x.Key.ScanId, x.Key.Status, n = x.Count() }).ToListAsync(ct);
            var reach = await ReachCountsAsync(db, ids, ct);
            var items = scans.Select(s => ScanDto(s, counts.Where(c => c.ScanId == s.Id).ToDictionary(c => c.Status, c => c.n), reach.GetValueOrDefault(s.Id))).ToList();
            return Results.Ok(new PagedResult<object>(items, total, p, ps));
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/scans/{id:guid}", async (Guid id, ZentriqDbContext db, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var s = await db.DiscoveryScans.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            var counts = await db.ScanResults.AsNoTracking().Where(r => r.ScanId == id).GroupBy(r => r.Status)
                .Select(x => new { x.Key, n = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.n, ct);
            var reach = (await ReachCountsAsync(db, [id], ct)).GetValueOrDefault(id);
            var events = s.JobId is null ? new List<JobEventDto>() : await db.JobEvents.AsNoTracking().Where(e => e.JobId == s.JobId)
                .OrderBy(e => e.Id).Take(500).Select(e => new JobEventDto(e.OccurredAt, e.Level, e.Message)).ToListAsync(ct);
            // Discovery summary: evidence by method and the services seen most often.
            var methods = new Dictionary<string, int>();
            var services = new List<object>();
            await using (var cmd = ds.CreateCommand("SELECT m, count(*)::int FROM zentriq.scan_results, unnest(methods) m WHERE scan_id = @id GROUP BY m ORDER BY 2 DESC"))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) methods[r.GetString(0)] = r.GetInt32(1);
            }
            await using (var cmd = ds.CreateCommand("""
                SELECT e ->> 'name', e ->> 'category', e ->> 'protocol', count(*)::int FROM zentriq.scan_results, jsonb_array_elements(services) e
                 WHERE scan_id = @id GROUP BY 1, 2, 3 ORDER BY 4 DESC, 1 LIMIT 25
                """))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) services.Add(new { name = r.GetString(0), category = r.IsDBNull(1) ? null : r.GetString(1), protocol = r.GetString(2), devices = r.GetInt32(3) });
            }
            return Results.Ok(new { scan = ScanDto(s, counts, reach), config = JsonDocument.Parse(s.Config).RootElement, log = events, methods, services });
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/scans/{id:guid}/results", async (Guid id, NpgsqlDataSource ds, string? status, string? reachability, string? q, int? page, int? pageSize, CancellationToken ct) =>
        {
            var (p, ps) = Paging.Normalize(page, pageSize);
            const string where = """
                WHERE scan_id = @id AND (@st::text IS NULL OR status = @st) AND (@re::text IS NULL OR reachability = @re)
                  AND (@q::text IS NULL OR lower(target) LIKE @q OR lower(coalesce(hostname, '')) LIKE @q OR lower(coalesce(detail, '')) LIKE @q
                       OR lower(coalesce(mac_address::text, '')) LIKE @q OR lower(services::text) LIKE @q)
                """;
            void Bind(NpgsqlCommand c)
            {
                c.Parameters.AddWithValue("id", id);
                c.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = string.IsNullOrEmpty(status) ? DBNull.Value : status });
                c.Parameters.Add(new NpgsqlParameter("re", NpgsqlDbType.Text) { Value = string.IsNullOrEmpty(reachability) ? DBNull.Value : reachability });
                c.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(q) ? DBNull.Value : "%" + q.Trim().ToLowerInvariant() + "%" });
            }
            await using var count = ds.CreateCommand("SELECT count(*)::int FROM zentriq.scan_results " + where);
            Bind(count);
            var total = (int)(await count.ExecuteScalarAsync(ct))!;
            await using var cmd = ds.CreateCommand($"""
                SELECT id, target, host(ip_address), hostname, status, open_ports, detail, asset_id, asset_created, duration_ms, recorded_at, protocol, credential_id,
                       reachability, methods, response_ms, upper(mac_address::text), udp_services, services::text
                  FROM zentriq.scan_results {where}
                 ORDER BY CASE reachability WHEN 'online' THEN 0 WHEN 'partial' THEN 1 WHEN 'filtered' THEN 2 WHEN 'error' THEN 3 WHEN 'offline' THEN 5 WHEN 'unresponsive' THEN 6 ELSE 4 END,
                          ip_address NULLS LAST, id
                 LIMIT @limit OFFSET @offset
                """);
            Bind(cmd);
            cmd.Parameters.AddWithValue("limit", ps);
            cmd.Parameters.AddWithValue("offset", (p - 1) * ps);
            var rows = new List<object>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    rows.Add(new
                    {
                        id = r.GetInt64(0), target = r.GetString(1), ip = r.IsDBNull(2) ? null : r.GetString(2), hostname = r.IsDBNull(3) ? null : r.GetString(3),
                        status = r.GetString(4), openPorts = r.GetFieldValue<int[]>(5), detail = r.IsDBNull(6) ? null : r.GetString(6),
                        assetId = r.IsDBNull(7) ? (Guid?)null : r.GetGuid(7), assetCreated = r.GetBoolean(8), durationMs = r.IsDBNull(9) ? (int?)null : r.GetInt32(9),
                        recordedAt = r.GetFieldValue<DateTimeOffset>(10), protocol = r.IsDBNull(11) ? null : r.GetString(11), credentialId = r.IsDBNull(12) ? (Guid?)null : r.GetGuid(12),
                        reachability = r.IsDBNull(13) ? null : r.GetString(13), methods = r.GetFieldValue<string[]>(14), responseMs = r.IsDBNull(15) ? (int?)null : r.GetInt32(15),
                        mac = r.IsDBNull(16) ? null : r.GetString(16), udpServices = r.GetFieldValue<string[]>(17), services = JsonDocument.Parse(r.GetString(18)).RootElement,
                    });
            return Results.Ok(new PagedResult<object>(rows, total, p, ps));
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/scans/{id:guid}/cancel", async (Guid id, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct) =>
        {
            var s = await db.DiscoveryScans.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            if (s.Status is not ("queued" or "running")) return Results.Problem(statusCode: 409, title: "Only queued or running scans can be cancelled.");
            var jobStatus = s.JobId is null ? null : await jobs.RequestCancelAsync(s.JobId.Value, ct);
            s.Status = jobStatus == "cancelled" ? "cancelled" : "cancelling";
            if (s.Status == "cancelled") { s.FinishedAt = DateTimeOffset.UtcNow; s.Phase = null; }
            await db.SaveChangesAsync(ct);
            await rc.AuditAsync("scan.cancel", s.Name, detail: new { s.Id });
            return Results.Ok(ScanDto(s, null, null));
        }).RequireAuthorization(Permissions.ScansRun);

        // Scan history housekeeping. Running scans must be cancelled first; assets found by a scan are kept.
        g.MapDelete("/scans/{id:guid}", async (Guid id, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
        {
            var s = await db.DiscoveryScans.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            if (s.Status is "queued" or "running" or "cancelling") return Results.Problem(statusCode: 409, title: "Cancel the scan before deleting it.");
            db.DiscoveryScans.Remove(s);
            await db.SaveChangesAsync(ct);
            await rc.AuditAsync("scan.delete", s.Name, detail: new { s.Id, s.Number });
            return Results.NoContent();
        }).RequireAuthorization(Permissions.ScansRun);

        g.MapPost("/scans/delete", async (DeleteScansBody body, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
        {
            var q = db.DiscoveryScans.Where(x => x.Status != "queued" && x.Status != "running" && x.Status != "cancelling");
            if (body.Ids is { Length: > 0 }) q = q.Where(x => body.Ids.Contains(x.Id));
            else if (body.OlderThanDays is int days and > 0) q = q.Where(x => x.CreatedAt < DateTimeOffset.UtcNow.AddDays(-days));
            else return Validation.Problem("ids", "Select scans to delete, or give an age in days.");
            var victims = await q.ToListAsync(ct);
            db.DiscoveryScans.RemoveRange(victims);
            await db.SaveChangesAsync(ct);
            await rc.AuditAsync("scan.delete", $"{victims.Count} scan(s)", detail: new { ids = victims.Select(v => v.Id), body.OlderThanDays });
            return Results.Ok(new { deleted = victims.Count });
        }).RequireAuthorization(Permissions.ScansRun);

        // Re-run a finished scan with the same targets, exclusions, credentials and probes (a new scan; the old one is kept).
        g.MapPost("/scans/{id:guid}/rerun", async (Guid id, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct) =>
        {
            var s = await db.DiscoveryScans.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            if (s.Status is "queued" or "running" or "cancelling") return Results.Problem(statusCode: 409, title: "The scan is still running. Wait for it to finish, or cancel it first.");
            var cfg = JsonSerializer.Deserialize<ScanConfig>(s.Config, JsonOpts)!;
            var req = SameProbes(new ScanRequest(s.Name, cfg.ScanType, cfg.TargetsText, cfg.ExcludeText, cfg.Concurrency, cfg.TimeoutMs, cfg.Ports, cfg.CredentialIds,
                cfg.Directory, cfg.SnmpPublic, cfg.FollowNeighbors), cfg);
            var (scan, error) = await CreateScanAsync(req, s.ProfileId, db, jobs, rc, ct);
            if (error is not null) return error;
            await rc.AuditAsync("scan.rerun", s.Name, detail: new { from = s.Id, scan = scan!.Id });
            return Results.Accepted($"/api/v1/discovery/scans/{scan.Id}", ScanDto(scan, null, null));
        }).RequireAuthorization(Permissions.ScansRun);

        g.MapPost("/scans/{id:guid}/retry", async (Guid id, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct) =>
        {
            var s = await db.DiscoveryScans.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return Results.NotFound();
            var failed = await db.ScanResults.AsNoTracking()
                .Where(r => r.ScanId == id && (r.Status == ScanResultStatus.Unreachable || r.Status == ScanResultStatus.AuthFailed || r.Status == ScanResultStatus.InventoryFailed || r.Status == ScanResultStatus.Cancelled))
                .Select(r => r.Target).ToListAsync(ct);
            if (failed.Count == 0) return Results.Problem(statusCode: 409, title: "There are no failed targets to retry.");
            var cfg = JsonSerializer.Deserialize<ScanConfig>(s.Config, JsonOpts)!;
            var req = SameProbes(new ScanRequest($"{s.Name} (retry)", "list", string.Join('\n', failed), null, cfg.Concurrency, cfg.TimeoutMs, cfg.Ports, cfg.CredentialIds,
                SnmpPublic: cfg.SnmpPublic), cfg);
            var (scan, error) = await CreateScanAsync(req, s.ProfileId, db, jobs, rc, ct);
            return error ?? Results.Accepted($"/api/v1/discovery/scans/{scan!.Id}", ScanDto(scan, null, null));
        }).RequireAuthorization(Permissions.ScansRun);

        MapProfiles(g);
        MapPortProfiles(g);
        MapNetworks(g);

        // The latest evidence per address, across all scans.
        g.MapGet("/addresses", async (NpgsqlDataSource ds, string? reachability, string? q, int? page, int? pageSize, CancellationToken ct) =>
        {
            var (p, ps) = Paging.Normalize(page, pageSize);
            const string where = """
                WHERE (@re::text IS NULL OR d.reachability = @re)
                  AND (@q::text IS NULL OR host(d.ip) LIKE @q OR lower(coalesce(d.hostname, '')) LIKE @q OR lower(coalesce(d.mac_address::text, '')) LIKE @q
                       OR lower(d.services::text) LIKE @q OR (@net::text IS NOT NULL AND d.ip <<= @net::cidr))
                """;
            System.Net.IPNetwork? net = q is not null && System.Net.IPNetwork.TryParse(q.Trim(), out var n) ? n : null;
            void Bind(NpgsqlCommand c)
            {
                c.Parameters.Add(new NpgsqlParameter("re", NpgsqlDbType.Text) { Value = string.IsNullOrEmpty(reachability) ? DBNull.Value : reachability });
                c.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(q) ? DBNull.Value : "%" + q.Trim().ToLowerInvariant() + "%" });
                c.Parameters.Add(new NpgsqlParameter("net", NpgsqlDbType.Text) { Value = net is { } x ? x.ToString() : DBNull.Value });
            }
            await using var count = ds.CreateCommand("SELECT count(*)::int FROM zentriq.discovered_addresses d " + where);
            Bind(count);
            var total = (int)(await count.ExecuteScalarAsync(ct))!;
            var counts = new Dictionary<string, int>();
            await using (var c = ds.CreateCommand("SELECT reachability, count(*)::int FROM zentriq.discovered_addresses GROUP BY 1"))
            await using (var r = await c.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) counts[r.GetString(0)] = r.GetInt32(1);
            await using var cmd = ds.CreateCommand($"""
                SELECT host(d.ip), d.asset_id, coalesce(a.hostname, d.hostname), upper(d.mac_address::text), d.reachability, d.methods, d.open_ports, d.udp_services,
                       d.services::text, d.response_ms, d.first_seen_at, d.last_seen_at, d.last_checked_at, d.last_scan_id, d.times_seen, a.device_type
                  FROM zentriq.discovered_addresses d LEFT JOIN zentriq.assets a ON a.id = d.asset_id
                  {where}
                 ORDER BY d.ip LIMIT @limit OFFSET @offset
                """);
            Bind(cmd);
            cmd.Parameters.AddWithValue("limit", ps);
            cmd.Parameters.AddWithValue("offset", (p - 1) * ps);
            var rows = new List<object>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    rows.Add(new
                    {
                        id = r.GetString(0), ip = r.GetString(0), assetId = r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), hostname = r.IsDBNull(2) ? null : r.GetString(2),
                        mac = r.IsDBNull(3) ? null : r.GetString(3), reachability = r.GetString(4), methods = r.GetFieldValue<string[]>(5), openPorts = r.GetFieldValue<int[]>(6),
                        udpServices = r.GetFieldValue<string[]>(7), services = JsonDocument.Parse(r.GetString(8)).RootElement, responseMs = r.IsDBNull(9) ? (int?)null : r.GetInt32(9),
                        firstSeenAt = r.IsDBNull(10) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(10), lastSeenAt = r.IsDBNull(11) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(11),
                        lastCheckedAt = r.GetFieldValue<DateTimeOffset>(12), lastScanId = r.IsDBNull(13) ? (Guid?)null : r.GetGuid(13), timesSeen = r.GetInt32(14),
                        deviceType = r.IsDBNull(15) ? null : r.GetString(15),
                    });
            return Results.Ok(new { items = rows, total, page = p, pageSize = ps, counts });
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/service-catalog", () => Results.Ok(new { tcp = ServiceCatalog.Tcp, udp = ServiceCatalog.Udp }))
            .RequireAuthorization(Permissions.AssetsView);
    }

    /// <summary>A re-run or retry probes exactly as the original scan did (same ports and UDP probes, even if its port
    /// profile was changed since); scans from before build 173 keep their earlier behaviour.</summary>
    private static ScanRequest SameProbes(ScanRequest req, ScanConfig cfg) =>
        req with { Ports = cfg.Ports.Length > 0 ? cfg.Ports : ScanFactory.LegacyDefaultPorts, UdpProbes = cfg.UdpProbes, Icmp = cfg.Icmp, Retries = cfg.Retries };

    private static async Task<Dictionary<Guid, Dictionary<string, int>>> ReachCountsAsync(ZentriqDbContext db, List<Guid> ids, CancellationToken ct)
    {
        var map = new Dictionary<Guid, Dictionary<string, int>>();
        if (ids.Count == 0) return map;
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        var opened = false;
        if (conn.State != System.Data.ConnectionState.Open) { await db.Database.OpenConnectionAsync(ct); opened = true; }
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT scan_id, reachability, count(*)::int FROM zentriq.scan_results WHERE scan_id = ANY(@ids) AND reachability IS NOT NULL GROUP BY 1, 2", conn);
            cmd.Parameters.AddWithValue("ids", ids.ToArray());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var id = r.GetGuid(0);
                if (!map.TryGetValue(id, out var d)) map[id] = d = new();
                d[r.GetString(1)] = r.GetInt32(2);
            }
        }
        finally { if (opened) await db.Database.CloseConnectionAsync(); }
        return map;
    }

    // ---- saved scan profiles and schedules -------------------------------------------------------------------------

    private static object ProfileDto(DiscoveryProfile p)
    {
        var schedule = p.Schedule is null ? null : JsonSerializer.Deserialize<DiscoverySchedule>(p.Schedule, JsonOpts);
        return new
        {
            p.Id, p.Name, p.Description, p.ScanType, config = JsonDocument.Parse(p.Config).RootElement, p.Enabled, p.Shared, p.OwnerId,
            schedule, scheduleText = schedule?.Describe(), p.NextRunAt, p.LastRunAt, p.LastScanId, p.UpdatedAt,
        };
    }

    private static void MapProfiles(RouteGroupBuilder g)
    {
        g.MapGet("/profiles", async (ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
        {
            var uid = rc.UserId;
            var list = await db.DiscoveryProfiles.AsNoTracking().Where(p => p.Shared || p.OwnerId == uid).OrderBy(p => p.Name).ToListAsync(ct);
            return Results.Ok(list.Select(ProfileDto));
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/profiles", async (ProfileBody body, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct) =>
        {
            var problem = await ValidateProfileAsync(body, db, jobs, ct);
            if (problem is not null) return problem;
            var now = DateTimeOffset.UtcNow;
            var p = new DiscoveryProfile
            {
                Id = Guid.NewGuid(), Name = body.Name.Trim(), Description = body.Description?.Trim() ?? "", ScanType = body.Config.ScanType,
                Config = JsonSerializer.Serialize(body.Config with { Name = null }, JsonOpts), OwnerId = rc.UserId, Shared = body.Shared, Enabled = body.Enabled ?? true,
                Schedule = body.Schedule is null ? null : JsonSerializer.Serialize(body.Schedule, JsonOpts), NextRunAt = body.Schedule?.Next(now), CreatedAt = now, UpdatedAt = now,
            };
            db.DiscoveryProfiles.Add(p);
            await db.SaveChangesAsync(ct);
            await rc.AuditAsync("scan_profile.create", p.Name, detail: new { p.Id, schedule = body.Schedule?.Describe() });
            return Results.Created($"/api/v1/discovery/profiles/{p.Id}", ProfileDto(p));
        }).RequireAuthorization(Permissions.ScansProfiles);

        g.MapPut("/profiles/{id:guid}", async (Guid id, ProfileBody body, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct) =>
        {
            var p = await db.DiscoveryProfiles.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null || (!p.Shared && p.OwnerId != rc.UserId)) return Results.NotFound();
            var problem = await ValidateProfileAsync(body, db, jobs, ct);
            if (problem is not null) return problem;
            var now = DateTimeOffset.UtcNow;
            p.Name = body.Name.Trim();
            p.Description = body.Description?.Trim() ?? "";
            p.ScanType = body.Config.ScanType;
            p.Config = JsonSerializer.Serialize(body.Config with { Name = null }, JsonOpts);
            p.Shared = body.Shared;
            p.Enabled = body.Enabled ?? p.Enabled;
            p.Schedule = body.Schedule is null ? null : JsonSerializer.Serialize(body.Schedule, JsonOpts);
            p.NextRunAt = p.Enabled ? body.Schedule?.Next(now) : null;
            p.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            await rc.AuditAsync("scan_profile.update", p.Name, detail: new { p.Id, p.Enabled, schedule = body.Schedule?.Describe() });
            return Results.Ok(ProfileDto(p));
        }).RequireAuthorization(Permissions.ScansProfiles);

        g.MapDelete("/profiles/{id:guid}", async (Guid id, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
        {
            var p = await db.DiscoveryProfiles.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null || (!p.Shared && p.OwnerId != rc.UserId)) return Results.NotFound();
            db.DiscoveryProfiles.Remove(p);
            await db.SaveChangesAsync(ct);
            await rc.AuditAsync("scan_profile.delete", p.Name, detail: new { p.Id });
            return Results.NoContent();
        }).RequireAuthorization(Permissions.ScansProfiles);

        g.MapPost("/profiles/{id:guid}/run", async (Guid id, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct) =>
        {
            var p = await db.DiscoveryProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (!p.Enabled) return Results.Problem(statusCode: 409, title: "This profile is disabled.");
            var req = JsonSerializer.Deserialize<ScanRequest>(p.Config, JsonOpts)! with { Name = p.Name };
            var (scan, error) = await CreateScanAsync(req, p.Id, db, jobs, rc, ct);
            if (error is not null) return error;
            await db.DiscoveryProfiles.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastScanId, (Guid?)scan!.Id).SetProperty(x => x.LastRunAt, (DateTimeOffset?)DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/v1/discovery/scans/{scan!.Id}", ScanDto(scan, null, null));
        }).RequireAuthorization(Permissions.ScansRun);
    }

    private static async Task<IResult?> ValidateProfileAsync(ProfileBody body, ZentriqDbContext db, JobQueue jobs, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Name) || body.Name.Length > 120) return Validation.Problem("name", "Profile name is required (max 120 characters).");
        if (body.Schedule is { } sch && sch.Validate() is { Count: > 0 } se) return Results.ValidationProblem(new Dictionary<string, string[]> { ["schedule"] = se.ToArray() });
        var r = await ScanFactory.CreateAsync(body.Config, null, null, db, jobs, ct, validateOnly: true);
        return r.Ok ? null : Results.ValidationProblem(new Dictionary<string, string[]> { [r.Field ?? "config"] = r.Errors.ToArray() });
    }

    // ---- port profiles ---------------------------------------------------------------------------------------------

    private static void MapPortProfiles(RouteGroupBuilder g)
    {
        g.MapGet("/port-profiles", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            return Results.Ok(await ScanFactory.PortProfilesAsync(conn, ct));
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/port-profiles", async (PortProfileBody body, NpgsqlDataSource ds, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
            await SavePortProfileAsync(null, body, ds, db, rc, ct)).RequireAuthorization(Permissions.ScansProfiles);

        g.MapPut("/port-profiles/{id:guid}", async (Guid id, PortProfileBody body, NpgsqlDataSource ds, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
            await SavePortProfileAsync(id, body, ds, db, rc, ct)).RequireAuthorization(Permissions.ScansProfiles);

        g.MapDelete("/port-profiles/{id:guid}", async (Guid id, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var existing = (await ScanFactory.PortProfilesAsync(conn, ct, id)).FirstOrDefault();
            if (existing is null) return Results.NotFound();
            if (existing.Builtin) return Results.Problem(statusCode: 409, title: "Built-in port profiles cannot be deleted. Make a copy to change it.");
            if (existing.IsDefault) return Results.Problem(statusCode: 409, title: "This is the default port profile. Make another profile the default first.");
            await using var cmd = new NpgsqlCommand("DELETE FROM zentriq.discovery_port_profiles WHERE id = @id", conn);
            cmd.Parameters.AddWithValue("id", id);
            await cmd.ExecuteNonQueryAsync(ct);
            await rc.AuditAsync("port_profile.delete", existing.Name, detail: new { id });
            return Results.NoContent();
        }).RequireAuthorization(Permissions.ScansProfiles);
    }

    private static async Task<IResult> SavePortProfileAsync(Guid? id, PortProfileBody body, NpgsqlDataSource ds, ZentriqDbContext db, RequestContext rc, CancellationToken ct)
    {
        var sg = await ScanFactory.LoadSafeguardsAsync(db, ct);
        if (string.IsNullOrWhiteSpace(body.Name) || body.Name.Trim().Length > 120) return Validation.Problem("name", "Name is required (max 120 characters).");
        var (ports, errors) = ServiceCatalog.ParsePorts(body.TcpPorts, sg.MaxProfilePorts);
        if (errors.Count > 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["tcpPorts"] = errors.ToArray() });
        var udp = (body.UdpProbes ?? []).Distinct().ToArray();
        if (udp.Any(u => !ServiceCatalog.UdpProbeNames.Contains(u))) return Validation.Problem("udpProbes", "Unknown UDP probe. Choose from: " + string.Join(", ", ServiceCatalog.UdpProbeNames) + ".");
        var icmp = body.Icmp ?? true;
        if (ports.Length == 0 && udp.Length == 0 && !icmp) return Validation.Problem("tcpPorts", "Choose at least one TCP port, UDP probe or ping.");
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (id is { } existingId)
        {
            var existing = (await ScanFactory.PortProfilesAsync(conn, ct, existingId)).FirstOrDefault();
            if (existing is null) return Results.NotFound();
            if (existing.Builtin)
            {
                // Built-in profiles keep their ports; only which profile is the default can change.
                if (body.IsDefault == true) await SetDefaultAsync(conn, tx, existingId, ct);
                await tx.CommitAsync(ct);
                return Results.Ok((await ScanFactory.PortProfilesAsync(conn, ct, existingId)).First());
            }
        }
        if (body.IsDefault == true) await using (var clear = new NpgsqlCommand("UPDATE zentriq.discovery_port_profiles SET is_default = false WHERE is_default", conn, tx)) await clear.ExecuteNonQueryAsync(ct);
        await using var cmd = new NpgsqlCommand(id is null
            ? """
              INSERT INTO zentriq.discovery_port_profiles (name, description, tcp_ports, udp_probes, icmp, is_default, created_by)
              VALUES (@n, @d, @t, @u, @i, @def, @by) RETURNING id
              """
            : """
              UPDATE zentriq.discovery_port_profiles SET name = @n, description = @d, tcp_ports = @t, udp_probes = @u, icmp = @i,
                     is_default = is_default OR @def, updated_at = now() WHERE id = @id AND NOT builtin RETURNING id
              """, conn, tx);
        cmd.Parameters.AddWithValue("n", body.Name.Trim());
        cmd.Parameters.AddWithValue("d", (body.Description ?? "").Trim());
        cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = ports });
        cmd.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = udp });
        cmd.Parameters.AddWithValue("i", icmp);
        cmd.Parameters.AddWithValue("def", body.IsDefault == true);
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)rc.UserId ?? DBNull.Value });
        if (id is not null) cmd.Parameters.AddWithValue("id", id.Value);
        Guid saved;
        try { saved = (Guid)(await cmd.ExecuteScalarAsync(ct))!; }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Validation.Problem("name", "A port profile with this name already exists.");
        }
        await tx.CommitAsync(ct);
        await rc.AuditAsync(id is null ? "port_profile.create" : "port_profile.update", body.Name.Trim(), detail: new { id = saved, tcp = ports.Length, udp, icmp, isDefault = body.IsDefault });
        var result = (await ScanFactory.PortProfilesAsync(conn, ct, saved)).First();
        return id is null ? Results.Created($"/api/v1/discovery/port-profiles/{saved}", result) : Results.Ok(result);
    }

    private static async Task SetDefaultAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            UPDATE zentriq.discovery_port_profiles SET is_default = false WHERE is_default AND id <> @id;
            UPDATE zentriq.discovery_port_profiles SET is_default = true WHERE id = @id;
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- saved network ranges --------------------------------------------------------------------------------------

    private static void MapNetworks(RouteGroupBuilder g)
    {
        g.MapGet("/networks", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT n.id, n.name, n.targets, n.exclusions, n.location_id, l.name, n.vlan, n.segment, n.description, n.updated_at
                  FROM zentriq.discovery_networks n LEFT JOIN zentriq.locations l ON l.id = n.location_id
                 ORDER BY l.name NULLS LAST, n.name
                """);
            var list = new List<object>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                list.Add(new
                {
                    id = r.GetGuid(0), name = r.GetString(1), targets = r.GetString(2), exclusions = r.GetString(3), locationId = r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4),
                    location = r.IsDBNull(5) ? null : r.GetString(5), vlan = r.IsDBNull(6) ? (int?)null : r.GetInt32(6), segment = r.IsDBNull(7) ? null : r.GetString(7),
                    description = r.GetString(8), updatedAt = r.GetFieldValue<DateTimeOffset>(9),
                });
            return Results.Ok(list);
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/networks", async (NetworkBody body, NpgsqlDataSource ds, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
            await SaveNetworkAsync(null, body, ds, db, rc, ct)).RequireAuthorization(Permissions.ScansProfiles);
        g.MapPut("/networks/{id:guid}", async (Guid id, NetworkBody body, NpgsqlDataSource ds, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
            await SaveNetworkAsync(id, body, ds, db, rc, ct)).RequireAuthorization(Permissions.ScansProfiles);
        g.MapDelete("/networks/{id:guid}", async (Guid id, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("DELETE FROM zentriq.discovery_networks WHERE id = @id RETURNING name");
            cmd.Parameters.AddWithValue("id", id);
            if (await cmd.ExecuteScalarAsync(ct) is not string name) return Results.NotFound();
            await rc.AuditAsync("discovery_network.delete", name, detail: new { id });
            return Results.NoContent();
        }).RequireAuthorization(Permissions.ScansProfiles);
    }

    private static async Task<IResult> SaveNetworkAsync(Guid? id, NetworkBody body, NpgsqlDataSource ds, ZentriqDbContext db, RequestContext rc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Name) || body.Name.Trim().Length > 120) return Validation.Problem("name", "Name is required (max 120 characters).");
        if (body.Vlan is { } v && v is < 1 or > 4094) return Validation.Problem("vlan", "VLAN is a number from 1 to 4094.");
        if (body.Segment is { Length: > 120 }) return Validation.Problem("segment", "Segment is at most 120 characters.");
        // Same checks as a scan: inside the approved scopes, within the limits.
        var sg = await ScanFactory.LoadSafeguardsAsync(db, ct);
        var parsed = TargetParser.Parse(body.Targets, body.Exclusions, sg.Safeguards);
        if (!parsed.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["targets"] = parsed.Errors.ToArray() });
        await using var cmd = ds.CreateCommand(id is null
            ? """
              INSERT INTO zentriq.discovery_networks (name, targets, exclusions, location_id, vlan, segment, description, created_by)
              VALUES (@n, @t, @e, @l, @v, @s, @d, @by) RETURNING id
              """
            : """
              UPDATE zentriq.discovery_networks SET name = @n, targets = @t, exclusions = @e, location_id = @l, vlan = @v, segment = @s, description = @d, updated_at = now()
               WHERE id = @id RETURNING id
              """);
        cmd.Parameters.AddWithValue("n", body.Name.Trim());
        cmd.Parameters.AddWithValue("t", body.Targets.Trim());
        cmd.Parameters.AddWithValue("e", (body.Exclusions ?? "").Trim());
        cmd.Parameters.Add(new NpgsqlParameter("l", NpgsqlDbType.Uuid) { Value = (object?)body.LocationId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Integer) { Value = (object?)body.Vlan ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(body.Segment) ? DBNull.Value : body.Segment.Trim() });
        cmd.Parameters.AddWithValue("d", (body.Description ?? "").Trim());
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)rc.UserId ?? DBNull.Value });
        if (id is not null) cmd.Parameters.AddWithValue("id", id.Value);
        object? saved;
        try { saved = await cmd.ExecuteScalarAsync(ct); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation) { return Validation.Problem("name", "A network range with this name already exists."); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Validation.Problem("locationId", "The location no longer exists."); }
        if (saved is not Guid sid) return Results.NotFound();
        await rc.AuditAsync(id is null ? "discovery_network.create" : "discovery_network.update", body.Name.Trim(), detail: new { id = sid, addresses = parsed.TotalAddresses, body.Vlan, body.Segment });
        return id is null ? Results.Created($"/api/v1/discovery/networks/{sid}", new { id = sid }) : Results.Ok(new { id = sid });
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    internal static async Task<(DiscoveryScan? Scan, IResult? Error)> CreateScanAsync(ScanRequest body, Guid? profileId, ZentriqDbContext db, JobQueue jobs, RequestContext rc, CancellationToken ct)
    {
        var r = await ScanFactory.CreateAsync(body, profileId, rc.UserId, db, jobs, ct);
        if (r.Scan is null)
        {
            await rc.AuditAsync("scan.create", body.Name, "Failure", new { errors = r.Errors });
            return (null, r.Errors.Count == 1 && r.Field is not "targetsText"
                ? Validation.Problem(r.Field ?? "scan", r.Errors[0])
                : Results.ValidationProblem(new Dictionary<string, string[]> { [r.Field ?? "scan"] = r.Errors.ToArray() }));
        }
        var cfg = JsonSerializer.Deserialize<ScanConfig>(r.Scan.Config, JsonOpts)!;
        await rc.AuditAsync("scan.create", r.Scan.Name, detail: new { r.Scan.Id, r.Scan.ScanType, targets = r.Scan.TotalTargets, profileId, credentials = cfg.CredentialIds?.Length ?? 0,
            portProfile = cfg.PortProfileName, tcpPorts = cfg.Ports.Length, udp = cfg.UdpProbes, networks = cfg.NetworkIds?.Length ?? 0 });
        return (r.Scan, null);
    }

    private static object ScanDto(DiscoveryScan s, Dictionary<string, int>? counts, Dictionary<string, int>? reach) => new
    {
        s.Id, s.Number, s.Name, s.ScanType, s.ProfileId, s.Status, s.TotalTargets, s.Processed, s.AssetsCreated, s.AssetsUpdated,
        s.JobId, s.CreatedAt, s.StartedAt, s.FinishedAt, s.Error, s.Phase, counts = counts ?? new Dictionary<string, int>(), reachability = reach ?? new Dictionary<string, int>(),
        discovered = reach is null ? 0 : reach.Where(k => Reachability.IsPresent(k.Key)).Sum(k => k.Value),
        errors = (reach?.GetValueOrDefault(Reachability.Error) ?? 0) + (counts?.GetValueOrDefault(ScanResultStatus.InventoryFailed) ?? 0) + (counts?.GetValueOrDefault(ScanResultStatus.AuthFailed) ?? 0),
    };
}
