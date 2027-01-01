using System.Net.Mail;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Configuration;
using Zentriq.Infrastructure.Executive;
using Zentriq.Infrastructure.Mail;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Executive summary (build 164):
///   GET    /executive                 the key figures the user may see (licensed module and its view permission), with goal,
///                                     status and trend (12 months, 30 days ago)
///   PUT    /executive/goals/{kpi}     set a goal (target, due date, owner, note)            settings.manage
///   DELETE /executive/goals/{kpi}     remove it                                             settings.manage
///   PUT    /executive/settings        monthly e-mail and its recipients                     settings.manage
///   POST   /executive/email           send the summary to the recipients now                settings.manage
///   POST   /executive/snapshot        record today's values now (the worker does it hourly)  settings.manage
///   PUT    /executive/layout          the user's own layout (build 168); DELETE: back to the default
/// Users whose access is limited to part of the devices see the live values of their devices only, without trends
/// and goals (those are for the whole organisation).
/// </summary>
public static class ExecutiveEndpoints
{
    public sealed record GoalBody(decimal Target, DateOnly? DueDate, string? Owner, string? Note);
    public sealed record SettingsBody(bool MonthlyEmail, string[]? Recipients);

    public static void MapExecutiveEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/executive").WithTags("Executive summary").RequireModule(Modules.Dashboards).RequireAuthorization(Permissions.DashboardView);

        g.MapGet("", async (NpgsqlDataSource ds, DeviceQuery device, RequestContext rc, CancellationToken ct) =>
        {
            var status = await rc.LicenseAsync(ct);
            var defs = ExecutiveSummary.All.Where(d => status.ModuleEnabled(d.Module) && rc.Has(d.Permission)).ToList();
            await using var conn = await ds.OpenConnectionAsync(ct);
            var values = await ExecutiveSummary.MeasureAsync(conn, defs, ct, device);
            var scoped = rc.Scoped;
            // Goals and recorded values are for the whole organisation: they say nothing about a part of the devices.
            var part = scoped || device.Filter.Active;
            Dictionary<string, Goal> goals = part ? new() : await ExecutiveSummary.GoalsAsync(conn, ct);
            Dictionary<string, ExecutiveSummary.Trend> trends = part ? new() : await ExecutiveSummary.TrendsAsync(conn, ct);
            var today = DateOnly.FromDateTime(DateTime.Now);
            var kpis = defs.Select(d =>
            {
                var v = values[d.Key];
                var goal = goals.GetValueOrDefault(d.Key);
                var st = ExecutiveSummary.Status(v.Value, goal?.Target, d.HigherIsBetter, d.Unit);
                var trend = trends.GetValueOrDefault(d.Key);
                return new
                {
                    key = d.Key, label = d.Label, area = d.Area, unit = d.Unit, higherIsBetter = d.HigherIsBetter, description = d.Description, link = d.Link,
                    value = v.Value, detail = v.Detail, currency = v.Currency,
                    goal = goal is null ? null : new { target = goal.Target, dueDate = goal.DueDate, owner = goal.Owner, note = goal.Note, updatedAt = goal.UpdatedAt, updatedBy = goal.UpdatedBy },
                    status = st, overdue = goal?.DueDate is { } due && due < today && st != "met",
                    trend = (trend?.Months ?? new List<(string Month, decimal? Value)>()).Select(m => new { month = m.Month, value = m.Value }).ToList(),
                    monthAgo = trend?.MonthAgo,
                };
            }).ToList();
            object? settings = null;
            if (rc.Has(Permissions.SettingsManage) && !scoped)
            {
                var s = await ExecutiveSummary.SettingsAsync(ds, ct);
                settings = new { s.MonthlyEmail, s.Recipients, s.LastSent };
            }
            var layout = rc.UserId is { } uid ? await ExecutiveLayouts.GetAsync(ds, uid, ct) : null;
            return Results.Ok(new { asOf = DateTimeOffset.UtcNow, scoped, areas = ExecutiveSummary.Areas, kpis, settings, hidden = ExecutiveSummary.All.Count - defs.Count,
                layout = layout ?? ExecLayout.Default, customized = layout is not null });
        });

        // Build 168: each user lays out the summary for themselves (figures, order, width, chart, grouping, months).
        g.MapPut("/layout", async (ExecLayout body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (rc.UserId is not { } uid) return Results.Unauthorized();
            if (ExecLayout.Validate(body, out var clean) is { } why) return Validation.Problem("layout", why);
            await ExecutiveLayouts.SaveAsync(ds, uid, clean, ct);
            return Results.Ok(new { layout = clean, message = "Your layout of the executive summary was saved." });
        });

        g.MapDelete("/layout", async (NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (rc.UserId is not { } uid) return Results.Unauthorized();
            await ExecutiveLayouts.ResetAsync(ds, uid, ct);
            return Results.Ok(new { layout = ExecLayout.Default, message = "The executive summary is back to the default layout." });
        });

        g.MapPut("/goals/{kpi}", async (string kpi, GoalBody b, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (rc.Scoped) return RequestContext.ScopedRefused();
            var def = ExecutiveSummary.Find(kpi);
            if (def is null) return Results.NotFound();
            var owner = string.IsNullOrWhiteSpace(b.Owner) ? null : b.Owner.Trim();
            var note = string.IsNullOrWhiteSpace(b.Note) ? null : b.Note.Trim();
            if (ExecutiveSummary.ValidateGoal(def, b.Target, b.DueDate, owner) is { } err) return Validation.Problem("target", err);
            if (note is { Length: > 500 }) return Validation.Problem("note", "The note can have at most 500 characters.");
            await using var cmd = ds.CreateCommand("""
                INSERT INTO zentriq.exec_goals (kpi, target, due_date, owner, note, updated_at, updated_by) VALUES (@k, @t, @d, @o, @n, now(), @by)
                ON CONFLICT (kpi) DO UPDATE SET target = EXCLUDED.target, due_date = EXCLUDED.due_date, owner = EXCLUDED.owner, note = EXCLUDED.note,
                       updated_at = now(), updated_by = EXCLUDED.updated_by
                """);
            cmd.Parameters.AddWithValue("k", def.Key);
            cmd.Parameters.AddWithValue("t", b.Target);
            cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Date) { Value = (object?)b.DueDate ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("o", NpgsqlDbType.Text) { Value = (object?)owner ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Text) { Value = (object?)note ?? DBNull.Value });
            cmd.Parameters.AddWithValue("by", rc.UserName);
            await cmd.ExecuteNonQueryAsync(ct);
            await rc.AuditAsync("executive.goal", def.Key, detail: new { b.Target, b.DueDate, owner });
            return Results.Ok(new { message = $"Goal saved: {def.Label} {(def.HigherIsBetter ? "≥" : "≤")} {ExecutiveSummary.Format(b.Target, def.Unit)}." });
        }).RequireAuthorization(Permissions.SettingsManage);

        g.MapDelete("/goals/{kpi}", async (string kpi, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (rc.Scoped) return RequestContext.ScopedRefused();
            await using var cmd = ds.CreateCommand("DELETE FROM zentriq.exec_goals WHERE kpi = @k");
            cmd.Parameters.AddWithValue("k", kpi);
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound();
            await rc.AuditAsync("executive.goal_delete", kpi);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.SettingsManage);

        g.MapPut("/settings", async (SettingsBody b, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (rc.Scoped) return RequestContext.ScopedRefused();
            var list = (b.Recipients ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count > 20) return Validation.Problem("recipients", "At most 20 recipients.");
            foreach (var r in list)
                if (r.Length > 254 || !MailAddress.TryCreate(r, out _)) return Validation.Problem("recipients", $"'{r}' is not an e-mail address.");
            if (b.MonthlyEmail && list.Count == 0) return Validation.Problem("recipients", "Add at least one recipient for the monthly e-mail.");
            var s = await ExecutiveSummary.SettingsAsync(ds, ct);
            s.MonthlyEmail = b.MonthlyEmail;
            s.Recipients = list;
            await ExecutiveSummary.SaveSettingsAsync(ds, s, ct);
            await rc.AuditAsync("executive.settings", null, detail: new { b.MonthlyEmail, recipients = list.Count });
            return Results.Ok(new { message = b.MonthlyEmail ? $"Saved. The summary is e-mailed on the first day of each month to {list.Count} recipient(s)." : "Saved. No monthly e-mail." });
        }).RequireAuthorization(Permissions.SettingsManage);

        g.MapPost("/email", async (NpgsqlDataSource ds, MailService mail, ZentriqOptions options, RequestContext rc, CancellationToken ct) =>
        {
            if (rc.Scoped) return RequestContext.ScopedRefused();
            var status = await rc.LicenseAsync(ct);
            var s = await ExecutiveSummary.SettingsAsync(ds, ct);
            try
            {
                var n = await ExecutiveSummary.SendAsync(ds, mail, options, status.ModuleEnabled, s.Recipients, ct);
                await rc.AuditAsync("executive.email", null, detail: new { recipients = n, manual = true });
                return Results.Ok(new { message = $"Executive summary sent to {n} recipient(s)." });
            }
            catch (InvalidOperationException ex) { return Validation.Problem("recipients", ex.Message); }
            catch (MailException ex) { return Results.Problem(statusCode: 502, title: "The e-mail could not be sent: " + ex.Message); }
        }).RequireAuthorization(Permissions.SettingsManage);

        g.MapPost("/snapshot", async (NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (rc.Scoped) return RequestContext.ScopedRefused();
            var n = await ExecutiveSummary.SnapshotAsync(ds, ct);
            return Results.Ok(new { recorded = n, message = $"Today's values of {n} figure(s) recorded." });
        }).RequireAuthorization(Permissions.SettingsManage);
    }
}
