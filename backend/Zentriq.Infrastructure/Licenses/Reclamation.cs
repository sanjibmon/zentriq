using Npgsql;
using NpgsqlTypes;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Mail;

namespace Zentriq.Infrastructure.Licenses;

/// <summary>
/// Licence reclamation (build 162). Rules find licences that are not used — installed software without use for N days
/// (software metering) or Microsoft 365 licences of disabled or inactive users — and take them back:
/// <list type="number">
/// <item><b>Found</b>: <c>preview</c> (only listed), <c>candidate</c> (waits for approval; automatic rules approve at once).</item>
/// <item><b>Approved</b> → <c>notified</c>: the signed-in user is told on the device (tray, Windows agent) and the custodian
/// by e-mail; the grace period starts. Using the software again (or signing in to Microsoft 365) keeps it: <c>kept</c>.</item>
/// <item><b>Due</b> → the agent uninstalls it (<c>reclaiming</c>), or the Microsoft 365 licence is removed.</item>
/// <item><c>reclaimed</c> with the value saved (the product's licence unit cost); allocations of the device are released.
/// Otherwise <c>failed</c> (with the reason; retry), <c>cancelled</c> (no longer installed or held) or <c>excluded</c>
/// (never found again for that device or user).</item>
/// </list>
/// </summary>
public sealed class Reclamation(NpgsqlDataSource ds, M365Sync m365, MailService mail, AuditWriter audit)
{
    public static readonly string[] OpenStates = ["preview", "candidate", "notified", "reclaiming"];

    public sealed record Outcome(int Found, int Notified, int Kept, int Started, int Reclaimed, int Failed, int Cancelled)
    {
        public bool Any => Found + Notified + Kept + Started + Reclaimed + Failed + Cancelled > 0;
    }

    private sealed record Rule(Guid Id, string Name, string Mode, string Source, Guid ProductId, int UnusedDays, string M365Condition, int NoticeDays,
        bool IncludeServers, Guid[] ExcludeDepartments, Guid[] ExcludeAssets, string[] ExcludeUsers, int MaxPerRun);

    /// <summary>One pass: find, approve automatic ones, follow up notices, removals and results.</summary>
    public async Task<Outcome> RunAsync(CancellationToken ct)
    {
        int found = 0, notified = 0;
        foreach (var rule in await RulesAsync(ct))
        {
            var (n, auto) = await FindAsync(rule, ct);
            found += n;
            if (auto.Count > 0) notified += await ApproveAsync(auto, rule.NoticeDays, "automatic", ct);
        }
        var (kept, started, reclaimed, failed, cancelled) = await AdvanceAsync(ct);
        return new Outcome(found, notified, kept, started, reclaimed, failed, cancelled);
    }

    private async Task<List<Rule>> RulesAsync(CancellationToken ct)
    {
        var list = new List<Rule>();
        await using var cmd = ds.CreateCommand("""
            SELECT id, name, mode, source, product_id, unused_days, m365_condition, notice_days, include_servers, exclude_departments, exclude_assets, exclude_users, max_per_run
              FROM zentriq.sam_reclaim_rules WHERE enabled ORDER BY name
            """);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new Rule(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetGuid(4), r.GetInt32(5), r.GetString(6), r.GetInt32(7),
                r.GetBoolean(8), r.GetFieldValue<Guid[]>(9), r.GetFieldValue<Guid[]>(10), r.GetFieldValue<string[]>(11), r.GetInt32(12)));
        return list;
    }

    // ---- finding ------------------------------------------------------------------------------------------------------

    /// <summary>Installed software of the rule's product, metered for at least the period and not used in it.</summary>
    private const string InstalledSql = $$"""
        WITH p AS (SELECT * FROM zentriq.sam_products WHERE id = @pid AND kind = 'installed'),
        {{LicenseCompliance.InstallsCte}},
        {{LicenseCompliance.UsageCte}}
        SELECT i.asset_id, i.software, i.version, u.last_used,
               NULLIF(d.document #>> '{users,loggedOn}', '') AS logged_on, NULLIF(btrim(lc.assigned_email), '') AS email,
               COALESCE(a.hostname, host(a.primary_ip)) AS host
          FROM inst i JOIN p ON p.id = i.product_id
          JOIN zentriq.assets a ON a.id = i.asset_id
          JOIN zentriq.software_usage_devices m ON m.asset_id = i.asset_id AND m.reported_at > now() - interval '14 days'
          LEFT JOIN used_by u ON u.product_id = p.id AND u.asset_id = i.asset_id
          LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = i.asset_id
          LEFT JOIN zentriq.asset_lifecycle lc ON lc.asset_id = i.asset_id
         WHERE cardinality(p.exe_patterns) > 0
           AND m.since <= current_date - @days
           AND (u.last_used IS NULL OR u.last_used <= current_date - @days)
           AND (@servers OR a.category <> 'server')
           AND NOT (a.id = ANY (@xasset))
           AND (a.department_id IS NULL OR NOT (a.department_id = ANY (@xdep)))
           AND NOT (lower(COALESCE(d.document #>> '{users,loggedOn}', '')) = ANY (@xusers))
           AND i.software NOT ILIKE '%Zentriq%'
           AND NOT EXISTS (SELECT 1 FROM zentriq.sam_reclaim_items x WHERE x.product_id = p.id AND x.asset_id = i.asset_id
                            AND (x.state IN ('candidate','notified','reclaiming','excluded')
                                 -- just removed: the device's next inventory has not arrived yet
                                 OR (x.state = 'reclaimed' AND x.reclaimed_at > now() - interval '3 days')))
         ORDER BY u.last_used NULLS FIRST, i.asset_id
         LIMIT @lim
        """;

    /// <summary>Microsoft 365 users holding one of the product's licence types (SKU part numbers) who are disabled or inactive.</summary>
    private const string M365Sql = """
        SELECT u.connection_id, u.user_id, k.sku_id, k.sku_part, u.upn, COALESCE(NULLIF(u.mail, ''), u.upn), u.last_sign_in::date,
               u.account_enabled
          FROM zentriq.sam_products p
          JOIN zentriq.sam_cloud_skus k ON k.sku_part = ANY (p.cloud_skus)
          JOIN zentriq.sam_cloud_users u ON u.connection_id = k.connection_id AND k.sku_id = ANY (u.skus)
         WHERE p.id = @pid
           AND CASE @cond WHEN 'disabled' THEN u.account_enabled = false
                          WHEN 'inactive' THEN COALESCE(u.account_enabled, true) AND (u.last_sign_in IS NULL OR u.last_sign_in < now() - make_interval(days => @days))
                          ELSE u.account_enabled = false OR u.last_sign_in IS NULL OR u.last_sign_in < now() - make_interval(days => @days) END
           AND NOT (lower(u.upn) = ANY (@xusers))
           AND NOT EXISTS (SELECT 1 FROM zentriq.sam_reclaim_items x WHERE x.connection_id = u.connection_id AND x.cloud_user_id = u.user_id AND x.sku_id = k.sku_id
                            AND x.state IN ('candidate','notified','reclaiming','excluded'))
         ORDER BY u.account_enabled NULLS LAST, u.last_sign_in NULLS FIRST, u.upn
         LIMIT @lim
        """;

    private async Task<(int Found, List<long> Auto)> FindAsync(Rule rule, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Preview lists are rebuilt each time; a rule that left preview mode starts over.
        await using (var del = new NpgsqlCommand("DELETE FROM zentriq.sam_reclaim_items WHERE rule_id = @r AND state = 'preview'", conn, tx))
        {
            del.Parameters.AddWithValue("r", rule.Id);
            await del.ExecuteNonQueryAsync(ct);
        }
        var state = rule.Mode == "preview" ? "preview" : "candidate";
        var limit = rule.Mode == "preview" ? 1000 : rule.MaxPerRun;
        var xusers = rule.ExcludeUsers.Select(u => u.Trim().ToLowerInvariant()).Where(u => u.Length > 0).ToArray();
        var rows = new List<Dictionary<string, object?>>();
        if (rule.Source == "installed")
        {
            await using var q = new NpgsqlCommand(InstalledSql, conn, tx);
            q.Parameters.AddWithValue("pid", rule.ProductId);
            q.Parameters.AddWithValue("days", rule.UnusedDays);
            q.Parameters.AddWithValue("servers", rule.IncludeServers);
            q.Parameters.AddWithValue("xasset", rule.ExcludeAssets);
            q.Parameters.AddWithValue("xdep", rule.ExcludeDepartments);
            q.Parameters.AddWithValue("xusers", xusers);
            q.Parameters.AddWithValue("lim", limit);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var last = r.IsDBNull(3) ? (DateOnly?)null : DateOnly.FromDateTime(r.GetDateTime(3));
                rows.Add(new()
                {
                    ["asset"] = r.GetGuid(0), ["software"] = r.GetString(1), ["version"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["last"] = last, ["user"] = r.IsDBNull(4) ? null : r.GetString(4), ["email"] = r.IsDBNull(5) ? null : r.GetString(5),
                    ["reason"] = last is null ? $"Not used since metering started ({rule.UnusedDays}+ days)" : $"Not used for {rule.UnusedDays}+ days (last used {last:yyyy-MM-dd})",
                });
            }
        }
        else
        {
            await using var q = new NpgsqlCommand(M365Sql, conn, tx);
            q.Parameters.AddWithValue("pid", rule.ProductId);
            q.Parameters.AddWithValue("cond", rule.M365Condition);
            q.Parameters.AddWithValue("days", rule.UnusedDays);
            q.Parameters.AddWithValue("xusers", xusers);
            q.Parameters.AddWithValue("lim", limit);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var last = r.IsDBNull(6) ? (DateOnly?)null : DateOnly.FromDateTime(r.GetDateTime(6));
                var disabled = !r.IsDBNull(7) && !r.GetBoolean(7);
                rows.Add(new()
                {
                    ["conn"] = r.GetGuid(0), ["uid"] = r.GetString(1), ["sku"] = r.GetString(2), ["part"] = r.GetString(3), ["user"] = r.GetString(4),
                    ["email"] = r.GetString(5), ["last"] = last,
                    ["reason"] = disabled ? "Account disabled" : last is null ? "Never signed in" : $"No sign-in for {rule.UnusedDays}+ days (last {last:yyyy-MM-dd})",
                });
            }
        }

        var auto = new List<long>();
        foreach (var row in rows)
        {
            await using var ins = new NpgsqlCommand("""
                INSERT INTO zentriq.sam_reclaim_items (rule_id, product_id, source, asset_id, software, version, connection_id, cloud_user_id, sku_id, sku_part,
                                                       user_name, user_email, last_used, reason, state)
                VALUES (@r, @p, @src, @a, @sw, @v, @c, @u, @k, @kp, @un, @ue, @lu, @why, @st)
                ON CONFLICT DO NOTHING RETURNING id
                """, conn, tx);
            ins.Parameters.AddWithValue("r", rule.Id);
            ins.Parameters.AddWithValue("p", rule.ProductId);
            ins.Parameters.AddWithValue("src", rule.Source);
            ins.Parameters.Add(N("a", NpgsqlDbType.Uuid, row.GetValueOrDefault("asset")));
            ins.Parameters.Add(N("sw", NpgsqlDbType.Text, row.GetValueOrDefault("software")));
            ins.Parameters.Add(N("v", NpgsqlDbType.Text, row.GetValueOrDefault("version")));
            ins.Parameters.Add(N("c", NpgsqlDbType.Uuid, row.GetValueOrDefault("conn")));
            ins.Parameters.Add(N("u", NpgsqlDbType.Text, row.GetValueOrDefault("uid")));
            ins.Parameters.Add(N("k", NpgsqlDbType.Text, row.GetValueOrDefault("sku")));
            ins.Parameters.Add(N("kp", NpgsqlDbType.Text, row.GetValueOrDefault("part")));
            ins.Parameters.Add(N("un", NpgsqlDbType.Text, row.GetValueOrDefault("user")));
            ins.Parameters.Add(N("ue", NpgsqlDbType.Text, row.GetValueOrDefault("email")));
            ins.Parameters.Add(N("lu", NpgsqlDbType.Date, row.GetValueOrDefault("last")));
            ins.Parameters.AddWithValue("why", (string)row["reason"]!);
            ins.Parameters.AddWithValue("st", state);
            if (await ins.ExecuteScalarAsync(ct) is long id && rule.Mode == "automatic") auto.Add(id);
        }
        await using (var upd = new NpgsqlCommand("UPDATE zentriq.sam_reclaim_rules SET last_run_at = now(), last_found = @n WHERE id = @r", conn, tx))
        {
            upd.Parameters.AddWithValue("r", rule.Id);
            upd.Parameters.AddWithValue("n", rows.Count);
            await upd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return (rule.Mode == "preview" ? 0 : rows.Count, auto);
    }

    private static NpgsqlParameter N(string name, NpgsqlDbType type, object? value) => new(name, type) { Value = value ?? DBNull.Value };

    // ---- chosen in the console --------------------------------------------------------------------------------------

    /// <summary>
    /// Reclaims the product's installations on the chosen devices (product page › Reclaim): approved at once, the users are told
    /// and the software is removed after <paramref name="noticeDays"/> unless it is used. Returns (added, skipped with reasons).
    /// </summary>
    public async Task<(List<long> Ids, List<string> Skipped)> AddChosenAsync(Guid productId, IReadOnlyCollection<Guid> assetIds, int noticeDays, string by, CancellationToken ct,
        string? replacement = null)
    {
        var ids = new List<long>(); var skipped = new List<string>();
        await using var q = ds.CreateCommand($$"""
            WITH p AS (SELECT * FROM zentriq.sam_products WHERE id = @pid AND kind = 'installed'),
            {{LicenseCompliance.InstallsCte}},
            {{LicenseCompliance.UsageCte}}
            SELECT a.id, COALESCE(a.hostname, host(a.primary_ip)), i.software, i.version, u.last_used,
                   NULLIF(d.document #>> '{users,loggedOn}', ''), NULLIF(btrim(lc.assigned_email), ''),
                   EXISTS (SELECT 1 FROM zentriq.sam_reclaim_items x WHERE x.product_id = @pid AND x.asset_id = a.id AND x.state IN ('candidate','notified','reclaiming'))
              FROM zentriq.assets a
              LEFT JOIN inst i ON i.asset_id = a.id
              LEFT JOIN used_by u ON u.asset_id = a.id
              LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = a.id
              LEFT JOIN zentriq.asset_lifecycle lc ON lc.asset_id = a.id
             WHERE a.id = ANY (@ids)
            """);
        q.Parameters.AddWithValue("pid", productId);
        q.Parameters.AddWithValue("ids", assetIds.ToArray());
        q.Parameters.AddWithValue("days", 30);
        var rows = new List<(Guid Asset, string Host, string Software, string? Version, DateOnly? Last, string? User, string? Email)>();
        await using (var r = await q.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var host = r.GetString(1);
                if (r.IsDBNull(2)) { skipped.Add($"{host}: not installed"); continue; }
                if (r.GetBoolean(7)) { skipped.Add($"{host}: already being reclaimed"); continue; }
                if (r.GetString(2).Contains("Zentriq", StringComparison.OrdinalIgnoreCase)) { skipped.Add($"{host}: needed to manage the device"); continue; }
                rows.Add((r.GetGuid(0), host, r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : DateOnly.FromDateTime(r.GetDateTime(4)), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
            }
        foreach (var x in rows)
        {
            await using var ins = ds.CreateCommand("""
                INSERT INTO zentriq.sam_reclaim_items (product_id, source, asset_id, software, version, user_name, user_email, last_used, reason, purpose, replacement, state, decided_by)
                VALUES (@p, 'installed', @a, @sw, @v, @un, @ue, @lu, @why, @pu, @rp, 'candidate', @by)
                ON CONFLICT DO NOTHING RETURNING id
                """);
            ins.Parameters.AddWithValue("p", productId);
            ins.Parameters.AddWithValue("a", x.Asset);
            ins.Parameters.AddWithValue("sw", x.Software);
            ins.Parameters.Add(N("v", NpgsqlDbType.Text, x.Version));
            ins.Parameters.Add(N("un", NpgsqlDbType.Text, x.User));
            ins.Parameters.Add(N("ue", NpgsqlDbType.Text, x.Email));
            ins.Parameters.Add(N("lu", NpgsqlDbType.Date, x.Last));
            ins.Parameters.AddWithValue("why", replacement is not null ? $"Retired by {by}: {replacement} is the standard"
                : $"Chosen by {by}" + (x.Last is { } l ? $" (last used {l:yyyy-MM-dd})" : ""));
            ins.Parameters.AddWithValue("pu", replacement is null ? "unused" : "retire");
            ins.Parameters.Add(N("rp", NpgsqlDbType.Text, replacement));
            ins.Parameters.AddWithValue("by", by);
            if (await ins.ExecuteScalarAsync(ct) is long id) ids.Add(id);
        }
        if (ids.Count > 0) await ApproveAsync(ids, noticeDays, by, ct);
        return (ids, skipped);
    }

    // ---- approving: tell the user, start the grace period --------------------------------------------------------------

    /// <summary>Approves candidates (or retries failed items): the user is told and the removal is due after the notice period.</summary>
    public async Task<int> ApproveAsync(IReadOnlyCollection<long> ids, int? noticeDays, string by, CancellationToken ct)
    {
        var items = new List<(long Id, string Source, Guid? Asset, string? Software, string? User, string? Email, int Days, string Product, string? Replacement)>();
        await using (var q = ds.CreateCommand("""
            UPDATE zentriq.sam_reclaim_items x
               SET state = 'notified', notified_at = now(), detail = NULL, action_id = NULL, decided_by = @by, updated_at = now(),
                   due_at = now() + make_interval(days => COALESCE(@nd, (SELECT r.notice_days FROM zentriq.sam_reclaim_rules r WHERE r.id = x.rule_id), 7))
             WHERE x.id = ANY (@ids) AND x.state IN ('candidate','failed')
            RETURNING x.id, x.source, x.asset_id, x.software, x.user_name, x.user_email,
                      GREATEST(ceil(EXTRACT(epoch FROM x.due_at - now()) / 86400), 0)::int, (SELECT p.name FROM zentriq.sam_products p WHERE p.id = x.product_id), x.replacement
            """))
        {
            q.Parameters.AddWithValue("ids", ids.ToArray());
            q.Parameters.Add(N("nd", NpgsqlDbType.Integer, noticeDays));
            q.Parameters.AddWithValue("by", by);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                items.Add((r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetInt32(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8)));
        }
        SmtpSettings? smtp = null;
        foreach (var it in items)
        {
            var told = new List<string>();
            if (it.Source == "installed" && it.Asset is { } asset)
            {
                var text = NoticeText(it.Software ?? it.Product, it.Days, it.Replacement);
                if (await QueueNoticeAsync(asset, text, it.User, ct)) told.Add("device notice" + (it.User is null ? "" : $" to {it.User}"));
                if (it.Email is { } to)
                {
                    smtp ??= await mail.LoadAsync(ct);
                    if (MailService.IsUsable(smtp))
                    {
                        try
                        {
                            await mail.SendAsync(smtp, to, $"{it.Software ?? it.Product} will be removed from your computer", text + "\n\nThis message was sent by Zentriq for your IT team.", null, ct);
                            told.Add("e-mail to " + to);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { told.Add($"e-mail to {to} failed: {ex.Message}"); }
                    }
                }
            }
            await using var upd = ds.CreateCommand("UPDATE zentriq.sam_reclaim_items SET notice = @n WHERE id = @id");
            upd.Parameters.AddWithValue("id", it.Id);
            upd.Parameters.AddWithValue("n", it.Source == "m365" ? "Not told (inactive or disabled account)"
                : told.Count == 0 ? "Nobody could be told (no tray on this device, no custodian e-mail)" : string.Join("; ", told));
            await upd.ExecuteNonQueryAsync(ct);
        }
        // Console decisions are audited by the API with the signed-in user; automatic ones here.
        if (items.Count > 0 && by == "automatic")
            await audit.WriteAsync(AuditActor.System("reclamation"), "licenses.reclaim_approve", $"{items.Count} licence(s)",
                detail: new { automatic = true, items = items.Select(i => i.Id) }, ct: ct);
        return items.Count;
    }

    /// <summary>The message the user sees on the device.</summary>
    public static string NoticeText(string software, int days, string? replacement = null) => replacement is not null
        ? $"IT has chosen {replacement} as the standard and is removing {software} from this computer{(days <= 0 ? "" : $" in {days} day(s)")}. Please use {replacement} instead; contact IT if you need {software} for your work."
        : days <= 0
        ? $"IT is removing {software} from this computer because it has not been used, so its licence can be used by someone else. Contact IT if you need it back."
        : $"{software} has not been used on this computer for a while. IT will remove it in {days} day(s) so its licence can be used by someone else. If you still need it, just open it before then and it will be kept.";

    /// <summary>A message for the signed-in user, shown by a Windows agent that can (capability user-notice).</summary>
    private async Task<bool> QueueNoticeAsync(Guid asset, string text, string? user, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.asset_actions (asset_id, agent_id, channel, kind, target, argument, operation)
            SELECT @a, r.id, 'agent', 'notice', @t, @u, 'show'
              FROM zentriq.agent_registrations r
             WHERE r.asset_id = @a AND r.status = 'active' AND 'user-notice' = ANY (r.capabilities)
             ORDER BY r.last_checkin_at DESC NULLS LAST LIMIT 1
            """);
        cmd.Parameters.AddWithValue("a", asset);
        cmd.Parameters.AddWithValue("t", text);
        cmd.Parameters.Add(N("u", NpgsqlDbType.Text, user));
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    // ---- following up --------------------------------------------------------------------------------------------------

    private async Task<(int Kept, int Started, int Reclaimed, int Failed, int Cancelled)> AdvanceAsync(CancellationToken ct)
    {
        int kept = 0, started = 0, reclaimed = 0, failed = 0, cancelled = 0;

        // Installed: no longer installed → cancelled; used since the user was told → kept.
        await using (var cmd = ds.CreateCommand($$"""
            WITH x AS (SELECT * FROM zentriq.sam_reclaim_items WHERE source = 'installed' AND state IN ('candidate','notified')),
            p AS (SELECT * FROM zentriq.sam_products WHERE id IN (SELECT product_id FROM x)),
            {{LicenseCompliance.InstallsCte}},
            {{LicenseCompliance.UsageCte}},
            gone AS (
              UPDATE zentriq.sam_reclaim_items t SET state = 'cancelled', detail = 'No longer installed', updated_at = now()
                FROM x WHERE t.id = x.id AND NOT EXISTS (SELECT 1 FROM inst i WHERE i.product_id = x.product_id AND i.asset_id = x.asset_id)
              RETURNING t.id),
            back AS (
              UPDATE zentriq.sam_reclaim_items t SET state = 'kept', detail = 'Used again on ' || u.last_used::text, updated_at = now()
                FROM x JOIN used_by u ON u.product_id = x.product_id AND u.asset_id = x.asset_id
               WHERE t.id = x.id AND x.purpose = 'unused' AND u.last_used >= COALESCE(x.notified_at, x.created_at)::date AND NOT EXISTS (SELECT 1 FROM gone WHERE gone.id = x.id)
              RETURNING t.id)
            SELECT (SELECT count(*) FROM gone), (SELECT count(*) FROM back)
            """))
        {
            cmd.Parameters.AddWithValue("days", 30);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct)) { cancelled += (int)r.GetInt64(0); kept += (int)r.GetInt64(1); }
        }
        // Microsoft 365: licence gone → cancelled; signed in since → kept.
        await using (var cmd = ds.CreateCommand("""
            WITH x AS (SELECT * FROM zentriq.sam_reclaim_items WHERE source = 'm365' AND state IN ('candidate','notified')),
            gone AS (
              UPDATE zentriq.sam_reclaim_items t SET state = 'cancelled', detail = 'The user no longer has this licence', updated_at = now()
                FROM x WHERE t.id = x.id AND NOT EXISTS (SELECT 1 FROM zentriq.sam_cloud_users u WHERE u.connection_id = x.connection_id AND u.user_id = x.cloud_user_id AND x.sku_id = ANY (u.skus))
              RETURNING t.id),
            back AS (
              UPDATE zentriq.sam_reclaim_items t SET state = 'kept', detail = 'Signed in again on ' || u.last_sign_in::date::text, updated_at = now()
                FROM x JOIN zentriq.sam_cloud_users u ON u.connection_id = x.connection_id AND u.user_id = x.cloud_user_id
               WHERE t.id = x.id AND x.state = 'notified' AND COALESCE(u.account_enabled, true) AND u.last_sign_in > x.notified_at
                 AND NOT EXISTS (SELECT 1 FROM gone WHERE gone.id = x.id)
              RETURNING t.id)
            SELECT (SELECT count(*) FROM gone), (SELECT count(*) FROM back)
            """))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct)) { cancelled += (int)r.GetInt64(0); kept += (int)r.GetInt64(1); }
        }

        // Due: start the removal.
        var due = new List<(long Id, string Source, Guid? Asset, string? Software, string? Version, Guid? Conn, string? Uid, string? Sku)>();
        await using (var q = ds.CreateCommand("""
            SELECT id, source, asset_id, software, version, connection_id, cloud_user_id, sku_id FROM zentriq.sam_reclaim_items
             WHERE state = 'notified' AND due_at <= now() ORDER BY due_at LIMIT 500
            """))
        await using (var r = await q.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                due.Add((r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetGuid(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7)));
        foreach (var d in due)
        {
            if (d.Source == "installed")
            {
                await using var cmd = ds.CreateCommand("""
                    WITH ag AS (SELECT r.id FROM zentriq.agent_registrations r
                                 WHERE r.asset_id = @a AND r.status = 'active' AND 'software-uninstall' = ANY (r.capabilities)
                                 ORDER BY r.last_checkin_at DESC NULLS LAST LIMIT 1),
                    act AS (INSERT INTO zentriq.asset_actions (asset_id, agent_id, channel, kind, target, argument, operation)
                            SELECT @a, ag.id, 'agent', 'uninstall', @t, @v, 'uninstall' FROM ag RETURNING id)
                    UPDATE zentriq.sam_reclaim_items SET state = CASE WHEN (SELECT id FROM act) IS NULL THEN 'failed' ELSE 'reclaiming' END,
                           action_id = (SELECT id FROM act), updated_at = now(),
                           detail = CASE WHEN (SELECT id FROM act) IS NULL THEN 'The device has no Zentriq Agent that can uninstall software' ELSE 'Uninstall sent to the agent' END
                     WHERE id = @id AND state = 'notified'
                    RETURNING state
                    """);
                cmd.Parameters.AddWithValue("id", d.Id);
                cmd.Parameters.AddWithValue("a", d.Asset!.Value);
                cmd.Parameters.AddWithValue("t", d.Software!);
                cmd.Parameters.Add(N("v", NpgsqlDbType.Text, d.Version));
                var st = await cmd.ExecuteScalarAsync(ct) as string;
                if (st == "reclaiming") started++; else if (st == "failed") failed++;
            }
            else
            {
                await using (var mark = ds.CreateCommand("UPDATE zentriq.sam_reclaim_items SET state = 'reclaiming', updated_at = now() WHERE id = @id AND state = 'notified'"))
                {
                    mark.Parameters.AddWithValue("id", d.Id);
                    if (await mark.ExecuteNonQueryAsync(ct) == 0) continue;
                }
                try
                {
                    await m365.RemoveLicenseAsync(d.Conn!.Value, d.Uid!, d.Sku!, ct);
                    // The user's licences as Zentriq knows them, until the next sync reads them again.
                    await using var u = ds.CreateCommand("UPDATE zentriq.sam_cloud_users SET skus = array_remove(skus, @k) WHERE connection_id = @c AND user_id = @u");
                    u.Parameters.AddWithValue("k", d.Sku!); u.Parameters.AddWithValue("c", d.Conn!.Value); u.Parameters.AddWithValue("u", d.Uid!);
                    await u.ExecuteNonQueryAsync(ct);
                    if (await DoneAsync(d.Id, "Licence removed in Microsoft 365", ct)) reclaimed++;
                }
                catch (M365Exception ex) { await FailAsync(d.Id, ex.Message, ct); failed++; }
            }
        }

        // Removals the agents finished.
        var finished = new List<(long Id, string Status, string? Detail)>();
        await using (var q = ds.CreateCommand("""
            SELECT x.id, a.status, a.detail FROM zentriq.sam_reclaim_items x JOIN zentriq.asset_actions a ON a.id = x.action_id
             WHERE x.state = 'reclaiming' AND a.status IN ('succeeded','failed','expired')
            """))
        await using (var r = await q.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) finished.Add((r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        foreach (var f in finished)
        {
            if (f.Status == "succeeded") { if (await DoneAsync(f.Id, f.Detail ?? "Uninstalled", ct)) reclaimed++; }
            else { await FailAsync(f.Id, f.Status == "expired" ? "The device did not pick up the uninstall in time (offline?)" : f.Detail ?? "The uninstall failed", ct); failed++; }
        }
        return (kept, started, reclaimed, failed, cancelled);
    }

    /// <summary>Reclaimed: the value saved and the device's allocations of the product released.</summary>
    private async Task<bool> DoneAsync(long id, string detail, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            WITH c AS (SELECT l.unit_cost, l.currency FROM zentriq.sam_licenses l JOIN zentriq.sam_reclaim_items x ON x.product_id = l.product_id
                        WHERE x.id = @id AND l.status = 'active' AND l.unit_cost IS NOT NULL
                        ORDER BY l.end_date DESC NULLS LAST, l.created_at DESC LIMIT 1),
            done AS (UPDATE zentriq.sam_reclaim_items SET state = 'reclaimed', reclaimed_at = now(), updated_at = now(), detail = @d,
                            unit_cost = (SELECT unit_cost FROM c), currency = (SELECT currency FROM c)
                      WHERE id = @id AND state = 'reclaiming' RETURNING product_id, asset_id),
            freed AS (DELETE FROM zentriq.sam_allocations s USING zentriq.sam_licenses l, done
                       WHERE l.id = s.license_id AND l.product_id = done.product_id AND s.asset_id = done.asset_id RETURNING s.id)
            SELECT (SELECT count(*) FROM done)
            """);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("d", detail.Length > 1000 ? detail[..1000] : detail);
        return (long)(await cmd.ExecuteScalarAsync(ct))! > 0;
    }

    private async Task FailAsync(long id, string detail, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("UPDATE zentriq.sam_reclaim_items SET state = 'failed', detail = @d, updated_at = now() WHERE id = @id AND state IN ('notified','reclaiming')");
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("d", detail.Length > 1000 ? detail[..1000] : detail);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- decisions from the console ------------------------------------------------------------------------------------

    /// <summary>exclude (never again for this device or user), include (undo an exclusion), cancel (stop a pending removal).</summary>
    public async Task<int> DecideAsync(string action, IReadOnlyCollection<long> ids, string by, CancellationToken ct)
    {
        var (from, to, detail) = action switch
        {
            "exclude" => (new[] { "preview", "candidate", "notified", "failed" }, "excluded", $"Excluded by {by}"),
            "include" => (new[] { "excluded" }, "cancelled", $"Exclusion removed by {by}"),
            "cancel" => (new[] { "candidate", "notified", "failed" }, "cancelled", $"Cancelled by {by}"),
            _ => throw new ArgumentException("Unknown action.", nameof(action)),
        };
        await using var cmd = ds.CreateCommand("""
            UPDATE zentriq.sam_reclaim_items SET state = @to, detail = @d, decided_by = @by, updated_at = now()
             WHERE id = ANY (@ids) AND state = ANY (@from)
            """);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        cmd.Parameters.AddWithValue("from", from);
        cmd.Parameters.AddWithValue("to", to);
        cmd.Parameters.AddWithValue("d", detail);
        cmd.Parameters.AddWithValue("by", by);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Validation of a rule (null = valid): the field and the message.</summary>
    public static (string Field, string Message)? Validate(string? name, string? mode, string? source, Guid? productId, int? unusedDays, string? m365Condition, int? noticeDays, int? maxPerRun)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120) return ("name", "Enter a name (up to 120 characters).");
        if (mode is not ("preview" or "approve" or "automatic")) return ("mode", "Choose preview, approve first or automatic.");
        if (source is not ("installed" or "m365")) return ("source", "Choose installed software or Microsoft 365.");
        if (productId is null || productId == Guid.Empty) return ("productId", "Choose the software product.");
        if (unusedDays is not (>= 14 and <= 730)) return ("unusedDays", "Choose 14 to 730 days.");
        if (source == "m365" && m365Condition is not ("inactive" or "disabled" or "either")) return ("m365Condition", "Choose inactive, disabled or either.");
        if (noticeDays is not (>= 0 and <= 60)) return ("noticeDays", "Choose 0 to 60 days.");
        if (maxPerRun is not (>= 1 and <= 1000)) return ("maxPerRun", "Choose 1 to 1000.");
        return null;
    }
}
