using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Inventory.Ai;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// AI Tools (build 176): AI applications, local model runtimes, agent frameworks, orchestration platforms and agent
/// runtimes found on devices, with status flags, evidence, confidence and history; the signature catalogue.
/// </summary>
public static class AiEndpoints
{
    public sealed record EnabledBody(bool Enabled);

    /// <summary>The filters every list shares (alias d = ai_detections, a = assets).</summary>
    private const string Filter = """
        a.status = 'active'
        AND (@loc::text IS NULL OR (@loc = 'none' AND a.location_id IS NULL) OR a.location_id::text = @loc)
        AND (@dep::text IS NULL OR (@dep = 'none' AND a.department_id IS NULL) OR a.department_id::text = @dep)
        AND (@type::text IS NULL OR a.device_type = @type)
        AND (@os::text IS NULL OR a.os_family = @os)
        AND (@cat::text IS NULL OR d.category = @cat)
        AND (@vendor::text IS NULL OR d.vendor = @vendor)
        AND (@q::text IS NULL OR d.name ILIKE @q OR a.hostname ILIKE @q)
        AND (@st::text IS NULL
             OR (@st = 'installed' AND d.installed) OR (@st = 'installed_only' AND d.installed AND NOT d.running AND NOT d.execution_observed)
             OR (@st = 'running' AND (d.running OR d.execution_observed)) OR (@st = 'service_registered' AND d.service_registered)
             OR (@st = 'network_reachable' AND d.network_reachable) OR (@st = 'execution_observed' AND d.execution_observed)
             OR (@st = 'agent_instance' AND d.agent_instance))
        AND (@sdk OR d.category <> 'ai_sdk')
        """;

    /// <summary>A detection as JSON (alias d).</summary>
    private const string DetectionJson = """
        jsonb_build_object('id', d.id, 'assetId', d.asset_id, 'key', d.signature_key, 'source', d.source, 'name', d.name, 'vendor', d.vendor, 'category', d.category,
          'version', d.version, 'status', d.status, 'installed', d.installed, 'running', d.running, 'serviceRegistered', d.service_registered,
          'networkReachable', d.network_reachable, 'executionObserved', d.execution_observed, 'agentInstance', d.agent_instance, 'confidence', d.confidence,
          'models', d.models, 'endpoints', d.endpoints, 'signatureVersion', d.signature_version, 'firstSeen', d.first_seen, 'lastSeen', d.last_seen, 'lastChanged', d.last_changed)
        """;

    private static void Bind(NpgsqlCommand cmd, HttpRequest req)
    {
        string? Q(string n) => req.Query[n].ToString() is { Length: > 0 } v ? v.Trim() : null;
        cmd.Parameters.Add(new NpgsqlParameter("loc", NpgsqlDbType.Text) { Value = (object?)Q("location") ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("dep", NpgsqlDbType.Text) { Value = (object?)Q("department") ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("type", NpgsqlDbType.Text) { Value = (object?)Q("deviceType") ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("os", NpgsqlDbType.Text) { Value = Q("os") is "windows" or "linux" or "macos" ? Q("os")! : DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("cat", NpgsqlDbType.Text) { Value = (object?)Q("category") ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("vendor", NpgsqlDbType.Text) { Value = (object?)Q("vendor") ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = Q("q") is { } q ? "%" + q.Replace("%", "").Replace("_", "\\_") + "%" : DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)Q("status") ?? DBNull.Value });
        // AI SDKs (client libraries) are listed only when asked for: they are not AI tools on their own.
        cmd.Parameters.AddWithValue("sdk", Q("category") == "ai_sdk" || Q("sdk") == "true");
    }

    private static async Task<IResult> Json(NpgsqlCommand cmd, CancellationToken ct)
    {
        cmd.CommandTimeout = 60;
        return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "null", "application/json");
    }

    public static void MapAiEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/ai").WithTags("AI Tools").RequireModule(Modules.Inventory);

        g.MapGet("/summary", async (HttpRequest req, NpgsqlDataSource ds, DeviceQuery device, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($$"""
                WITH d AS (SELECT d.*, a.hostname FROM zentriq.ai_detections d JOIN zentriq.assets a ON a.id = d.asset_id WHERE {{Filter}})
                SELECT jsonb_build_object(
                  'applications', (SELECT count(DISTINCT signature_key) FROM d WHERE category <> 'ai_sdk'),
                  'endpoints', (SELECT count(DISTINCT asset_id) FROM d WHERE category <> 'ai_sdk'),
                  'detections', (SELECT count(*) FROM d),
                  'runtimes', (SELECT count(*) FROM d WHERE category = 'local_llm_runtime'),
                  'runtimesRunning', (SELECT count(*) FROM d WHERE category = 'local_llm_runtime' AND (running OR execution_observed)),
                  'frameworks', (SELECT count(*) FROM d WHERE category = 'agent_framework'),
                  'frameworksInUse', (SELECT count(*) FROM d WHERE category = 'agent_framework' AND execution_observed),
                  'services', (SELECT count(*) FROM d WHERE service_registered OR network_reachable OR (category IN ('local_llm_runtime','orchestration','agent_runtime') AND cardinality(endpoints) > 0)),
                  'servicesRunning', (SELECT count(*) FROM d WHERE (running OR execution_observed) AND (service_registered OR network_reachable OR cardinality(endpoints) > 0)),
                  'running', (SELECT count(*) FROM d WHERE running OR execution_observed),
                  'agentInstances', (SELECT count(*) FROM d WHERE agent_instance),
                  'newLast7Days', (SELECT count(*) FROM d WHERE first_seen > now() - interval '7 days'),
                  'averageConfidence', (SELECT round(avg(confidence)) FROM d),
                  'lastDetection', (SELECT max(last_seen) FROM d),
                  'models', (SELECT count(DISTINCT m) FROM d, unnest(models) AS m),
                  'byCategory', (SELECT COALESCE(jsonb_object_agg(category, n), '{}') FROM (SELECT category, count(*) n FROM d GROUP BY category) x),
                  'byStatus', (SELECT COALESCE(jsonb_object_agg(status, n), '{}') FROM (SELECT status, count(*) n FROM d GROUP BY status) x),
                  'byOs', (SELECT COALESCE(jsonb_object_agg(COALESCE(os, 'unknown'), n), '{}') FROM (SELECT a.os_family os, count(DISTINCT d.asset_id) n FROM d JOIN zentriq.assets a ON a.id = d.asset_id GROUP BY a.os_family) x),
                  'vendors', (SELECT COALESCE(jsonb_agg(DISTINCT vendor ORDER BY vendor), '[]') FROM d WHERE vendor IS NOT NULL),
                  'catalogVersion', @cv,
                  'signatures', @sc)
                """);
            device.Filter.Apply(cmd);
            Bind(cmd, req);
            var catalog = await AiStore.CatalogAsync(ds, ct);
            cmd.Parameters.AddWithValue("cv", catalog.CatalogVersion);
            cmd.Parameters.AddWithValue("sc", catalog.Signatures.Count);
            return await Json(cmd, ct);
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/detections", async (HttpRequest req, NpgsqlDataSource ds, int? page, int? pageSize, DeviceQuery device, CancellationToken ct) =>
        {
            var (p, size) = Paging.Normalize(page, pageSize);
            await using var cmd = ds.CreateCommand($$"""
                WITH d AS (
                  SELECT d.*, a.hostname, host(a.primary_ip) AS ip, a.os_family, a.device_type, loc.name AS location, dep.name AS department
                    FROM zentriq.ai_detections d JOIN zentriq.assets a ON a.id = d.asset_id
                    LEFT JOIN zentriq.locations loc ON loc.id = a.location_id
                    LEFT JOIN zentriq.departments dep ON dep.id = a.department_id
                   WHERE {{Filter}})
                SELECT jsonb_build_object('total', (SELECT count(*) FROM d), 'page', @p, 'pageSize', @l,
                  'items', COALESCE((SELECT jsonb_agg(x) FROM (
                     SELECT jsonb_build_object('id', id, 'assetId', asset_id, 'device', COALESCE(hostname, ip), 'ip', ip, 'os', os_family, 'deviceType', device_type,
                       'location', location, 'department', department, 'key', signature_key, 'source', source, 'name', name, 'vendor', vendor, 'category', category,
                       'version', version, 'status', status, 'installed', installed, 'running', running, 'serviceRegistered', service_registered,
                       'networkReachable', network_reachable, 'executionObserved', execution_observed, 'agentInstance', agent_instance, 'confidence', confidence,
                       'models', models, 'endpoints', endpoints, 'firstSeen', first_seen, 'lastSeen', last_seen, 'lastChanged', last_changed) AS x
                       FROM d ORDER BY (running OR execution_observed) DESC, last_seen DESC, lower(name) LIMIT @l OFFSET @o) s), '[]'))
                """);
            device.Filter.Apply(cmd);
            Bind(cmd, req);
            cmd.Parameters.AddWithValue("p", p);
            cmd.Parameters.AddWithValue("l", size);
            cmd.Parameters.AddWithValue("o", (p - 1) * size);
            return await Json(cmd, ct);
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/applications", async (HttpRequest req, NpgsqlDataSource ds, DeviceQuery device, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($$"""
                WITH d AS (SELECT d.* FROM zentriq.ai_detections d JOIN zentriq.assets a ON a.id = d.asset_id WHERE {{Filter}})
                SELECT COALESCE(jsonb_agg(x ORDER BY x->>'category', (x->>'devices')::int DESC), '[]') FROM (
                  SELECT jsonb_build_object('key', signature_key, 'name', max(name), 'vendor', max(vendor), 'category', max(category),
                    'devices', count(DISTINCT asset_id), 'installed', count(DISTINCT asset_id) FILTER (WHERE installed),
                    'running', count(DISTINCT asset_id) FILTER (WHERE running OR execution_observed),
                    'executing', count(DISTINCT asset_id) FILTER (WHERE execution_observed), 'network', count(DISTINCT asset_id) FILTER (WHERE network_reachable),
                    'agentInstances', count(*) FILTER (WHERE agent_instance),
                    'versions', COALESCE((array_agg(DISTINCT version) FILTER (WHERE version IS NOT NULL))[1:6], '{}'),
                    'confidence', round(avg(confidence)), 'firstSeen', min(first_seen), 'lastSeen', max(last_seen)) AS x
                    FROM d GROUP BY signature_key) s
                """);
            device.Filter.Apply(cmd);
            Bind(cmd, req);
            return await Json(cmd, ct);
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/detections/{id:long}", async (long id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($$"""
                SELECT jsonb_build_object(
                  'detection', {{DetectionJson}} || jsonb_build_object('device', COALESCE(a.hostname, host(a.primary_ip)), 'os', a.os_family),
                  'evidence', (SELECT COALESCE(jsonb_agg(jsonb_build_object('type', e.type, 'status', e.status, 'detail', e.detail, 'confidence', e.confidence, 'observedAt', e.observed_at) ORDER BY e.confidence DESC, e.id), '[]')
                                 FROM zentriq.ai_detection_evidence e WHERE e.detection_id = d.id),
                  'history', (SELECT COALESCE(jsonb_agg(jsonb_build_object('event', h.event, 'status', h.status, 'version', h.version, 'confidence', h.confidence, 'detail', h.detail, 'at', h.at) ORDER BY h.at DESC), '[]')
                                 FROM (SELECT * FROM zentriq.ai_detection_history h WHERE h.asset_id = d.asset_id AND h.signature_key = d.signature_key AND h.source = d.source ORDER BY h.at DESC LIMIT 50) h))
                  FROM zentriq.ai_detections d JOIN zentriq.assets a ON a.id = d.asset_id WHERE d.id = @id
                """);
            cmd.Parameters.AddWithValue("id", id);
            var json = await cmd.ExecuteScalarAsync(ct) as string;
            return json is null ? Results.NotFound() : Results.Text(json, "application/json");
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/history", async (NpgsqlDataSource ds, int? days, DeviceQuery device, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(jsonb_build_object('assetId', h.asset_id, 'device', COALESCE(a.hostname, host(a.primary_ip)), 'key', h.signature_key, 'name', h.name,
                    'source', h.source, 'event', h.event, 'status', h.status, 'version', h.version, 'confidence', h.confidence, 'detail', h.detail, 'at', h.at) ORDER BY h.at DESC), '[]')
                  FROM (SELECT * FROM zentriq.ai_detection_history WHERE at > now() - make_interval(days => @d) ORDER BY at DESC LIMIT 500) h
                  JOIN zentriq.assets a ON a.id = h.asset_id AND a.status = 'active'
                """);
            cmd.Parameters.AddWithValue("d", Math.Clamp(days ?? 30, 1, 365));
            device.Filter.Apply(cmd);
            return await Json(cmd, ct);
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/packages", async (NpgsqlDataSource ds, string? ecosystem, string? q, DeviceQuery device, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(x), '[]') FROM (
                  SELECT jsonb_build_object('ecosystem', p.ecosystem, 'name', p.name, 'devices', count(DISTINCT p.asset_id),
                    'versions', (array_agg(DISTINCT p.version) FILTER (WHERE p.version IS NOT NULL))[1:5]) AS x
                    FROM zentriq.software_packages p JOIN zentriq.assets a ON a.id = p.asset_id AND a.status = 'active'
                   WHERE (@e::text IS NULL OR p.ecosystem = @e) AND (@q::text IS NULL OR p.name ILIKE @q)
                   GROUP BY p.ecosystem, p.name ORDER BY count(DISTINCT p.asset_id) DESC, p.name LIMIT 500) s
                """);
            cmd.Parameters.Add(new NpgsqlParameter("e", NpgsqlDbType.Text) { Value = ecosystem is "pypi" or "npm" or "appx" or "vscode" ? ecosystem : DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(q) ? DBNull.Value : "%" + q.Trim().Replace("%", "") + "%" });
            device.Filter.Apply(cmd);
            return await Json(cmd, ct);
        }).RequireAuthorization(Permissions.AssetsView);

        // ---- signature catalogue -------------------------------------------------------------------------------
        g.MapGet("/signatures", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var rows = new Dictionary<string, (bool Builtin, bool Enabled, string? Def, DateTimeOffset Updated)>();
            await using (var cmd = ds.CreateCommand("SELECT key, builtin, enabled, definition::text, updated_at FROM zentriq.ai_signatures"))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) rows[r.GetString(0)] = (r.GetBoolean(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetFieldValue<DateTimeOffset>(4));
            var counts = new Dictionary<string, long>();
            await using (var cmd = ds.CreateCommand("SELECT signature_key, count(DISTINCT asset_id) FROM zentriq.ai_detections GROUP BY signature_key"))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) counts[r.GetString(0)] = r.GetInt64(1);
            var builtin = AiCatalog.Builtin.Signatures.Select(s => new
            {
                signature = s, builtin = true, overridden = rows.TryGetValue(s.Key, out var o) && !o.Builtin,
                enabled = !rows.TryGetValue(s.Key, out var b) || b.Enabled, devices = counts.GetValueOrDefault(s.Key),
            });
            var custom = rows.Where(r => !r.Value.Builtin && r.Value.Def is not null).Select(r =>
            {
                AiSignature? sig = null;
                try { sig = AiCatalog.Parse(r.Value.Def!); sig.Key = r.Key; } catch (JsonException) { }
                return new { signature = sig, builtin = false, overridden = false, enabled = r.Value.Enabled, devices = counts.GetValueOrDefault(r.Key), updatedAt = r.Value.Updated };
            });
            return Results.Ok(new { catalogVersion = AiCatalog.Builtin.CatalogVersion, categories = AiCatalog.Categories, ecosystems = AiCatalog.Ecosystems, builtin, custom });
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/signatures/validate", (JsonElement body) =>
        {
            try
            {
                var sig = AiCatalog.Parse(body.GetRawText());
                var errors = AiCatalog.Validate(sig);
                return Results.Ok(new { valid = errors.Count == 0, errors });
            }
            catch (JsonException ex) { return Results.Ok(new { valid = false, errors = new[] { "Not a valid signature: " + ex.Message } }); }
        }).RequireAuthorization(Permissions.ScansProfiles);

        g.MapPost("/signatures", async (JsonElement body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) => await SaveAsync(null, body, ds, rc, ct))
            .RequireAuthorization(Permissions.ScansProfiles);
        g.MapPut("/signatures/{key}", async (string key, JsonElement body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) => await SaveAsync(key, body, ds, rc, ct))
            .RequireAuthorization(Permissions.ScansProfiles);

        g.MapDelete("/signatures/{key}", async (string key, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("DELETE FROM zentriq.ai_signatures WHERE key = @k AND NOT builtin");
            cmd.Parameters.AddWithValue("k", key);
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound();
            AiStore.Invalidate();
            await rc.AuditAsync("ai_signature.deleted", key);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.ScansProfiles);

        // Switch a built-in signature off (or on again).
        g.MapPost("/signatures/{key}/enabled", async (string key, EnabledBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var isBuiltin = AiCatalog.Builtin.Signatures.Any(s => s.Key == key);
            await using var cmd = ds.CreateCommand(isBuiltin
                ? """
                  INSERT INTO zentriq.ai_signatures (key, builtin, enabled, created_by) VALUES (@k, true, @e, @by)
                  ON CONFLICT (key) DO UPDATE SET enabled = EXCLUDED.enabled, updated_at = now()
                  """
                : "UPDATE zentriq.ai_signatures SET enabled = @e, updated_at = now() WHERE key = @k AND NOT builtin");
            cmd.Parameters.AddWithValue("k", key);
            cmd.Parameters.AddWithValue("e", body.Enabled);
            cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)rc.UserId ?? DBNull.Value });
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound();
            AiStore.Invalidate();
            await rc.AuditAsync(body.Enabled ? "ai_signature.enabled" : "ai_signature.disabled", key);
            return Results.Ok(new { key, enabled = body.Enabled });
        }).RequireAuthorization(Permissions.ScansProfiles);

        // Apply the current catalogue to every device's stored inventory (no device is contacted).
        g.MapPost("/reevaluate", async (NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var n = await AiStore.ReevaluateAsync(ds, ct);
            await rc.AuditAsync("ai_signature.reevaluated", null, detail: new { devices = n });
            return Results.Ok(new { devices = n, message = $"The signature catalogue was applied to the stored inventory of {n} device(s)." });
        }).RequireAuthorization(Permissions.ScansProfiles);

        // ---- one device -----------------------------------------------------------------------------------------
        api.MapGet("/assets/{id:guid}/ai", async (Guid id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($$"""
                SELECT jsonb_build_object(
                  'detections', (SELECT COALESCE(jsonb_agg({{DetectionJson}} || jsonb_build_object('evidence',
                        (SELECT COALESCE(jsonb_agg(jsonb_build_object('type', e.type, 'status', e.status, 'detail', e.detail, 'confidence', e.confidence) ORDER BY e.confidence DESC, e.id), '[]')
                           FROM zentriq.ai_detection_evidence e WHERE e.detection_id = d.id)) ORDER BY d.category, d.name), '[]')
                        FROM zentriq.ai_detections d WHERE d.asset_id = @id),
                  'history', (SELECT COALESCE(jsonb_agg(jsonb_build_object('name', h.name, 'source', h.source, 'event', h.event, 'status', h.status, 'version', h.version, 'detail', h.detail, 'at', h.at) ORDER BY h.at DESC), '[]')
                        FROM (SELECT * FROM zentriq.ai_detection_history WHERE asset_id = @id ORDER BY at DESC LIMIT 100) h),
                  'packages', (SELECT jsonb_build_object('pypi', count(*) FILTER (WHERE ecosystem = 'pypi'), 'npm', count(*) FILTER (WHERE ecosystem = 'npm'),
                        'appx', count(*) FILTER (WHERE ecosystem = 'appx'), 'vscode', count(*) FILTER (WHERE ecosystem = 'vscode')) FROM zentriq.software_packages WHERE asset_id = @id))
                """);
            cmd.Parameters.AddWithValue("id", id);
            return await Json(cmd, ct);
        }).RequireAuthorization(Permissions.AssetsView).RequireModule(Modules.Inventory).WithTags("AI Tools");
    }

    private static async Task<IResult> SaveAsync(string? key, JsonElement body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct)
    {
        AiSignature sig;
        try { sig = AiCatalog.Parse(body.GetRawText()); }
        catch (JsonException ex) { return Validation.Problem("signature", "Not a valid signature: " + ex.Message); }
        if (key is not null) sig.Key = key;
        sig.SignatureVersion ??= DateTime.UtcNow.ToString("yyyy.MM.dd", System.Globalization.CultureInfo.InvariantCulture) + "-custom";
        var errors = AiCatalog.Validate(sig);
        if (errors.Count > 0) return Validation.Problem("signature", string.Join(" ", errors));
        var json = JsonSerializer.Serialize(sig);
        await using var cmd = ds.CreateCommand(key is null
            ? "INSERT INTO zentriq.ai_signatures (key, builtin, enabled, definition, created_by) VALUES (@k, false, true, @d::jsonb, @by)"
            : """
              INSERT INTO zentriq.ai_signatures (key, builtin, enabled, definition, created_by) VALUES (@k, false, true, @d::jsonb, @by)
              ON CONFLICT (key) DO UPDATE SET definition = EXCLUDED.definition, builtin = false, updated_at = now()
              """);
        cmd.Parameters.AddWithValue("k", sig.Key);
        cmd.Parameters.AddWithValue("d", json);
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)rc.UserId ?? DBNull.Value });
        try { await cmd.ExecuteNonQueryAsync(ct); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Validation.Problem("key", "A signature with this key exists. Edit it, or choose another key.");
        }
        AiStore.Invalidate();
        await rc.AuditAsync(key is null ? "ai_signature.created" : "ai_signature.updated", sig.Key, detail: new { sig.Name, sig.Category, overridesBuiltin = AiCatalog.Builtin.Signatures.Any(b => b.Key == sig.Key) });
        return key is null ? Results.Created($"/api/v1/ai/signatures/{sig.Key}", new { key = sig.Key }) : Results.Ok(new { key = sig.Key });
    }
}
