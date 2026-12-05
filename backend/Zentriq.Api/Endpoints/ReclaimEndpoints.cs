using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Licenses;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Licence reclamation (build 163), under Software License Management: rules that take back unused licences (installed
/// software without use, Microsoft 365 licences of disabled or inactive users), the items they found and where each
/// stands, decisions (approve, exclude, cancel, retry) and the value reclaimed.
/// Reading needs licenses.view; rules and decisions need licenses.manage; anything that removes installed software
/// also needs software.uninstall.
/// </summary>
public static class ReclaimEndpoints
{
    public sealed record RuleBody(string? Name, bool? Enabled, string? Mode, string? Source, Guid? ProductId, int? UnusedDays, string? M365Condition, int? NoticeDays,
        bool? IncludeServers, Guid[]? ExcludeDepartments, Guid[]? ExcludeAssets, string[]? ExcludeUsers, int? MaxPerRun);
    public sealed record DecideBody(string? Action, long[]? Ids, int? NoticeDays);
    public sealed record ChooseBody(Guid? ProductId, Guid[]? AssetIds, int? NoticeDays);

    public static void MapReclaimEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/sam/reclaim").WithTags("Software license management").RequireModule(Modules.Licenses).RequireAuthorization(Permissions.LicensesView);

        // Figures for the tab: reclaimed (12 months, by currency), waiting, told, failed; per product.
        g.MapGet("/summary", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT jsonb_build_object(
                  'reclaimed12m', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'reclaimed' AND reclaimed_at > now() - interval '12 months'),
                  'value12m', (SELECT COALESCE(jsonb_agg(jsonb_build_object('currency', currency, 'value', v) ORDER BY v DESC), '[]') FROM (
                        SELECT currency, sum(unit_cost) AS v FROM zentriq.sam_reclaim_items
                         WHERE state = 'reclaimed' AND reclaimed_at > now() - interval '12 months' AND unit_cost IS NOT NULL GROUP BY currency) t),
                  'withoutCost', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'reclaimed' AND reclaimed_at > now() - interval '12 months' AND unit_cost IS NULL),
                  'preview', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'preview'),
                  'waiting', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'candidate'),
                  'notified', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'notified'),
                  'reclaiming', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'reclaiming'),
                  'failed', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'failed'),
                  'kept90', (SELECT count(*) FROM zentriq.sam_reclaim_items WHERE state = 'kept' AND updated_at > now() - interval '90 days'),
                  'rules', (SELECT count(*) FROM zentriq.sam_reclaim_rules WHERE enabled),
                  'byProduct', (SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t."reclaimed" DESC, t."name"), '[]') FROM (
                        SELECT p.id AS "productId", p.name AS "name",
                               count(*) FILTER (WHERE x.state = 'reclaimed' AND x.reclaimed_at > now() - interval '12 months') AS "reclaimed",
                               sum(x.unit_cost) FILTER (WHERE x.state = 'reclaimed' AND x.reclaimed_at > now() - interval '12 months') AS "value",
                               min(x.currency) FILTER (WHERE x.state = 'reclaimed') AS "currency",
                               count(*) FILTER (WHERE x.state IN ('preview','candidate','notified','reclaiming')) AS "open"
                          FROM zentriq.sam_reclaim_items x JOIN zentriq.sam_products p ON p.id = x.product_id
                         GROUP BY p.id, p.name) t)
                )::text
                """);
            return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "{}", "application/json");
        });

        // Products a rule can use: installed ones (with or without metering programs) and those linked to Microsoft 365.
        g.MapGet("/products", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(jsonb_build_object('id', id, 'name', name, 'kind', kind, 'metered', cardinality(exe_patterns) > 0,
                       'm365', cardinality(cloud_skus) > 0) ORDER BY lower(name)), '[]')::text FROM zentriq.sam_products
                """);
            return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "[]", "application/json");
        });

        g.MapGet("/rules", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY lower(t."name")), '[]')::text FROM (
                  SELECT r.id AS "id", r.name AS "name", r.enabled AS "enabled", r.mode AS "mode", r.source AS "source", r.product_id AS "productId",
                         p.name AS "product", r.unused_days AS "unusedDays", r.m365_condition AS "m365Condition", r.notice_days AS "noticeDays",
                         r.include_servers AS "includeServers", r.exclude_departments AS "excludeDepartments", r.exclude_assets AS "excludeAssets",
                         r.exclude_users AS "excludeUsers", r.max_per_run AS "maxPerRun", r.last_run_at AS "lastRunAt", r.last_found AS "lastFound",
                         cardinality(p.exe_patterns) > 0 AS "metered",
                         (SELECT count(*) FROM zentriq.sam_reclaim_items x WHERE x.rule_id = r.id AND x.state IN ('preview','candidate','notified','reclaiming')) AS "open",
                         (SELECT count(*) FROM zentriq.sam_reclaim_items x WHERE x.rule_id = r.id AND x.state = 'reclaimed') AS "reclaimed",
                         r.created_by AS "createdBy", r.updated_at AS "updatedAt"
                    FROM zentriq.sam_reclaim_rules r JOIN zentriq.sam_products p ON p.id = r.product_id) t
                """);
            return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "[]", "application/json");
        });

        g.MapPost("/rules", async (RuleBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (await CheckRuleAsync(body, ds, rc, ct) is { } bad) return bad;
            var id = Guid.NewGuid();
            await using var cmd = ds.CreateCommand("""
                INSERT INTO zentriq.sam_reclaim_rules (id, name, enabled, mode, source, product_id, unused_days, m365_condition, notice_days, include_servers,
                                                       exclude_departments, exclude_assets, exclude_users, max_per_run, created_by)
                VALUES (@id, @n, @en, @mo, @src, @p, @ud, @mc, @nd, @srv, @xd, @xa, @xu, @max, @by)
                """);
            cmd.Parameters.AddWithValue("id", id);
            Bind(cmd, body);
            cmd.Parameters.AddWithValue("by", rc.UserName);
            try { await cmd.ExecuteNonQueryAsync(ct); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation) { return Validation.Problem("name", "A rule with this name already exists."); }
            await rc.AuditAsync("licenses.reclaim_rule_create", body.Name, detail: Detail(body));
            return Results.Created($"/api/v1/sam/reclaim/rules/{id}", new { id });
        }).RequireAuthorization(Permissions.LicensesManage);

        g.MapPut("/rules/{id:guid}", async (Guid id, RuleBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (await CheckRuleAsync(body, ds, rc, ct) is { } bad) return bad;
            await using var cmd = ds.CreateCommand("""
                UPDATE zentriq.sam_reclaim_rules SET name = @n, enabled = @en, mode = @mo, source = @src, product_id = @p, unused_days = @ud, m365_condition = @mc,
                       notice_days = @nd, include_servers = @srv, exclude_departments = @xd, exclude_assets = @xa, exclude_users = @xu, max_per_run = @max, updated_at = now()
                 WHERE id = @id
                """);
            cmd.Parameters.AddWithValue("id", id);
            Bind(cmd, body);
            try { if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound(); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation) { return Validation.Problem("name", "A rule with this name already exists."); }
            // Items a rule found but did not act on yet follow its new settings at the next run.
            await using (var clear = ds.CreateCommand("DELETE FROM zentriq.sam_reclaim_items WHERE rule_id = @id AND state IN ('preview','candidate')"))
            {
                clear.Parameters.AddWithValue("id", id);
                await clear.ExecuteNonQueryAsync(ct);
            }
            await rc.AuditAsync("licenses.reclaim_rule_update", body.Name, detail: Detail(body));
            return Results.Ok(new { id });
        }).RequireAuthorization(Permissions.LicensesManage);

        g.MapDelete("/rules/{id:guid}", async (Guid id, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            // Pending items of the rule stop; what was reclaimed stays in the history.
            await using (var stop = new NpgsqlCommand("""
                UPDATE zentriq.sam_reclaim_items SET state = 'cancelled', detail = 'The rule was deleted', updated_at = now()
                 WHERE rule_id = @id AND state IN ('candidate','notified')
                """, conn, tx))
            {
                stop.Parameters.AddWithValue("id", id);
                await stop.ExecuteNonQueryAsync(ct);
            }
            await using (var prev = new NpgsqlCommand("DELETE FROM zentriq.sam_reclaim_items WHERE rule_id = @id AND state = 'preview'", conn, tx))
            {
                prev.Parameters.AddWithValue("id", id);
                await prev.ExecuteNonQueryAsync(ct);
            }
            await using var del = new NpgsqlCommand("DELETE FROM zentriq.sam_reclaim_rules WHERE id = @id RETURNING name", conn, tx);
            del.Parameters.AddWithValue("id", id);
            if (await del.ExecuteScalarAsync(ct) is not string name) return Results.NotFound();
            await tx.CommitAsync(ct);
            await rc.AuditAsync("licenses.reclaim_rule_delete", name);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.LicensesManage);

        g.MapGet("/items", async (NpgsqlDataSource ds, string? state, Guid? productId, Guid? ruleId, string? q, int? limit, CancellationToken ct) =>
        {
            var states = state switch
            {
                null or "" or "all" => null,
                "open" => new[] { "candidate", "notified", "reclaiming" },
                "done" => new[] { "reclaimed", "kept", "excluded", "failed", "cancelled" },
                _ => state.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            };
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t."updatedAt" DESC), '[]')::text FROM (
                  SELECT x.id AS "id", x.state AS "state", x.source AS "source", x.rule_id AS "ruleId", r.name AS "rule", x.product_id AS "productId", p.name AS "product",
                         x.asset_id AS "assetId", COALESCE(a.hostname, host(a.primary_ip)) AS "hostname", x.software AS "software", x.version AS "version",
                         c.name AS "connection", x.sku_part AS "sku", x.user_name AS "user", x.user_email AS "email", x.last_used AS "lastUsed",
                         x.reason AS "reason", x.notice AS "notice", x.due_at AS "dueAt", x.notified_at AS "notifiedAt", x.detail AS "detail",
                         x.unit_cost AS "unitCost", x.currency AS "currency", x.decided_by AS "decidedBy", x.created_at AS "createdAt", x.updated_at AS "updatedAt",
                         x.reclaimed_at AS "reclaimedAt", x.action_id AS "actionId"
                    FROM zentriq.sam_reclaim_items x
                    JOIN zentriq.sam_products p ON p.id = x.product_id
                    LEFT JOIN zentriq.sam_reclaim_rules r ON r.id = x.rule_id
                    LEFT JOIN zentriq.assets a ON a.id = x.asset_id
                    LEFT JOIN zentriq.sam_cloud_connections c ON c.id = x.connection_id
                   WHERE (@st::text[] IS NULL OR x.state = ANY (@st)) AND (@p::uuid IS NULL OR x.product_id = @p) AND (@r::uuid IS NULL OR x.rule_id = @r)
                     AND (@q::text IS NULL OR p.name ILIKE @q OR a.hostname ILIKE @q OR x.user_name ILIKE @q OR x.software ILIKE @q)
                   ORDER BY x.updated_at DESC LIMIT @lim) t
                """);
            cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)states ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Uuid) { Value = (object?)productId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Uuid) { Value = (object?)ruleId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(q) ? DBNull.Value : $"%{q.Trim().Replace("%", "")}%" });
            cmd.Parameters.AddWithValue("lim", Math.Clamp(limit ?? 1000, 1, 5000));
            return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "[]", "application/json");
        });

        // approve | retry | exclude | include | cancel
        g.MapPost("/items/decide", async (DecideBody body, NpgsqlDataSource ds, Reclamation reclaim, RequestContext rc, CancellationToken ct) =>
        {
            var ids = body.Ids?.Distinct().Take(5000).ToArray() ?? [];
            if (ids.Length == 0) return Validation.Problem("ids", "Select at least one licence.");
            if (body.NoticeDays is { } nd && nd is < 0 or > 60) return Validation.Problem("noticeDays", "Choose 0 to 60 days.");
            int n;
            switch (body.Action)
            {
                case "approve" or "retry":
                    // Removing installed software also needs the uninstall permission.
                    if (!rc.Has(Permissions.SoftwareUninstall) && await AnyInstalledAsync(ds, ids, ct))
                        return Results.Problem(statusCode: 403, title: "Approving the removal of installed software also needs the permission to uninstall software.");
                    n = await reclaim.ApproveAsync(ids, body.Action == "retry" ? body.NoticeDays ?? 0 : body.NoticeDays, rc.UserName, ct);
                    break;
                case "exclude" or "include" or "cancel":
                    n = await reclaim.DecideAsync(body.Action, ids, rc.UserName, ct);
                    break;
                default:
                    return Validation.Problem("action", "Choose approve, retry, exclude, include or cancel.");
            }
            if (n > 0) AgentPresence.Instance.Nudge();
            await rc.AuditAsync($"licenses.reclaim_{body.Action}", $"{n} licence(s)", detail: new { ids, body.NoticeDays });
            var verb = body.Action switch { "approve" => "approved; the users are told", "retry" => "sent again", "exclude" => "excluded", "include" => "no longer excluded", _ => "cancelled" };
            return Results.Ok(new { changed = n, message = n == 0 ? "Nothing changed (the selection was already handled)." : $"{n} licence(s) {verb}." });
        }).RequireAuthorization(Permissions.LicensesManage);

        // Product page › Reclaim: take back the product's installations on chosen devices (told first, then removed).
        g.MapPost("/items", async (ChooseBody body, Reclamation reclaim, RequestContext rc, CancellationToken ct) =>
        {
            if (body.ProductId is not { } pid) return Validation.Problem("productId", "Choose the software product.");
            var ids = body.AssetIds?.Distinct().Take(5000).ToArray() ?? [];
            if (ids.Length == 0) return Validation.Problem("assetIds", "Select devices.");
            var days = body.NoticeDays ?? 7;
            if (days is < 0 or > 60) return Validation.Problem("noticeDays", "Choose 0 to 60 days.");
            var (added, skipped) = await reclaim.AddChosenAsync(pid, ids, days, rc.UserName, ct);
            if (added.Count > 0) AgentPresence.Instance.Nudge();
            await rc.AuditAsync("licenses.reclaim_choose", pid.ToString(), detail: new { devices = ids.Length, added = added.Count, skipped, noticeDays = days });
            var msg = added.Count == 0 ? "Nothing to reclaim." : days == 0
                ? $"{added.Count} installation(s) will be removed now; the users are told."
                : $"{added.Count} installation(s) will be removed in {days} day(s) unless they are used; the users are told.";
            if (skipped.Count > 0) msg += $" Skipped: {string.Join("; ", skipped.Take(5))}{(skipped.Count > 5 ? "…" : "")}.";
            return Results.Ok(new { added = added.Count, ids = added, skipped, message = msg });
        }).RequireAuthorization(Permissions.LicensesManage).RequireAuthorization(Permissions.SoftwareUninstall);

        // Run the rules and follow up now (otherwise every 15 minutes).
        g.MapPost("/run", async (Reclamation reclaim, RequestContext rc, CancellationToken ct) =>
        {
            var o = await reclaim.RunAsync(ct);
            if (o.Notified + o.Started > 0) AgentPresence.Instance.Nudge();
            await rc.AuditAsync("licenses.reclaim_run", null, detail: o);
            return Results.Ok(o);
        }).RequireAuthorization(Permissions.LicensesManage);
    }

    private static async Task<bool> AnyInstalledAsync(NpgsqlDataSource ds, long[] ids, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT EXISTS (SELECT 1 FROM zentriq.sam_reclaim_items WHERE id = ANY (@ids) AND source = 'installed')");
        cmd.Parameters.AddWithValue("ids", ids);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<IResult?> CheckRuleAsync(RuleBody b, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct)
    {
        var mode = b.Mode ?? "preview";
        if (Reclamation.Validate(b.Name, mode, b.Source, b.ProductId, b.UnusedDays ?? 90, b.M365Condition ?? "either", b.NoticeDays ?? 7, b.MaxPerRun ?? 50) is { } e)
            return Validation.Problem(e.Field, e.Message);
        if ((b.ExcludeUsers?.Length ?? 0) > 500 || (b.ExcludeAssets?.Length ?? 0) > 5000 || (b.ExcludeDepartments?.Length ?? 0) > 500)
            return Validation.Problem("exclude", "Too many exclusions.");
        // A rule that removes installed software on its own also needs the uninstall permission.
        if (b.Source == "installed" && mode != "preview" && !rc.Has(Permissions.SoftwareUninstall))
            return Results.Problem(statusCode: 403, title: "A rule that removes installed software needs the permission to uninstall software; save it in preview mode.");
        await using var cmd = ds.CreateCommand("SELECT kind, cardinality(exe_patterns) > 0, cardinality(cloud_skus) > 0 FROM zentriq.sam_products WHERE id = @id");
        cmd.Parameters.AddWithValue("id", b.ProductId!.Value);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return Validation.Problem("productId", "The software product no longer exists.");
        if (b.Source == "installed" && r.GetString(0) != "installed") return Validation.Problem("productId", "Choose a product that is installed on devices.");
        if (b.Source == "installed" && !r.GetBoolean(1))
            return Validation.Problem("productId", "This product has no programs for software metering, so Zentriq cannot tell whether it is used. Add its programs (e.g. winword.exe) on the product first.");
        if (b.Source == "m365" && !r.GetBoolean(2)) return Validation.Problem("productId", "Choose a product linked to Microsoft 365 licence types.");
        return null;
    }

    private static void Bind(NpgsqlCommand cmd, RuleBody b)
    {
        cmd.Parameters.AddWithValue("n", b.Name!.Trim());
        cmd.Parameters.AddWithValue("en", b.Enabled ?? true);
        cmd.Parameters.AddWithValue("mo", b.Mode ?? "preview");
        cmd.Parameters.AddWithValue("src", b.Source!);
        cmd.Parameters.AddWithValue("p", b.ProductId!.Value);
        cmd.Parameters.AddWithValue("ud", b.UnusedDays ?? 90);
        cmd.Parameters.AddWithValue("mc", b.M365Condition ?? "either");
        cmd.Parameters.AddWithValue("nd", b.NoticeDays ?? 7);
        cmd.Parameters.AddWithValue("srv", b.IncludeServers ?? false);
        cmd.Parameters.AddWithValue("xd", b.ExcludeDepartments ?? []);
        cmd.Parameters.AddWithValue("xa", b.ExcludeAssets ?? []);
        cmd.Parameters.AddWithValue("xu", (b.ExcludeUsers ?? []).Select(u => u.Trim()).Where(u => u.Length is > 0 and <= 300).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        cmd.Parameters.AddWithValue("max", b.MaxPerRun ?? 50);
    }

    private static object Detail(RuleBody b) => new { b.Mode, b.Source, b.ProductId, b.UnusedDays, b.M365Condition, b.NoticeDays, b.Enabled, b.IncludeServers, b.MaxPerRun };
}
