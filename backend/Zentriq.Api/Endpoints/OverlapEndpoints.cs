using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Licenses;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Overlapping software (build 162), under Software License Management: applications that do the same job installed
/// side by side, the standard per function, and retiring the others (block new installations, remove them with a
/// notice that names the standard). Reading needs licenses.view; decisions licenses.manage; blocking also
/// deploy.manage (application control); removing also software.uninstall.
/// </summary>
public static class OverlapEndpoints
{
    public sealed record FunctionBody(bool? Enabled);
    public sealed record DecisionBody(string? Decision, string? Note);
    public sealed record BlockBody(Guid? GroupId);
    public sealed record RetireBody(int? NoticeDays);

    public static void MapOverlapEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/sam/overlaps").WithTags("Software license management").RequireModule(Modules.Licenses).RequireAuthorization(Permissions.LicensesView);

        g.MapGet("", async (NpgsqlDataSource ds, CancellationToken ct) => Results.Text(await Overlaps.LoadAsync(ds, ct), "application/json"));

        // The devices an application is installed on (drill-down).
        g.MapGet("/{fk}/apps/{ak}/devices", async (string fk, string ak, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var app = Overlaps.Apps(await Overlaps.CatalogAsync(ds, ct)).FirstOrDefault(a => a.FunctionKey == fk && string.Equals(a.Key, ak, StringComparison.OrdinalIgnoreCase));
            if (app is null) return Results.NotFound();
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY lower(t."hostname")), '[]')::text FROM (
                  SELECT a.id AS "assetId", COALESCE(a.hostname, host(a.primary_ip)) AS "hostname", min(s.name) AS "software", max(s.version) AS "version",
                         NULLIF(d.document #>> '{users,loggedOn}', '') AS "user", dep.name AS "department",
                         (SELECT max(u.day) FROM zentriq.software_usage u WHERE u.asset_id = a.id AND u.product ILIKE ANY (zentriq.sam_like(@n))) AS "lastUsed",
                         EXISTS (SELECT 1 FROM zentriq.software_usage_devices m WHERE m.asset_id = a.id) AS "metered"
                    FROM zentriq.software_inventory s JOIN zentriq.assets a ON a.id = s.asset_id AND a.status = 'active'
                    LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = a.id
                    LEFT JOIN zentriq.departments dep ON dep.id = a.department_id
                   WHERE s.name ILIKE ANY (zentriq.sam_like(@n)) AND (cardinality(@p) = 0 OR s.publisher IS NULL OR s.publisher ILIKE ANY (zentriq.sam_like(@p)))
                   GROUP BY a.id, a.hostname, a.primary_ip, d.document, dep.name
                   LIMIT 5000) t
                """);
            cmd.Parameters.AddWithValue("n", app.NamePatterns);
            cmd.Parameters.AddWithValue("p", app.PublisherPatterns);
            return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "[]", "application/json");
        });

        g.MapPut("/{fk}", async (string fk, FunctionBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var f = Overlaps.Functions.FirstOrDefault(x => x.Key == fk);
            if (f is null) return Results.NotFound();
            if (body.Enabled is not { } en) return Validation.Problem("enabled", "Say whether the function is checked.");
            await using var cmd = ds.CreateCommand("""
                INSERT INTO zentriq.software_function_settings (function_key, enabled, updated_by) VALUES (@k, @e, @by)
                ON CONFLICT (function_key) DO UPDATE SET enabled = EXCLUDED.enabled, updated_by = EXCLUDED.updated_by, updated_at = now()
                """);
            cmd.Parameters.AddWithValue("k", fk);
            cmd.Parameters.AddWithValue("e", en);
            cmd.Parameters.AddWithValue("by", rc.UserName);
            await cmd.ExecuteNonQueryAsync(ct);
            await rc.AuditAsync("licenses.overlap_function", f.Name, detail: new { enabled = en });
            return Results.Ok(new { key = fk, enabled = en });
        }).RequireAuthorization(Permissions.LicensesManage);

        // standard | allowed | retire | null (no decision). One standard per function: choosing one makes the old one "allowed".
        g.MapPut("/{fk}/apps/{ak}", async (string fk, string ak, DecisionBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var app = Overlaps.Apps(await Overlaps.CatalogAsync(ds, ct)).FirstOrDefault(a => a.FunctionKey == fk && string.Equals(a.Key, ak, StringComparison.OrdinalIgnoreCase));
            if (app is null) return Results.NotFound();
            if (body.Decision is not (null or "standard" or "allowed" or "retire")) return Validation.Problem("decision", "Choose standard, allowed or retire.");
            if (body.Note is { Length: > 1000 }) return Validation.Problem("note", "Up to 1000 characters.");
            await using var conn = await ds.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            if (body.Decision == "standard")
                await using (var old = new NpgsqlCommand("UPDATE zentriq.software_function_decisions SET decision = 'allowed' WHERE function_key = @f AND decision = 'standard' AND app_key <> @a", conn, tx))
                {
                    old.Parameters.AddWithValue("f", fk); old.Parameters.AddWithValue("a", app.Key);
                    await old.ExecuteNonQueryAsync(ct);
                }
            await using (var cmd = new NpgsqlCommand(body.Decision is null
                ? "DELETE FROM zentriq.software_function_decisions WHERE function_key = @f AND app_key = @a"
                : """
                  INSERT INTO zentriq.software_function_decisions (function_key, app_key, decision, note, decided_by) VALUES (@f, @a, @d, @n, @by)
                  ON CONFLICT (function_key, app_key) DO UPDATE SET decision = EXCLUDED.decision, note = EXCLUDED.note, decided_by = EXCLUDED.decided_by, decided_at = now()
                  """, conn, tx))
            {
                cmd.Parameters.AddWithValue("f", fk);
                cmd.Parameters.AddWithValue("a", app.Key);
                cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Text) { Value = (object?)body.Decision ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(body.Note) ? DBNull.Value : body.Note.Trim() });
                cmd.Parameters.AddWithValue("by", rc.UserName);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            await rc.AuditAsync("licenses.overlap_decision", app.Name, detail: new { function = fk, decision = body.Decision, body.Note });
            return Results.Ok(new { key = app.Key, decision = body.Decision });
        }).RequireAuthorization(Permissions.LicensesManage);

        // Retire, step 1: block new installations (application control rules, as Block in the software catalogue).
        g.MapPost("/{fk}/apps/{ak}/block", async (string fk, string ak, BlockBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var app = Overlaps.Apps(await Overlaps.CatalogAsync(ds, ct)).FirstOrDefault(a => a.FunctionKey == fk && string.Equals(a.Key, ak, StringComparison.OrdinalIgnoreCase));
            if (app is null) return Results.NotFound();
            var standard = await StandardAsync(ds, fk, ct);
            if (standard is not null && string.Equals(standard, app.Key, StringComparison.OrdinalIgnoreCase)) return Results.Problem(statusCode: 409, title: "This is the standard of its function; it cannot be blocked.");
            var created = 0;
            foreach (var (platform, name, publisher) in SoftwareCatalog.RulesFor(app.Entry))
            {
                await using var cmd = ds.CreateCommand("""
                    INSERT INTO zentriq.app_control_rules (action, label, name_pattern, publisher_pattern, platform, catalog_key, group_id, source, note, created_by)
                    SELECT 'block', @l, @n, @p, @pf, @k, @g, 'catalog', @note, @by
                     WHERE NOT EXISTS (SELECT 1 FROM zentriq.app_control_rules WHERE catalog_key = @k AND platform = @pf AND action = 'block'
                                         AND group_id IS NOT DISTINCT FROM @g AND asset_id IS NULL)
                    """);
                cmd.Parameters.AddWithValue("l", app.Name);
                cmd.Parameters.AddWithValue("n", name);
                cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Text) { Value = (object?)publisher ?? DBNull.Value });
                cmd.Parameters.AddWithValue("pf", platform);
                cmd.Parameters.AddWithValue("k", app.Key);
                cmd.Parameters.Add(new NpgsqlParameter("g", NpgsqlDbType.Uuid) { Value = (object?)body.GroupId ?? DBNull.Value });
                cmd.Parameters.AddWithValue("note", "Retired (overlapping software)");
                cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)rc.UserId ?? DBNull.Value });
                created += await cmd.ExecuteNonQueryAsync(ct);
            }
            if (created > 0)
            {
                await AppControlStore.BumpRevisionAsync(ds, ct);
                AgentPresence.Instance.Nudge();
            }
            await rc.AuditAsync("appcontrol.block_catalog", app.Name, detail: new { created, body.GroupId, overlap = fk });
            return Results.Ok(new
            {
                created,
                message = created == 0 ? $"{app.Name} was already blocked." : $"{app.Name} is blocked: new installations are refused where application control is on (Software Deployment › Policy).",
            });
        }).RequireAuthorization(Permissions.LicensesManage).RequireAuthorization(Permissions.DeployManage);

        // Retire, step 2: remove it from the devices, telling the users to use the standard instead (licence reclamation).
        g.MapPost("/{fk}/apps/{ak}/retire", async (string fk, string ak, RetireBody body, NpgsqlDataSource ds, Reclamation reclaim, RequestContext rc, CancellationToken ct) =>
        {
            var apps = Overlaps.Apps(await Overlaps.CatalogAsync(ds, ct));
            var app = apps.FirstOrDefault(a => a.FunctionKey == fk && string.Equals(a.Key, ak, StringComparison.OrdinalIgnoreCase));
            if (app is null) return Results.NotFound();
            var days = body.NoticeDays ?? 14;
            if (days is < 0 or > 60) return Validation.Problem("noticeDays", "Choose 0 to 60 days.");
            var standardKey = await StandardAsync(ds, fk, ct);
            var standard = apps.FirstOrDefault(a => a.FunctionKey == fk && string.Equals(a.Key, standardKey, StringComparison.OrdinalIgnoreCase));
            if (standard is null) return Validation.Problem("standard", "Choose the standard application of this function first; the users are told to use it instead.");
            if (standard.Key == app.Key) return Results.Problem(statusCode: 409, title: "This is the standard of its function.");
            var productId = await ProductForAsync(ds, app, fk, rc.UserName, ct);
            await using var q = ds.CreateCommand("""
                SELECT DISTINCT s.asset_id FROM zentriq.software_inventory s JOIN zentriq.assets a ON a.id = s.asset_id AND a.status = 'active'
                 WHERE s.name ILIKE ANY (zentriq.sam_like(@n)) AND (cardinality(@p) = 0 OR s.publisher IS NULL OR s.publisher ILIKE ANY (zentriq.sam_like(@p)))
                """);
            q.Parameters.AddWithValue("n", app.NamePatterns);
            q.Parameters.AddWithValue("p", app.PublisherPatterns);
            var devices = new List<Guid>();
            await using (var r = await q.ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) devices.Add(r.GetGuid(0));
            if (devices.Count == 0) return Results.Ok(new { added = 0, message = $"{app.Name} is not installed on any device." });
            var (added, skipped) = await reclaim.AddChosenAsync(productId, devices, days, rc.UserName, ct, replacement: standard.Name);
            await using (var d = ds.CreateCommand("""
                INSERT INTO zentriq.software_function_decisions (function_key, app_key, decision, decided_by) VALUES (@f, @a, 'retire', @by)
                ON CONFLICT (function_key, app_key) DO UPDATE SET decision = 'retire', decided_by = EXCLUDED.decided_by, decided_at = now()
                """))
            {
                d.Parameters.AddWithValue("f", fk); d.Parameters.AddWithValue("a", app.Key); d.Parameters.AddWithValue("by", rc.UserName);
                await d.ExecuteNonQueryAsync(ct);
            }
            if (added.Count > 0) AgentPresence.Instance.Nudge();
            await rc.AuditAsync("licenses.overlap_retire", app.Name, detail: new { function = fk, standard = standard.Name, devices = devices.Count, added = added.Count, noticeDays = days });
            var msg = added.Count == 0 ? "Nothing to remove." : days == 0
                ? $"{app.Name} is being removed from {added.Count} device(s); the users are told to use {standard.Name}."
                : $"{app.Name} will be removed from {added.Count} device(s) in {days} day(s); the users are told to use {standard.Name}.";
            if (skipped.Count > 0) msg += $" Skipped: {string.Join("; ", skipped.Take(5))}{(skipped.Count > 5 ? "…" : "")}.";
            return Results.Ok(new { added = added.Count, ids = added, skipped, message = msg });
        }).RequireAuthorization(Permissions.LicensesManage).RequireAuthorization(Permissions.SoftwareUninstall);
    }

    private static async Task<string?> StandardAsync(NpgsqlDataSource ds, string fk, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT app_key FROM zentriq.software_function_decisions WHERE function_key = @f AND decision = 'standard'");
        cmd.Parameters.AddWithValue("f", fk);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    /// <summary>The software product reclamation works on: the one made for this application, one of the same name, or a new one (no licence needed).</summary>
    private static async Task<Guid> ProductForAsync(NpgsqlDataSource ds, Overlaps.App app, string fk, string by, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            WITH found AS (SELECT id FROM zentriq.sam_products WHERE kind = 'installed' AND (catalog_key = @ck OR lower(btrim(name)) = lower(btrim(@n)))
                            ORDER BY (catalog_key = @ck) DESC LIMIT 1),
            made AS (INSERT INTO zentriq.sam_products (name, publisher, category, name_patterns, publisher_patterns, metric, kind, needs_license, catalog_key, notes, created_by)
                     SELECT @n, @pub, @cat, @np, @pp, 'device', 'installed', false, @ck, 'Made for retiring overlapping software.', @by
                      WHERE NOT EXISTS (SELECT 1 FROM found) RETURNING id)
            SELECT id FROM found UNION ALL SELECT id FROM made
            """);
        cmd.Parameters.AddWithValue("ck", "app:" + app.Key);
        cmd.Parameters.AddWithValue("n", app.Name);
        cmd.Parameters.Add(new NpgsqlParameter("pub", NpgsqlDbType.Text) { Value = (object?)app.Publisher ?? DBNull.Value });
        cmd.Parameters.AddWithValue("cat", Overlaps.Functions.First(f => f.Key == fk).Name);
        cmd.Parameters.AddWithValue("np", app.NamePatterns);
        cmd.Parameters.AddWithValue("pp", app.PublisherPatterns);
        cmd.Parameters.AddWithValue("by", by);
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
