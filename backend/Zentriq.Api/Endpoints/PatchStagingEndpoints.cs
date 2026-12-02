using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Patches;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Inventory;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Patch staging (build 152), Patch Management › Staging: the staging servers (Windows; Linux from build 158), the test
/// machines and the way of each Windows update or Linux package through download, signature or checksum check,
/// antivirus scan, testing and approval.
/// </summary>
public static class PatchStagingEndpoints
{
    public sealed record IdsBody(string[]? Ids);
    public sealed record DecideBody(string[]? Ids, string? Action, bool? FastTrack);
    public sealed record CatalogBody(string? UpdateId, string? Title, string? Kb, string? Classification, string? Product);
    public sealed record HealthBody(Guid[]? AssetIds);

    public static void MapPatchStagingEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/patches/staging").WithTags("Patch management").RequireModule(Modules.Patch).RequireAuthorization(Permissions.PatchView);

        g.MapGet("", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var settings = await StagingStore.SettingsAsync(ds, ct);
            var counts = new Dictionary<string, long>();
            await using (var cmd = ds.CreateCommand("SELECT state, count(*) FROM zentriq.patch_stage GROUP BY state"))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) counts[r.GetString(0)] = r.GetInt64(1);
            var linuxCounts = new Dictionary<string, long>();
            await using (var lc = ds.CreateCommand("SELECT s.state, count(*) FROM zentriq.patch_stage s JOIN zentriq.patches p ON p.id = s.patch_id AND p.platform = 'linux' GROUP BY s.state"))
            await using (var r = await lc.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) linuxCounts[r.GetString(0)] = r.GetInt64(1);
            return Results.Ok(new
            {
                server = await StagingStore.ServerAsync(ds, "windows", ct),
                linuxServer = await StagingStore.ServerAsync(ds, "linux", ct),
                settings,
                counts,
                linuxCounts,
                testMachines = await StagingStore.TestMachinesAsync(ds, settings, ct),
            });
        });

        g.MapPut("/server", async (StagingStore.ServerBody body, NpgsqlDataSource ds, CredentialProtector protector, RequestContext rc, CancellationToken ct) =>
        {
            if (StagingStore.Validate(body) is { } bad) return Validation.Problem(bad.Field, bad.Message);
            await using (var chk = ds.CreateCommand($"""
                SELECT COALESCE(r.platform, a.os_family), COALESCE('{StagingStore.Capability}' = ANY(r.capabilities), false), COALESCE(a.hostname, host(a.primary_ip))
                  FROM zentriq.assets a
                  LEFT JOIN LATERAL (SELECT x.platform, x.capabilities FROM zentriq.agent_registrations x WHERE x.asset_id = a.id AND x.status = 'active'
                                      ORDER BY x.last_checkin_at DESC NULLS LAST LIMIT 1) r ON true
                 WHERE a.id = @a AND a.status = 'active'
                """))
            {
                chk.Parameters.AddWithValue("a", body.AssetId);
                await using var r = await chk.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Validation.Problem("assetId", "The device was not found.");
                var os = r.IsDBNull(0) ? null : r.GetString(0);
                var family = Zentriq.Infrastructure.Deployment.AppControlStore.Family(os);
                if (body.Family == "linux")
                {
                    if (family != "linux") return Validation.Problem("assetId", "The Linux staging server must be a Linux device (a separate machine from the Windows staging server).");
                    if (!r.GetBoolean(1)) return Validation.Problem("assetId", "The device needs the Zentriq Agent for Linux of build 158 or later. Install or update the agent first.");
                }
                else
                {
                    if (family != "windows" || (os ?? "").StartsWith("mac", StringComparison.OrdinalIgnoreCase)) return Validation.Problem("assetId", "The staging server must be a Windows device (Windows Server 2022 or later recommended).");
                    if (!r.GetBoolean(1)) return Validation.Problem("assetId", "The device needs the Zentriq Agent of build 152 or later. Install or update the agent first.");
                }
            }
            var id = await StagingStore.SaveServerAsync(ds, protector, body, rc.UserId, ct);
            AgentPresence.Instance.Nudge();
            await rc.AuditAsync("patch.staging_server", body.AssetId.ToString(), detail: new { platform = body.Family, body.Address, body.Port, body.StorePath, body.RetentionDays, body.AvMode, body.AvCommand, body.AvFolder }, ct: ct);
            return Results.Ok(new { id, server = await StagingStore.ServerAsync(ds, body.Family, ct) });
        }).RequireAuthorization(Permissions.PatchApprove);

        g.MapDelete("/server", async (string? platform, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var pf = platform == "linux" ? "linux" : "windows";
            if (!await StagingStore.RemoveServerAsync(ds, pf, ct)) return Results.NotFound();
            AgentPresence.Instance.Nudge();
            await rc.AuditAsync("patch.staging_server_remove", pf, ct: ct);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.PatchApprove);

        g.MapPut("/settings", async (StagingSettings body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (StagingStore.Validate(body) is { } field)
                return Validation.Problem(field, field switch
                {
                    "classifications" => "Choose Windows update classifications (definition updates always come from the device's own source).",
                    "soakDays" => "Watch the update 0 to 60 days.",
                    "maxCriticalEvents" => "Allow 0 to 1000 critical events.",
                    "defaultSource" or "linuxDefaultSource" => "Choose direct or the staging server.",
                    "services" => "Enter Windows service names (letters, digits, . _ - $).",
                    "linuxServices" => "Enter systemd unit names (letters, digits, . _ - @ :), such as nginx.service.",
                    _ => "Not valid.",
                });
            await StagingStore.SaveSettingsAsync(ds, body, ct);
            await rc.AuditAsync("patch.staging_settings", null, detail: new { body.AutoStage, body.Classifications, tests = body.TestAssetIds.Length + body.TestGroupIds.Length, body.SoakDays, body.AutoPromote, body.Services, body.LinuxServices, body.MaxCriticalEvents, body.DefaultSource, body.LinuxDefaultSource }, ct: ct);
            return Results.Ok(await StagingStore.SettingsAsync(ds, ct));
        }).RequireAuthorization(Permissions.PatchApprove);

        g.MapGet("/items", async (NpgsqlDataSource ds, string? state, string? q, string? platform, CancellationToken ct) => Results.Ok(await StagingStore.ListAsync(ds, state, q, ct, platform)));

        g.MapGet("/items/{id}/tests", async (string id, NpgsqlDataSource ds, CancellationToken ct) => Results.Ok(await StagingStore.TestsAsync(ds, PatchStore.NormId(id), ct)));

        g.MapPost("/items", async (IdsBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var ids = (body.Ids ?? []).Select(PatchStore.NormId).Where(x => x.Length > 0).Distinct().Take(500).ToArray();
            if (ids.Length == 0) return Validation.Problem("ids", "Choose the updates.");
            var n = await StagingStore.QueueAsync(ds, ids, rc.UserId, ct);
            await rc.AuditAsync("patch.stage", ids.Length == 1 ? ids[0] : $"{ids.Length} updates", detail: new { queued = n, ids = ids.Take(50) }, ct: ct);
            return Results.Ok(new { queued = n, skipped = ids.Length - n });
        }).RequireAuthorization(Permissions.PatchDeploy);

        // An update from the Microsoft Update Catalog by its update id, before any device reports it (pre-staging).
        g.MapPost("/catalog", async (CatalogBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var id = PatchStaging.UpdateGuid(body.UpdateId);
            if (id is null) return Validation.Problem("updateId", "Enter the update id (a GUID, as in the catalog's address …updateid=…).");
            var title = body.Title?.Trim();
            if (string.IsNullOrEmpty(title) || title.Length > 500) return Validation.Problem("title", "Enter the update's title.");
            var cls = PatchStore.Classification(body.Classification ?? "updates");
            if (cls is "definition" or "application") return Validation.Problem("classification", "Definition updates come from the device's own source.");
            await using (var cmd = ds.CreateCommand("""
                INSERT INTO zentriq.patches (id, platform, kb, title, classification, product, kind) VALUES (@id, 'windows', @kb, @t, @c, @p, @k)
                ON CONFLICT (id) DO NOTHING
                """))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.Add(new NpgsqlParameter("kb", NpgsqlDbType.Text) { Value = (object?)PatchStore.CleanKb(body.Kb) ?? DBNull.Value });
                cmd.Parameters.AddWithValue("t", title);
                cmd.Parameters.AddWithValue("c", cls);
                cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Text) { Value = (object?)(body.Product?.Trim() is { Length: > 0 and <= 200 } p ? p : null) ?? DBNull.Value });
                cmd.Parameters.AddWithValue("k", PatchStore.KindOf("windows", id, body.Product));
                await cmd.ExecuteNonQueryAsync(ct);
            }
            var n = await StagingStore.QueueAsync(ds, [id], rc.UserId, ct);
            await rc.AuditAsync("patch.stage", title, detail: new { updateId = id, catalog = true, queued = n }, ct: ct);
            return Results.Ok(new { id, queued = n });
        }).RequireAuthorization(Permissions.PatchApprove);

        g.MapPost("/decide", async (DecideBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var ids = (body.Ids ?? []).Select(PatchStore.NormId).Where(x => x.Length > 0).Distinct().Take(500).ToArray();
            if (ids.Length == 0) return Validation.Problem("ids", "Choose the updates.");
            if (body.Action is not ("approve" or "reject" or "retry")) return Validation.Problem("action", "Approve, reject or retry.");
            var n = await StagingStore.DecideAsync(ds, ids, body.Action, body.FastTrack == true, rc.UserId, ct);
            var action = body.Action == "approve" ? (body.FastTrack == true ? "patch.stage_fasttrack" : "patch.stage_approve") : "patch.stage_" + body.Action;
            await rc.AuditAsync(action, ids.Length == 1 ? ids[0] : $"{ids.Length} updates", detail: new { changed = n, ids = ids.Take(50) }, ct: ct);
            return Results.Ok(new { changed = n, unchanged = ids.Length - n });
        }).RequireAuthorization(Permissions.PatchApprove);

        g.MapPost("/health", async (HealthBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var ids = (body.AssetIds ?? []).Distinct().Take(500).ToArray();
            if (ids.Length == 0) return Validation.Problem("assetIds", "Choose the devices.");
            var n = await StagingStore.RequestHealthAsync(ds, ids, await StagingStore.SettingsAsync(ds, ct), rc.UserId, ct);
            AgentPresence.Instance.Nudge();
            await rc.AuditAsync("patch.health_check", $"{ids.Length} device(s)", detail: new { requested = n }, ct: ct);
            return Results.Ok(new { requested = n, skipped = ids.Length - n });
        }).RequireAuthorization(Permissions.PatchDeploy);
    }
}
