using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Patches;
using Zentriq.Infrastructure.Secrets;

namespace Zentriq.Infrastructure.Vulnerabilities;

/// <summary>Which way remediation takes (system setting remediation.route, build 167).</summary>
public sealed class RemediationRoute
{
    /// <summary>direct: each device's own update source (Windows Update / WSUS, its repositories, winget: the internet);
    /// server: the remediation server (the patch staging server of the platform).</summary>
    public string DefaultRoute { get; set; } = "direct";
    /// <summary>Updates are never installed directly from the internet: vulnerability remediation, patch deployments and
    /// patch policies go through the remediation server (Defender definition updates excepted).</summary>
    public bool ServerOnly { get; set; }
}

public sealed class RemediationException(string field, string message, int status = 400) : Exception(message)
{
    public string Field { get; } = field;
    public int Status { get; } = status;
}

/// <summary>A missing update on a device that closes findings of the action.</summary>
public sealed record RemediationUpdate(string Id, string Title, string? Kb, string? Version, string Kind, string Platform, bool ServerCapable, string? StageState);

/// <summary>An affected device: its open findings of the action and the updates it misses that close them (or why none).</summary>
public sealed record RemediationDevice(Guid AssetId, string Name, string Family, long[] FindingIds, int Cves, List<RemediationUpdate> Updates, string? Reason);

public sealed record RemediationRequest(string Source, string Vendor, string Product, string? Route, bool Urgent, string? Reboot, string? Note, Guid[]? AssetIds);

/// <summary>
/// Remediation from Vulnerability Management (build 167): an action of the remediation plan becomes a patch deployment of
/// the missing updates that close its findings on the affected devices, directly from each device's update source or
/// through the remediation server (the patch staging server: downloaded once, verified, scanned, tested, approved).
/// </summary>
public static class VulnRemediation
{
    public const string SettingsKey = "remediation.route";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Number(long n) => $"REM-{n:000000}";

    public static string RouteLabel(string route) => route == "server" ? "through the remediation server" : "directly from each device's update source";

    // ---- settings ---------------------------------------------------------------------------------------------------

    public static async Task<RemediationRoute> RouteAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"SELECT value::text FROM zentriq.system_settings WHERE key = '{SettingsKey}'");
        var s = await cmd.ExecuteScalarAsync(ct) is string text ? JsonSerializer.Deserialize<RemediationRoute>(text, Json) ?? new() : new();
        if (s.DefaultRoute is not ("direct" or "server")) s.DefaultRoute = "direct";
        if (s.ServerOnly) s.DefaultRoute = "server";
        return s;
    }

    public static async Task SaveRouteAsync(NpgsqlDataSource ds, RemediationRoute s, CancellationToken ct)
    {
        if (s.DefaultRoute is not ("direct" or "server")) throw new RemediationException("defaultRoute", "Choose direct or the remediation server.");
        if (s.ServerOnly) s.DefaultRoute = "server";
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.system_settings (key, value, updated_at) VALUES (@k, @v::jsonb, now())
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now()
            """);
        cmd.Parameters.AddWithValue("k", SettingsKey);
        cmd.Parameters.AddWithValue("v", JsonSerializer.Serialize(s, Json));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The remediation servers (patch staging servers) per platform: name and whether it is ready.</summary>
    public static async Task<Dictionary<string, (string Name, bool Ready, string State)>> ServersAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            SELECT s.platform, COALESCE(s.address, a.hostname, host(a.primary_ip), a.id::text), s.state
              FROM zentriq.patch_staging_servers s JOIN zentriq.assets a ON a.id = s.asset_id
            """);
        var map = new Dictionary<string, (string, bool, string)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) map[r.GetString(0)] = (r.GetString(1), r.GetString(2) == "ready", r.GetString(2));
        return map;
    }

    /// <summary>Whether an update can take the remediation server: Windows updates of Windows and Microsoft software
    /// (not definition updates) and Linux packages. Applications from winget come from the internet only.</summary>
    public static bool ServerCapable(string platform, string kind, string classification) =>
        platform == "linux" || (platform == "windows" && kind is "os" or "microsoft" && classification != "definition");

    // ---- which updates close the findings -----------------------------------------------------------------------------

    /// <summary>
    /// The affected devices of an action of the remediation plan and, for each, the missing updates that close its
    /// findings: an update that lists one of the device's CVEs or its KB; for Windows findings also the missing Windows
    /// cumulative security update; for applications the winget update of the same application and for Linux the package
    /// update of the same package, at the fixed version or later.
    /// </summary>
    public static async Task<List<RemediationDevice>> DevicesAsync(NpgsqlDataSource ds, string source, string vendor, string product, CancellationToken ct)
    {
        var findings = new Dictionary<Guid, (List<long> Ids, HashSet<string> Cves, HashSet<string> Names, string? Fixed)>();
        await using (var cmd = ds.CreateCommand("""
            SELECT f.asset_id, f.id, f.cve_id, f.software_name, f.fixed_version
              FROM zentriq.vuln_findings f JOIN zentriq.assets a ON a.id = f.asset_id
             WHERE a.status = 'active' AND f.status IN ('open','in_progress') AND f.source = @src AND f.vendor = @v AND f.product = @p
            """))
        {
            cmd.Parameters.AddWithValue("src", source);
            cmd.Parameters.AddWithValue("v", vendor);
            cmd.Parameters.AddWithValue("p", product);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var a = r.GetGuid(0);
                if (!findings.TryGetValue(a, out var e)) findings[a] = e = (new(), new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase), null);
                e.Ids.Add(r.GetInt64(1));
                e.Cves.Add(r.GetString(2));
                e.Names.Add(r.GetString(3));
                var fx = r.IsDBNull(4) ? null : r.GetString(4);
                if (fx is not null && (e.Fixed is null || VersionComparer.Compare(fx, e.Fixed) > 0)) findings[a] = e with { Fixed = fx };
            }
        }
        if (findings.Count == 0) return [];
        var assets = findings.Keys.ToArray();
        var targets = (await DeviceTargets.ResolveAsync(ds, new TargetSpec(assets, null, null, false), PatchStore.Capability, ct, 20000)).ToDictionary(t => t.AssetId);

        // Missing updates of the affected devices that may close the findings (narrowed per device below).
        var candidates = new Dictionary<Guid, List<(RemediationUpdate U, string[] Cves, string? Product, string? Package)>>();
        await using (var cmd = ds.CreateCommand("""
            SELECT ap.asset_id, p.id, p.title, p.kb, p.version, p.kind, p.platform, p.classification, p.cves, p.product, p.package, st.state
              FROM zentriq.asset_patches ap JOIN zentriq.patches p ON p.id = ap.patch_id
              LEFT JOIN zentriq.patch_stage st ON st.patch_id = p.id
             WHERE ap.asset_id = ANY(@as) AND ap.state IN ('missing','failed') AND p.approval <> 'declined' AND p.classification <> 'definition'
            """))
        {
            cmd.Parameters.AddWithValue("as", assets);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var a = r.GetGuid(0);
                var platform = r.GetString(6);
                var kind = r.GetString(5);
                var u = new RemediationUpdate(r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), kind, platform,
                    ServerCapable(platform, kind, r.GetString(7)), r.IsDBNull(11) ? null : r.GetString(11));
                if (!candidates.TryGetValue(a, out var list)) candidates[a] = list = new();
                list.Add((u, r.GetFieldValue<string[]>(8), r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10)));
            }
        }
        // The last scan for missing updates of each device (why a device has none).
        var scans = new Dictionary<Guid, (DateTimeOffset At, bool Ok, string? Message)>();
        await using (var cmd = ds.CreateCommand("SELECT asset_id, scanned_at, ok, message FROM zentriq.asset_patch_scans WHERE asset_id = ANY(@as)"))
        {
            cmd.Parameters.AddWithValue("as", assets);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) scans[r.GetGuid(0)] = (r.GetFieldValue<DateTimeOffset>(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3));
        }

        var result = new List<RemediationDevice>();
        foreach (var (assetId, f) in findings)
        {
            targets.TryGetValue(assetId, out var t);
            var updates = (candidates.TryGetValue(assetId, out var c) ? c : new List<(RemediationUpdate U, string[] Cves, string? Product, string? Package)>())
                .Where(x => Closes(source, x.U, x.Cves, x.Product, x.Package, f.Cves, f.Names, f.Fixed))
                .Select(x => x.U).DistinctBy(x => x.Id).OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList();
            string? reason = null;
            if (updates.Count == 0)
                reason = t is null || t.AgentId is null ? "No Zentriq Agent on this device: install the agent to remediate it from Zentriq."
                    : !t.Capable ? "The agent on this device is too old for patch management; update the agent first."
                    : !scans.TryGetValue(assetId, out var s) ? "Not scanned for missing updates yet (Patch Management scans it within a day, or use Scan Now)."
                    : !s.Ok ? $"The last scan for missing updates failed: {s.Message ?? "no reason given"}"
                    : source == "software" && t.Family == "windows" ? $"No update for this application was offered on {s.At:yyyy-MM-dd} (winget lists none, or winget is not available); update it with a Software Deployment package."
                    : $"Its update source offered no update that fixes this on {s.At:yyyy-MM-dd}.";
            result.Add(new RemediationDevice(assetId, t?.Name ?? assetId.ToString(), t?.Family ?? "windows", f.Ids.ToArray(), f.Cves.Count, updates, reason));
        }
        return result.OrderBy(x => x.Updates.Count == 0).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Whether a missing update closes findings of the device (see <see cref="DevicesAsync"/>).</summary>
    public static bool Closes(string source, RemediationUpdate u, string[] updateCves, string? updateProduct, string? updatePackage,
        ICollection<string> findingCves, ICollection<string> softwareNames, string? fixedVersion)
    {
        if (updateCves.Any(findingCves.Contains)) return true;
        if (source == "os")
            return u.Platform == "windows" && u.Kind == "os" && u.Title.Contains("Cumulative Update", StringComparison.OrdinalIgnoreCase)
                && !u.Title.Contains(".NET", StringComparison.OrdinalIgnoreCase);
        // An application (winget) or a Linux package of the same name, at the fixed version or later.
        var name = u.Platform == "linux" ? updatePackage : u.Kind == "thirdparty" ? updateProduct : null;
        if (string.IsNullOrWhiteSpace(name)) return false;
        var same = softwareNames.Any(s => SameSoftware(s, name!));
        return same && (fixedVersion is null || u.Version is null || VersionComparer.Compare(u.Version, fixedVersion) >= 0);
    }

    /// <summary>"Notepad++ (64-bit x64)" and "Notepad++", "Google Chrome" and "Google Chrome": the same application.</summary>
    public static bool SameSoftware(string installed, string offered)
    {
        static string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"\s*\((x64|x86|64-bit|32-bit|64-bit x64|32-bit x86)\)|\s+(x64|x86)$", "").Trim();
        var a = Clean(installed);
        var b = Clean(offered);
        if (a.Length == 0 || b.Length == 0) return false;
        return a == b || (b.Length >= 4 && a.StartsWith(b + " ", StringComparison.Ordinal)) || (a.Length >= 4 && b.StartsWith(a + " ", StringComparison.Ordinal));
    }

    // ---- start ------------------------------------------------------------------------------------------------------

    public sealed record Started(Guid Id, long Number, string State, int Devices, int Updates, int Skipped, string Message);

    /// <summary>Starts a remediation: the chosen devices that miss an update closing their findings get those updates,
    /// directly or through the remediation server (then it waits until the updates are approved there).</summary>
    public static async Task<Started> StartAsync(NpgsqlDataSource ds, CredentialProtector protector, RemediationRequest req, string action, Guid? userId, string userName,
        bool canApprove, CancellationToken ct)
    {
        if (req.Source is not ("os" or "software")) throw new RemediationException("source", "Unknown remediation.");
        var settings = await RouteAsync(ds, ct);
        var route = req.Route is "direct" or "server" ? req.Route : settings.DefaultRoute;
        if (route == "direct" && settings.ServerOnly)
            throw new RemediationException("route", "Remediation goes through the remediation server only (Vulnerability Management › Remediation Plan › Remediation Route).");
        if (req.Urgent && !canApprove) throw new RemediationException("urgent", "Skipping the tests needs the permission to approve updates (patch.approve).", 403);
        if (req.Note is { Length: > 500 }) throw new RemediationException("note", "Note: max 500 characters.");
        var devices = await DevicesAsync(ds, req.Source, req.Vendor, req.Product, ct);
        if (devices.Count == 0) throw new RemediationException("product", "Nothing to remediate: there are no open findings for this action.");
        var chosen = req.AssetIds is { Length: > 0 } ? devices.Where(d => req.AssetIds.Contains(d.AssetId)).ToList() : devices;
        if (chosen.Count == 0) throw new RemediationException("assetIds", "Choose devices that have open findings for this action.");

        var servers = route == "server" ? await ServersAsync(ds, ct) : new();
        var skipped = new List<object>();
        var reasons = new List<string>();
        var take = new List<RemediationDevice>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in chosen)
        {
            var updates = route == "server" ? d.Updates.Where(u => u.ServerCapable).ToList() : d.Updates;
            string? why = d.Reason;
            if (why is null && route == "server" && updates.Count == 0)
                why = "These updates come from the internet only (applications from winget) and cannot take the remediation server; deploy the fixed version as a Software Deployment package instead.";
            if (why is null && route == "server" && !servers.ContainsKey(d.Family))
                why = d.Family == "linux" ? "No Linux remediation server is set up (Patch Management › Staging › Linux Staging Server)." : "No Windows remediation server is set up (Patch Management › Staging).";
            if (why is not null) { skipped.Add(new { assetId = d.AssetId, name = d.Name, reason = why }); reasons.Add(why); continue; }
            take.Add(d);
            foreach (var u in updates) ids.Add(u.Id);
        }
        if (take.Count == 0)
            throw new RemediationException("assetIds", reasons.Count == 1 ? $"Nothing can be sent: {reasons[0]}" : "Nothing can be sent: none of the chosen devices misses an update that fixes these findings (see the reason per device).");

        var reboot = req.Reboot == "never" ? "never" : "when-needed";
        var findingIds = take.SelectMany(d => d.FindingIds).Distinct().ToArray();
        Guid id;
        long number;
        await using (var conn = await ds.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await using (var ins = new NpgsqlCommand("""
                INSERT INTO zentriq.vuln_remediations (source, vendor, product, action, route, urgent, reboot, patch_ids, asset_ids, finding_ids, skipped, state, message, note, created_by)
                VALUES (@src, @v, @p, @act, @route, @urg, @rb, @ids, @as, @f, @sk::jsonb, 'waiting', @msg, @note, @by) RETURNING id, number
                """, conn, tx))
            {
                ins.Parameters.AddWithValue("src", req.Source);
                ins.Parameters.AddWithValue("v", req.Vendor);
                ins.Parameters.AddWithValue("p", req.Product);
                ins.Parameters.AddWithValue("act", action.Length > 500 ? action[..500] : action);
                ins.Parameters.AddWithValue("route", route);
                ins.Parameters.AddWithValue("urg", req.Urgent && route == "server");
                ins.Parameters.AddWithValue("rb", reboot);
                ins.Parameters.AddWithValue("ids", ids.ToArray());
                ins.Parameters.AddWithValue("as", take.Select(d => d.AssetId).ToArray());
                ins.Parameters.AddWithValue("f", findingIds);
                ins.Parameters.AddWithValue("sk", JsonSerializer.Serialize(skipped, Json));
                ins.Parameters.AddWithValue("msg", route == "server" ? "Waiting for the remediation server: download, signature, antivirus and tests." : "Sending the updates to the devices.");
                ins.Parameters.Add(new NpgsqlParameter("note", NpgsqlDbType.Text) { Value = (object?)(string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim()) ?? DBNull.Value });
                ins.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
                await using var r = await ins.ExecuteReaderAsync(ct);
                await r.ReadAsync(ct);
                id = r.GetGuid(0);
                number = r.GetInt64(1);
            }
            // The findings are being remediated: in progress, with a line in their history.
            await using (var upd = new NpgsqlCommand("""
                WITH c AS (UPDATE zentriq.vuln_findings SET status = 'in_progress', status_changed_at = now(), assignee_id = COALESCE(assignee_id, @by)
                            WHERE id = ANY(@f) AND status = 'open' RETURNING id)
                INSERT INTO zentriq.vuln_finding_events (finding_id, user_id, kind, text)
                SELECT f.id, @by, 'status', @t FROM zentriq.vuln_findings f WHERE f.id = ANY(@f) AND f.status IN ('open','in_progress')
                """, conn, tx))
            {
                upd.Parameters.AddWithValue("f", findingIds);
                upd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
                upd.Parameters.AddWithValue("t", $"Remediation {Number(number)} started by {userName}: {action} ({RouteLabel(route)}).");
                await upd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        if (route == "server") await StagingStore.QueueAsync(ds, ids.ToArray(), userId, ct);
        var state = await AdvanceOneAsync(ds, protector, id, ct);
        return new Started(id, number, state.State, take.Count, ids.Count, skipped.Count, state.Message);
    }

    // ---- follow-up (Worker, every minute; and right after the start) ---------------------------------------------------

    public sealed record Advance(string State, string Message);

    /// <summary>Moves every open remediation on: waiting → deploying when its updates are approved on the remediation
    /// server (urgent: approved as soon as downloaded, verified and scanned); deploying → done when every device answered.</summary>
    public static async Task<int> AdvanceAllAsync(NpgsqlDataSource ds, CredentialProtector protector, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await using (var cmd = ds.CreateCommand("SELECT id FROM zentriq.vuln_remediations WHERE state IN ('waiting','deploying') ORDER BY created_at LIMIT 200"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        var changed = 0;
        foreach (var id in ids)
        {
            try { if ((await AdvanceOneAsync(ds, protector, id, ct)).State is not ("waiting" or "deploying")) changed++; }
            catch (InvalidOperationException ex) { await SetAsync(ds, id, "failed", ex.Message, ct); changed++; }
        }
        return changed;
    }

    public static async Task<Advance> AdvanceOneAsync(NpgsqlDataSource ds, CredentialProtector protector, Guid id, CancellationToken ct)
    {
        string route, state, reboot, action, note = "";
        bool urgent;
        string[] patchIds;
        Guid[] assets;
        Guid? job, by;
        long number;
        await using (var cmd = ds.CreateCommand("SELECT route, state, urgent, reboot, patch_ids, asset_ids, patch_job_id, created_by, action, number, note FROM zentriq.vuln_remediations WHERE id = @id"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return new("cancelled", "Not found.");
            route = r.GetString(0); state = r.GetString(1); urgent = r.GetBoolean(2); reboot = r.GetString(3);
            patchIds = r.GetFieldValue<string[]>(4); assets = r.GetFieldValue<Guid[]>(5);
            job = r.IsDBNull(6) ? null : r.GetGuid(6); by = r.IsDBNull(7) ? null : r.GetGuid(7); action = r.GetString(8); number = r.GetInt64(9);
            if (!r.IsDBNull(10)) note = r.GetString(10);
        }
        if (state == "waiting")
        {
            var release = patchIds;
            var message = "";
            if (route == "server")
            {
                if (urgent) await StagingStore.DecideAsync(ds, patchIds, "approve", true, by, ct);
                var stages = new Dictionary<string, (string State, string? Message)>();
                await using (var q = ds.CreateCommand("SELECT patch_id, state, message FROM zentriq.patch_stage WHERE patch_id = ANY(@ids)"))
                {
                    q.Parameters.AddWithValue("ids", patchIds);
                    await using var r = await q.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct)) stages[r.GetString(0)] = (r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
                }
                var bad = patchIds.Where(p => !stages.TryGetValue(p, out var s) || s.State is "blocked" or "failed" or "rejected" or "test_failed").ToArray();
                release = patchIds.Where(p => stages.TryGetValue(p, out var s) && s.State == "approved").ToArray();
                var pending = patchIds.Length - bad.Length - release.Length;
                if (pending > 0)
                {
                    var msg = $"Waiting for the remediation server: {release.Length} of {patchIds.Length} update(s) approved"
                        + (bad.Length > 0 ? $", {bad.Length} stopped there" : "") + (urgent ? " (urgent: approved once downloaded, verified and scanned)." : " (testing, then approval in Patch Management › Staging).");
                    await SetAsync(ds, id, "waiting", msg, ct);
                    return new("waiting", msg);
                }
                if (release.Length == 0)
                {
                    var why = bad.Select(p => stages.TryGetValue(p, out var s) ? s.Message : "It cannot take the remediation server.").FirstOrDefault(m => m is not null);
                    var msg = $"None of the updates passed the remediation server{(why is null ? "." : $": {why}")}";
                    await SetAsync(ds, id, "failed", msg, ct);
                    return new("failed", msg);
                }
                if (bad.Length > 0) message = $" {bad.Length} update(s) stopped on the remediation server and are left out.";
            }
            var res = await PatchStore.CreateJobAsync(ds, new PatchJobRequest($"{Number(number)}: {action}", release, false, null, reboot,
                new TargetSpec(assets, null, null, false), null, string.IsNullOrEmpty(note) ? $"Vulnerability remediation {Number(number)}" : note, null,
                route == "server" ? "staging" : "direct"), by, ct, protector);
            var text = res.Sent == 0
                ? $"No device was sent an update ({res.Skipped} skipped: see the deployment in Patch Management).{message}"
                : $"Updates sent to {res.Sent} device(s){(res.Skipped > 0 ? $", {res.Skipped} skipped" : "")}; findings close at the devices' next inventory.{message}";
            await using (var u = ds.CreateCommand("""
                UPDATE zentriq.vuln_remediations SET state = @s, patch_job_id = @j, message = @m, released_at = now(), updated_at = now(),
                       completed_at = CASE WHEN @s = 'failed' THEN now() END WHERE id = @id
                """))
            {
                u.Parameters.AddWithValue("s", res.Sent == 0 ? "failed" : "deploying");
                u.Parameters.AddWithValue("j", res.Id);
                u.Parameters.AddWithValue("m", text);
                u.Parameters.AddWithValue("id", id);
                await u.ExecuteNonQueryAsync(ct);
            }
            return new(res.Sent == 0 ? "failed" : "deploying", text);
        }
        if (state == "deploying" && job is { } jobId)
        {
            await using var q = ds.CreateCommand("""
                SELECT count(*) FILTER (WHERE x.status IN ('queued','sent','running')), count(*) FILTER (WHERE x.status = 'succeeded'),
                       count(*) FILTER (WHERE x.status IN ('failed','expired'))
                  FROM zentriq.patch_job_devices d JOIN zentriq.asset_actions x ON x.id = d.action_id WHERE d.job_id = @j
                """);
            q.Parameters.AddWithValue("j", jobId);
            long open, ok, failed;
            await using (var r = await q.ExecuteReaderAsync(ct)) { await r.ReadAsync(ct); open = r.GetInt64(0); ok = r.GetInt64(1); failed = r.GetInt64(2); }
            if (open > 0) return new("deploying", "");
            var s = ok > 0 ? "done" : "failed";
            var msg = ok > 0 ? $"Installed on {ok} device(s){(failed > 0 ? $", failed on {failed}" : "")}; findings close at the devices' next inventory." : $"The installation failed on every device ({failed}); see the deployment in Patch Management.";
            await SetAsync(ds, id, s, msg, ct);
            return new(s, msg);
        }
        return new(state, "");
    }

    private static async Task SetAsync(NpgsqlDataSource ds, Guid id, string state, string message, CancellationToken ct)
    {
        await using var u = ds.CreateCommand("""
            UPDATE zentriq.vuln_remediations SET state = @s, message = @m, updated_at = now(),
                   completed_at = CASE WHEN @s IN ('done','failed','cancelled') THEN now() ELSE completed_at END
             WHERE id = @id AND (state <> @s OR message IS DISTINCT FROM @m)
            """);
        u.Parameters.AddWithValue("s", state);
        u.Parameters.AddWithValue("m", message);
        u.Parameters.AddWithValue("id", id);
        await u.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Cancels a remediation: one still waiting for the remediation server, or the devices of its deployment
    /// that have not started yet.</summary>
    public static async Task<bool> CancelAsync(NpgsqlDataSource ds, Guid id, string userName, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid? job;
        string state;
        await using (var q = new NpgsqlCommand("SELECT state, patch_job_id FROM zentriq.vuln_remediations WHERE id = @id FOR UPDATE", conn, tx))
        {
            q.Parameters.AddWithValue("id", id);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return false;
            state = r.GetString(0); job = r.IsDBNull(1) ? null : r.GetGuid(1);
        }
        if (state is not ("waiting" or "deploying")) throw new RemediationException("id", "This remediation has ended.", 409);
        if (job is { } j)
        {
            await using var x = new NpgsqlCommand("""
                UPDATE zentriq.asset_actions x SET status = 'expired', completed_at = now(), detail = 'Cancelled by ' || @u || ' before the device started it.'
                  FROM zentriq.patch_job_devices d WHERE d.job_id = @j AND x.id = d.action_id AND x.status = 'queued'
                """, conn, tx);
            x.Parameters.AddWithValue("u", userName);
            x.Parameters.AddWithValue("j", j);
            await x.ExecuteNonQueryAsync(ct);
        }
        await using (var u = new NpgsqlCommand("""
            UPDATE zentriq.vuln_remediations SET state = 'cancelled', message = @m, completed_at = now(), updated_at = now() WHERE id = @id
            """, conn, tx))
        {
            u.Parameters.AddWithValue("m", $"Cancelled by {userName}" + (job is null ? "." : "; devices that had already started finish their installation."));
            u.Parameters.AddWithValue("id", id);
            await u.ExecuteNonQueryAsync(ct);
        }
        // Findings that were only in progress because of this remediation go back to open.
        await using (var f = new NpgsqlCommand("""
            WITH c AS (UPDATE zentriq.vuln_findings SET status = 'open', status_changed_at = now()
                        WHERE id IN (SELECT unnest(finding_ids) FROM zentriq.vuln_remediations WHERE id = @id) AND status = 'in_progress' AND @nojob RETURNING id)
            INSERT INTO zentriq.vuln_finding_events (finding_id, kind, text) SELECT id, 'status', @t FROM c
            """, conn, tx))
        {
            f.Parameters.AddWithValue("id", id);
            f.Parameters.AddWithValue("nojob", job is null);
            f.Parameters.AddWithValue("t", $"Remediation cancelled by {userName}; reopened.");
            await f.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }

    // ---- list -------------------------------------------------------------------------------------------------------

    public static async Task<List<object>> ListAsync(NpgsqlDataSource ds, Guid? onlyBy, CancellationToken ct, int limit = 100)
    {
        await using var cmd = ds.CreateCommand("""
            SELECT m.id, m.number, m.source, m.vendor, m.product, m.action, m.route, m.urgent, m.state, m.message, cardinality(m.asset_ids), cardinality(m.patch_ids),
                   jsonb_array_length(m.skipped), cardinality(m.finding_ids),
                   (SELECT count(*) FROM zentriq.vuln_findings f WHERE f.id = ANY(m.finding_ids) AND f.status IN ('fixed')),
                   m.patch_job_id, u.display_name, m.created_at, m.released_at, m.completed_at,
                   (SELECT count(*) FILTER (WHERE x.status = 'succeeded') FROM zentriq.patch_job_devices d JOIN zentriq.asset_actions x ON x.id = d.action_id WHERE d.job_id = m.patch_job_id),
                   (SELECT count(*) FILTER (WHERE x.status IN ('failed','expired')) FROM zentriq.patch_job_devices d JOIN zentriq.asset_actions x ON x.id = d.action_id WHERE d.job_id = m.patch_job_id),
                   (SELECT count(*) FILTER (WHERE x.status IN ('queued','sent','running')) FROM zentriq.patch_job_devices d JOIN zentriq.asset_actions x ON x.id = d.action_id WHERE d.job_id = m.patch_job_id),
                   m.skipped::text, m.note
              FROM zentriq.vuln_remediations m LEFT JOIN zentriq.users u ON u.id = m.created_by
             WHERE (@by::uuid IS NULL OR m.created_by = @by)
             ORDER BY (m.state IN ('waiting','deploying')) DESC, m.created_at DESC LIMIT @lim
            """);
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)onlyBy ?? DBNull.Value });
        cmd.Parameters.AddWithValue("lim", limit);
        var list = new List<object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new
            {
                id = r.GetGuid(0), number = Number(r.GetInt64(1)), source = r.GetString(2), vendor = r.GetString(3), product = r.GetString(4), action = r.GetString(5),
                route = r.GetString(6), urgent = r.GetBoolean(7), state = r.GetString(8), message = r.IsDBNull(9) ? null : r.GetString(9),
                devices = r.GetInt32(10), updates = r.GetInt32(11), skipped = r.GetInt32(12), findings = r.GetInt32(13), fixedFindings = r.GetInt64(14),
                patchJobId = r.IsDBNull(15) ? (Guid?)null : r.GetGuid(15), createdBy = r.IsDBNull(16) ? null : r.GetString(16),
                createdAt = r.GetFieldValue<DateTimeOffset>(17), releasedAt = r.IsDBNull(18) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(18),
                completedAt = r.IsDBNull(19) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(19),
                installed = r.GetInt64(20), failed = r.GetInt64(21), pending = r.GetInt64(22),
                skippedDevices = JsonSerializer.Deserialize<JsonElement>(r.GetString(23)), note = r.IsDBNull(24) ? null : r.GetString(24),
            });
        return list;
    }
}
