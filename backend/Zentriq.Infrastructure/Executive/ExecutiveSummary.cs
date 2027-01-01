using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Domain;
using Zentriq.Infrastructure.Configuration;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Licenses;
using Zentriq.Infrastructure.Mail;
using Zentriq.Infrastructure.Patches;

namespace Zentriq.Infrastructure.Executive;

/// <summary>A key figure of the executive summary: how it is measured, who may see it and where it comes from.</summary>
public sealed record KpiDef(string Key, string Label, string Area, string Unit, bool HigherIsBetter, string Module, string Permission, string Link, string Description,
    Func<NpgsqlConnection, DeviceFilter, CancellationToken, Task<KpiValue>> Compute);

/// <summary>A measured value (null: nothing to measure yet), a line of context and, for money, its currency.</summary>
public sealed record KpiValue(decimal? Value, string? Detail, string? Currency = null);

public sealed record Goal(string Kpi, decimal Target, DateOnly? DueDate, string? Owner, string? Note, DateTimeOffset UpdatedAt, string? UpdatedBy);

public sealed class ExecutiveSettings
{
    public bool MonthlyEmail { get; set; }
    public List<string> Recipients { get; set; } = [];
    /// <summary>Month (yyyy-MM) of the last monthly e-mail.</summary>
    public string? LastSent { get; set; }
}

/// <summary>
/// Executive summary (build 164): key figures across the product — agent coverage, patch compliance, critical
/// vulnerabilities and remediation on time, security score, licence compliance and reclaimed licences, warranty coverage,
/// refresh and missing assets, equipment requests — each with an optional goal (target, due date, owner) and its trend
/// (kpi_snapshots: one value per day, taken every hour by the worker).
/// </summary>
public static class ExecutiveSummary
{
    public const string SettingsKey = "executive.settings";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly string[] Areas = ["Endpoints & Security", "Software & Licences", "IT Assets & Requests"];

    public static readonly IReadOnlyList<KpiDef> All =
    [
        new("agent_coverage", "Computers Managed by an Agent", "Endpoints & Security", "%", true, Modules.Inventory, Permissions.AssetsView, "/agents",
            "Computers and servers in the inventory that have an active Zentriq Agent (inventory, patching, remote actions).", AgentCoverageAsync),
        new("patch_compliance", "Devices Without Missing Security Updates", "Endpoints & Security", "%", true, Modules.Patch, Permissions.PatchView, "/modules/patch",
            "Devices scanned for updates that miss no critical or security update.", PatchComplianceAsync),
        new("critical_vulns", "Open Critical Vulnerabilities", "Endpoints & Security", "count", false, Modules.Vulnerability, Permissions.VulnView, "/vulnerabilities?tab=findings",
            "Open findings of critical severity on devices in use.", CriticalVulnsAsync),
        new("vuln_sla", "Vulnerabilities Fixed on Time", "Endpoints & Security", "%", true, Modules.Vulnerability, Permissions.VulnView, "/vulnerabilities",
            "Findings fixed in the last 90 days that were fixed before their due date.", VulnSlaAsync),
        new("security_score", "Average Security Score", "Endpoints & Security", "score", true, Modules.Configuration, Permissions.SecurityView, "/security",
            "Average score of the devices against the security baseline (0–100).", SecurityScoreAsync),
        new("license_compliance", "Software Products Licensed", "Software & Licences", "%", true, Modules.Licenses, Permissions.LicensesView, "/modules/licenses?tab=products",
            "Licensed software products with enough licences for what is in use (not under-licensed, not unlicensed).", LicenseComplianceAsync),
        new("reclaim_savings", "Saved by Reclaiming Licences (12 Months)", "Software & Licences", "money", true, Modules.Licenses, Permissions.LicensesView, "/modules/licenses?tab=reclaim",
            "Value of the unused licences taken back in the last 12 months (licence unit costs).", ReclaimSavingsAsync),
        new("warranty_coverage", "IT Assets Under Warranty", "IT Assets & Requests", "%", true, Modules.Lifecycle, Permissions.LifecycleView, "/lifecycle?tab=assets&warranty=expired",
            "Laptops, desktops, mobiles, servers, network devices and printers in use or in stock whose warranty has not ended.", WarrantyCoverageAsync),
        new("refresh_due", "Devices Due for Refresh", "IT Assets & Requests", "count", false, Modules.Lifecycle, Permissions.LifecycleView, "/lifecycle?tab=refresh",
            "IT assets in use or in stock past their refresh age, or with an operating system out of support.", RefreshDueAsync),
        new("missing_assets", "Missing IT Assets", "IT Assets & Requests", "count", false, Modules.Lifecycle, Permissions.LifecycleView, "/lifecycle?tab=assets&stage=missing",
            "IT assets not seen for the configured days, lost or stolen.", MissingAsync),
        new("request_days", "Days to Fulfil Equipment Requests", "IT Assets & Requests", "days", false, Modules.Lifecycle, Permissions.LifecycleView, "/lifecycle?tab=requests",
            "Average days from request to hand-over, for requests handed over in the last 90 days.", RequestDaysAsync),
        new("requests_from_stock", "Requests Fulfilled from Stock", "IT Assets & Requests", "%", true, Modules.Lifecycle, Permissions.LifecycleView, "/lifecycle?tab=requests",
            "Requests handed over in the last 90 days that never had to wait for stock.", FromStockAsync),
    ];

    /// <summary>Figures about licences, which belong to no device: a device filter does not apply to them.</summary>
    public static readonly IReadOnlySet<string> NotByDevice = new HashSet<string> { "license_compliance", "reclaim_savings" };

    public static KpiDef? Find(string key) => All.FirstOrDefault(k => k.Key == key);

    // ---- goal status -------------------------------------------------------------------------------------------------------

    /// <summary>How close a value is to its goal: "met", "close" (within 5 points for percentages and scores, 10 % of the
    /// target otherwise, at least 1) or "behind"; "none" without a goal or a value.</summary>
    public static string Status(decimal? value, decimal? target, bool higherIsBetter, string unit)
    {
        if (value is not { } v || target is not { } t) return "none";
        var tol = unit is "%" or "score" ? 5m : Math.Max(1m, Math.Abs(t) * 0.1m);
        if (higherIsBetter) return v >= t ? "met" : v >= t - tol ? "close" : "behind";
        return v <= t ? "met" : v <= t + tol ? "close" : "behind";
    }

    public static string? ValidateGoal(KpiDef def, decimal target, DateOnly? due, string? owner)
    {
        if (def.Unit is "%" && target is < 0 or > 100) return "Enter a percentage from 0 to 100.";
        if (def.Unit is "score" && target is < 0 or > 100) return "Enter a score from 0 to 100.";
        if (target < 0) return "The target cannot be negative.";
        if (owner is { Length: > 120 }) return "The owner can have at most 120 characters.";
        if (due is { } d && d.Year is < 2000 or > 2100) return "Enter a valid due date.";
        return null;
    }

    public static string Format(decimal? value, string unit, string? currency = null) => value is not { } v ? "—" : unit switch
    {
        "%" => v.ToString("0.#", CultureInfo.InvariantCulture) + " %",
        "score" => v.ToString("0", CultureInfo.InvariantCulture),
        "days" => v.ToString("0.#", CultureInfo.InvariantCulture) + " days",
        "money" => (currency is null ? "" : currency + " ") + v.ToString("#,0", CultureInfo.InvariantCulture),
        _ => v.ToString("#,0", CultureInfo.InvariantCulture),
    };

    // ---- measuring -------------------------------------------------------------------------------------------------------------

    public static async Task<Dictionary<string, KpiValue>> MeasureAsync(NpgsqlConnection conn, IEnumerable<KpiDef> defs, CancellationToken ct, DeviceFilter? filter = null)
    {
        var values = new Dictionary<string, KpiValue>();
        foreach (var d in defs)
        {
            try { values[d.Key] = await d.Compute(conn, filter ?? DeviceFilter.None, ct); }
            catch (PostgresException ex) { values[d.Key] = new KpiValue(null, "Could not be measured: " + ex.MessageText); }
        }
        return values;
    }

    /// <summary>Stores today's value of every key figure (one row per figure and day; later runs the same day replace it).</summary>
    public static async Task<int> SnapshotAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        var values = await MeasureAsync(conn, All, ct);
        foreach (var (k, v) in values)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO zentriq.kpi_snapshots (kpi, day, value, at) VALUES (@k, current_date, @v, now())
                ON CONFLICT (kpi, day) DO UPDATE SET value = EXCLUDED.value, at = now()
                """, conn);
            cmd.Parameters.AddWithValue("k", k);
            cmd.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Numeric) { Value = (object?)v.Value ?? DBNull.Value });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var old = new NpgsqlCommand("DELETE FROM zentriq.kpi_snapshots WHERE day < current_date - 1100", conn)) await old.ExecuteNonQueryAsync(ct);
        return values.Count;
    }

    public sealed record Trend(List<(string Month, decimal? Value)> Months, decimal? MonthAgo);

    /// <summary>Per figure: the last value of each of the last 12 months, and the value of 30 days ago.</summary>
    public static async Task<Dictionary<string, Trend>> TrendsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var result = All.ToDictionary(k => k.Key, _ => new Trend([], null));
        await using (var cmd = new NpgsqlCommand("""
            SELECT DISTINCT ON (kpi, date_trunc('month', day)) kpi, to_char(day, 'YYYY-MM'), value
              FROM zentriq.kpi_snapshots WHERE day > (date_trunc('month', current_date) - interval '11 months')::date
             ORDER BY kpi, date_trunc('month', day), day DESC
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                if (result.TryGetValue(r.GetString(0), out var t)) t.Months.Add((r.GetString(1), r.IsDBNull(2) ? null : r.GetDecimal(2)));
        await using (var cmd = new NpgsqlCommand("""
            SELECT DISTINCT ON (kpi) kpi, value FROM zentriq.kpi_snapshots WHERE day <= current_date - 30 AND day > current_date - 60 ORDER BY kpi, day DESC
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                if (result.TryGetValue(r.GetString(0), out var t)) result[r.GetString(0)] = t with { MonthAgo = r.IsDBNull(1) ? null : r.GetDecimal(1) };
        return result;
    }

    public static async Task<Dictionary<string, Goal>> GoalsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var goals = new Dictionary<string, Goal>();
        await using var cmd = new NpgsqlCommand("SELECT kpi, target, due_date, owner, note, updated_at, updated_by FROM zentriq.exec_goals", conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            goals[r.GetString(0)] = new Goal(r.GetString(0), r.GetDecimal(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetString(6));
        return goals;
    }

    public static async Task<ExecutiveSettings> SettingsAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"SELECT value::text FROM zentriq.system_settings WHERE key = '{SettingsKey}'");
        return await cmd.ExecuteScalarAsync(ct) is string s ? JsonSerializer.Deserialize<ExecutiveSettings>(s, Json) ?? new() : new();
    }

    public static async Task SaveSettingsAsync(NpgsqlDataSource ds, ExecutiveSettings s, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.system_settings (key, value, updated_at) VALUES (@k, @v::jsonb, now())
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now()
            """);
        cmd.Parameters.AddWithValue("k", SettingsKey);
        cmd.Parameters.AddWithValue("v", JsonSerializer.Serialize(s, Json));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The summary as an e-mail (HTML and text): every figure of the licensed modules with its goal and status.</summary>
    public static (string Subject, string Text, string Html) Email(string organisation, DateOnly asOf, IEnumerable<(KpiDef Def, KpiValue Value, Goal? Goal, decimal? MonthAgo)> rows, string? link)
    {
        var subject = $"Executive summary — {organisation} — {asOf:MMMM yyyy}";
        var text = new StringBuilder($"{subject}\n\n");
        var html = new StringBuilder();
        html.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;color:#0e2a36\">");
        html.Append($"<h2 style=\"margin:0 0 4px\">Executive summary</h2><div style=\"color:#5a6a76;margin-bottom:14px\">{WebUtility.HtmlEncode(organisation)} · {asOf:d MMMM yyyy}</div>");
        foreach (var area in Areas)
        {
            var list = rows.Where(r => r.Def.Area == area).ToList();
            if (list.Count == 0) continue;
            text.Append($"{area}\n");
            html.Append($"<h3 style=\"margin:18px 0 6px\">{WebUtility.HtmlEncode(area)}</h3><table style=\"border-collapse:collapse;width:100%;font-size:13px\">");
            html.Append("<tr style=\"background:#f4f7f9;text-align:left\"><th style=\"padding:6px\">Figure</th><th style=\"padding:6px\">Now</th><th style=\"padding:6px\">30 days ago</th><th style=\"padding:6px\">Goal</th><th style=\"padding:6px\">Status</th></tr>");
            foreach (var (def, v, goal, ago) in list)
            {
                var st = Status(v.Value, goal?.Target, def.HigherIsBetter, def.Unit);
                var label = st switch { "met" => "Met", "close" => "Close", "behind" => "Behind", _ => goal is null ? "No goal" : "Not measured" };
                var color = st switch { "met" => "#1a7f4b", "close" => "#b7791f", "behind" => "#c0392b", _ => "#5a6a76" };
                var goalText = goal is null ? "—" : (def.HigherIsBetter ? "≥ " : "≤ ") + Format(goal.Target, def.Unit, v.Currency) + (goal.DueDate is { } d ? $" by {d:d MMM yyyy}" : "") + (goal.Owner is { } o ? $" · {o}" : "");
                text.Append($"  {def.Label}: {Format(v.Value, def.Unit, v.Currency)} (goal {goalText}; {label})\n");
                html.Append($"<tr style=\"border-top:1px solid #dce4e9\"><td style=\"padding:6px\">{WebUtility.HtmlEncode(def.Label)}<div style=\"color:#5a6a76;font-size:11px\">{WebUtility.HtmlEncode(v.Detail ?? "")}</div></td>")
                    .Append($"<td style=\"padding:6px\"><b>{WebUtility.HtmlEncode(Format(v.Value, def.Unit, v.Currency))}</b></td>")
                    .Append($"<td style=\"padding:6px\">{WebUtility.HtmlEncode(Format(ago, def.Unit, v.Currency))}</td>")
                    .Append($"<td style=\"padding:6px\">{WebUtility.HtmlEncode(goalText)}</td>")
                    .Append($"<td style=\"padding:6px;color:{color};font-weight:600\">{label}</td></tr>");
            }
            html.Append("</table>");
            text.Append('\n');
        }
        if (link is not null)
        {
            html.Append($"<p style=\"margin-top:18px\"><a href=\"{WebUtility.HtmlEncode(link)}\">Open the executive summary in Zentriq</a></p>");
            text.Append($"Open in Zentriq: {link}\n");
        }
        html.Append("<p style=\"color:#5a6a76;font-size:11px\">Sent by Zentriq every month. Change the recipients under Executive Summary › E-mail.</p></div>");
        return (subject, text.ToString(), html.ToString());
    }

    /// <summary>Sends the summary (figures of the licensed modules) to the recipients. Needs working e-mail (SMTP).</summary>
    public static async Task<int> SendAsync(NpgsqlDataSource ds, MailService mail, ZentriqOptions options, Func<string, bool> moduleEnabled,
        IReadOnlyList<string> recipients, CancellationToken ct)
    {
        var smtp = await mail.LoadAsync(ct);
        if (!MailService.IsUsable(smtp)) throw new InvalidOperationException("E-mail is not set up yet (System Settings › E-mail).");
        if (recipients.Count == 0) throw new InvalidOperationException("Add at least one recipient.");
        await using var conn = await ds.OpenConnectionAsync(ct);
        var defs = All.Where(d => moduleEnabled(d.Module)).ToList();
        var values = await MeasureAsync(conn, defs, ct);
        var goals = await GoalsAsync(conn, ct);
        var trends = await TrendsAsync(conn, ct);
        string org;
        await using (var c = new NpgsqlCommand("SELECT name FROM zentriq.organizations ORDER BY created_at LIMIT 1", conn))
            org = await c.ExecuteScalarAsync(ct) as string ?? "Zentriq";
        var console = string.IsNullOrWhiteSpace(smtp.ConsoleUrl)
            ? $"https://{options.Https.HostName}{(options.Https.Port == 443 ? "" : $":{options.Https.Port}")}"
            : smtp.ConsoleUrl.TrimEnd('/');
        var (subject, text, html) = Email(org, DateOnly.FromDateTime(DateTime.Now),
            defs.Select(d => (d, values[d.Key], goals.GetValueOrDefault(d.Key), trends[d.Key].MonthAgo)), console + "/executive");
        foreach (var to in recipients) await mail.SendAsync(smtp, to, subject, text, html, ct);
        return recipients.Count;
    }

    // ---- the figures -----------------------------------------------------------------------------------------------------------

    private static async Task<(long A, long B, decimal? C)> RowAsync(NpgsqlConnection conn, DeviceFilter f, string sql, CancellationToken ct)
    {
        await using var cmd = f.Apply(new NpgsqlCommand(sql, conn));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return (r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0)), r.FieldCount > 1 && !r.IsDBNull(1) ? Convert.ToInt64(r.GetValue(1)) : 0,
            r.FieldCount > 2 && !r.IsDBNull(2) ? Convert.ToDecimal(r.GetValue(2)) : null);
    }

    private static decimal? Pct(long part, long whole) => whole == 0 ? null : Math.Round(100m * part / whole, 1);

    private static async Task<KpiValue> AgentCoverageAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (agents, total, _) = await RowAsync(conn, f, """
            SELECT count(*) FILTER (WHERE EXISTS (SELECT 1 FROM zentriq.agent_registrations r WHERE r.asset_id = a.id AND r.status = 'active')), count(*)
              FROM zentriq.assets a WHERE a.status = 'active' AND a.category IN ('server','endpoint')
            """, ct);
        return new(Pct(agents, total), $"{agents:#,0} of {total:#,0} computers and servers");
    }

    private static async Task<KpiValue> PatchComplianceAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (clean, scanned, _) = await RowAsync(conn, f, $"""
            WITH dev AS (
              SELECT DISTINCT a.id,
                     EXISTS (SELECT 1 FROM zentriq.asset_patches ap JOIN zentriq.patches p ON p.id = ap.patch_id
                              WHERE ap.asset_id = a.id AND ap.state IN ('missing','failed') AND (p.classification IN ('critical','security') OR p.severity IN ('critical','important'))) AS urgent
                FROM zentriq.assets a
                JOIN zentriq.agent_registrations r ON r.asset_id = a.id AND r.status = 'active' AND '{PatchStore.Capability}' = ANY(r.capabilities)
                JOIN zentriq.asset_patch_scans s ON s.asset_id = a.id AND s.ok
               WHERE a.status = 'active')
            SELECT count(*) FILTER (WHERE NOT urgent), count(*) FROM dev
            """, ct);
        return new(Pct(clean, scanned), $"{clean:#,0} of {scanned:#,0} scanned devices");
    }

    private static async Task<KpiValue> CriticalVulnsAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (critical, kev, _) = await RowAsync(conn, f, """
            SELECT count(*), count(*) FILTER (WHERE c.kev)
              FROM zentriq.vuln_findings f JOIN zentriq.vuln_cves c ON c.cve_id = f.cve_id JOIN zentriq.assets a ON a.id = f.asset_id
             WHERE a.status = 'active' AND f.status IN ('open','in_progress') AND c.severity = 'critical'
            """, ct);
        return new(critical, kev > 0 ? $"{kev:#,0} known to be exploited" : "None known to be exploited");
    }

    private static async Task<KpiValue> VulnSlaAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (onTime, fixedN, _) = await RowAsync(conn, f, """
            SELECT count(*) FILTER (WHERE fixed_at <= due_at), count(*) FROM zentriq.vuln_findings
             WHERE status = 'fixed' AND fixed_at > now() - interval '90 days' AND due_at IS NOT NULL
            """, ct);
        return new(Pct(onTime, fixedN), fixedN == 0 ? "Nothing fixed in the last 90 days" : $"{onTime:#,0} of {fixedN:#,0} fixed in the last 90 days");
    }

    private static async Task<KpiValue> SecurityScoreAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (devices, _, avg) = await RowAsync(conn, f, """
            WITH b AS (SELECT id FROM zentriq.sec_baselines ORDER BY built_in DESC, enabled DESC, name LIMIT 1)
            SELECT count(s.score), 0, round(avg(s.score), 1)
              FROM zentriq.sec_scores s JOIN zentriq.assets a ON a.id = s.asset_id JOIN b ON b.id = s.baseline_id WHERE a.status = 'active'
            """, ct);
        return new(devices == 0 ? null : avg, $"{devices:#,0} devices assessed");
    }

    private static async Task<KpiValue> LicenseComplianceAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var rows = await LicenseCompliance.LoadAsync(conn, null, 25, ct);
        var judged = rows.Where(r => r.NeedsLicense && r.Status is "compliant" or "over_licensed" or "shortfall" or "unlicensed").ToList();
        var ok = judged.Count(r => r.Status is "compliant" or "over_licensed");
        return new(Pct(ok, judged.Count), judged.Count == 0 ? "No licensed products measured yet" : $"{ok} of {judged.Count} products; {judged.Count - ok} short or unlicensed");
    }

    private static async Task<KpiValue> ReclaimSavingsAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH x AS (SELECT * FROM zentriq.sam_reclaim_items WHERE state = 'reclaimed' AND reclaimed_at > now() - interval '12 months'),
            top AS (SELECT currency, sum(unit_cost) v FROM x WHERE unit_cost IS NOT NULL AND currency IS NOT NULL GROUP BY currency ORDER BY 2 DESC LIMIT 1)
            SELECT (SELECT count(*) FROM x), (SELECT currency FROM top), (SELECT v FROM top),
                   COALESCE((SELECT value #>> '{}' FROM zentriq.system_settings WHERE key = 'lifecycle.currency'), 'INR')
            """, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        var n = r.GetInt64(0);
        var currency = r.IsDBNull(1) ? r.GetString(3) : r.GetString(1);
        return new(r.IsDBNull(2) ? 0 : r.GetDecimal(2), $"{n:#,0} licence(s) reclaimed", currency);
    }

    private static async Task<KpiValue> WarrantyCoverageAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (covered, total, _) = await RowAsync(conn, f, """
            SELECT count(*) FILTER (WHERE warranty_end >= current_date), count(*) FROM zentriq.v_asset_lifecycle
             WHERE stage IN ('in_use','in_stock') AND class IN ('laptop','desktop','mobile','server','network','printer')
            """, ct);
        return new(Pct(covered, total), $"{covered:#,0} of {total:#,0} IT assets");
    }

    private static async Task<KpiValue> RefreshDueAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (due, os, _) = await RowAsync(conn, f, @"
            SELECT count(*), count(*) FILTER (WHERE v.os_name ~* '(windows (xp|vista|7|8(\.1)?|10)\b|server 20(03|08|12))')
              FROM zentriq.v_asset_lifecycle v
             WHERE v.stage IN ('in_use','in_stock') AND (v.refresh_due OR v.os_name ~* '(windows (xp|vista|7|8(\.1)?|10)\b|server 20(03|08|12))')", ct);
        return new(due, os > 0 ? $"{os:#,0} with an operating system out of support" : "Past their refresh age");
    }

    private static async Task<KpiValue> MissingAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (missing, stolen, _) = await RowAsync(conn, f, """
            SELECT count(*), count(*) FILTER (WHERE status IN ('lost','stolen')) FROM zentriq.v_asset_lifecycle WHERE stage = 'missing'
            """, ct);
        return new(missing, stolen > 0 ? $"{stolen:#,0} lost or stolen" : "Not seen recently");
    }

    private static async Task<KpiValue> RequestDaysAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (n, _, avg) = await RowAsync(conn, f, """
            SELECT count(*), 0, round(avg(extract(epoch FROM fulfilled_at - created_at) / 86400)::numeric, 1)
              FROM zentriq.equipment_requests WHERE state = 'fulfilled' AND fulfilled_at > now() - interval '90 days'
            """, ct);
        return new(n == 0 ? null : avg, n == 0 ? "Nothing handed over in the last 90 days" : $"{n:#,0} request(s) handed over in 90 days");
    }

    private static async Task<KpiValue> FromStockAsync(NpgsqlConnection conn, DeviceFilter f, CancellationToken ct)
    {
        var (fromStock, n, _) = await RowAsync(conn, f, """
            SELECT count(*) FILTER (WHERE NOT waited_for_stock), count(*) FROM zentriq.equipment_requests
             WHERE state = 'fulfilled' AND fulfilled_at > now() - interval '90 days'
            """, ct);
        return new(Pct(fromStock, n), n == 0 ? "Nothing handed over in the last 90 days" : $"{fromStock:#,0} of {n:#,0} without waiting for stock");
    }
}

/// <summary>A figure on a user's executive summary: shown in this order, wide or not, drawn as a line, columns or the number only (build 168).</summary>
public sealed record ExecLayoutItem(string Key, bool Wide, string Chart);

/// <summary>A user's executive summary layout (build 168). Figures not in <see cref="Items"/> are hidden; figures not in
/// <see cref="Seen"/> (added in later releases) appear at the end until the user saves the layout.</summary>
public sealed record ExecLayout(bool GroupByArea, int Months, List<ExecLayoutItem> Items, string[] Seen)
{
    public static readonly string[] Charts = ["line", "bar", "number"];

    public static ExecLayout Default => new(true, 12, ExecutiveSummary.All.Select(d => new ExecLayoutItem(d.Key, false, "line")).ToList(), ExecutiveSummary.All.Select(d => d.Key).ToArray());

    /// <summary>Why the layout cannot be saved (null: valid); unknown figures are dropped.</summary>
    public static string? Validate(ExecLayout? l, out ExecLayout clean)
    {
        clean = Default;
        if (l is null) return "Send a layout.";
        if (l.Months is not (3 or 6 or 12)) return "Show the trend of 3, 6 or 12 months.";
        var keys = ExecutiveSummary.All.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var items = (l.Items ?? []).Where(i => i is not null && keys.Contains(i.Key)).DistinctBy(i => i.Key).ToList();
        if (items.Any(i => !Charts.Contains(i.Chart))) return "Draw each figure as a line, columns or the number only.";
        if (items.Count == 0) return "Show at least one figure.";
        clean = new ExecLayout(l.GroupByArea, l.Months, items, keys.ToArray());
        return null;
    }
}

public static class ExecutiveLayouts
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The user's layout (null: the default), with figures added in later releases at the end.</summary>
    public static async Task<ExecLayout?> GetAsync(NpgsqlDataSource ds, Guid userId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT layout::text FROM zentriq.exec_layouts WHERE user_id = @u");
        cmd.Parameters.AddWithValue("u", userId);
        if (await cmd.ExecuteScalarAsync(ct) is not string text) return null;
        ExecLayout? l;
        try { l = JsonSerializer.Deserialize<ExecLayout>(text, Json); } catch (JsonException) { return null; }
        if (l is null || ExecLayout.Validate(l, out var clean) is not null) return null;
        var seen = (l.Seen ?? []).ToHashSet(StringComparer.Ordinal);
        var added = ExecutiveSummary.All.Where(d => !seen.Contains(d.Key) && !clean.Items.Any(i => i.Key == d.Key)).Select(d => new ExecLayoutItem(d.Key, false, "line"));
        return clean with { Items = [.. clean.Items, .. added] };
    }

    public static async Task SaveAsync(NpgsqlDataSource ds, Guid userId, ExecLayout layout, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.exec_layouts (user_id, layout, updated_at) VALUES (@u, @l::jsonb, now())
            ON CONFLICT (user_id) DO UPDATE SET layout = EXCLUDED.layout, updated_at = now()
            """);
        cmd.Parameters.AddWithValue("u", userId);
        cmd.Parameters.AddWithValue("l", JsonSerializer.Serialize(layout, Json));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task ResetAsync(NpgsqlDataSource ds, Guid userId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("DELETE FROM zentriq.exec_layouts WHERE user_id = @u");
        cmd.Parameters.AddWithValue("u", userId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
