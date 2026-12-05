using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Licenses;
using Zentriq.Infrastructure.Mail;
using Zentriq.Infrastructure.Secrets;

namespace Zentriq.Tests;

/// <summary>Build 163: licence reclamation — rules that find unused installations (software metering) and Microsoft 365
/// licences of disabled or inactive users, the notice to the user, the grace period in which use keeps the licence,
/// the removal and the value reclaimed; overlapping software (applications that do the same job) and retiring them.</summary>
public sealed class Release163Tests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    // ---- rules and messages -------------------------------------------------------------------------------------------

    [Fact]
    public void Rules_are_validated()
    {
        var p = Guid.NewGuid();
        Assert.Null(Reclamation.Validate("Visio unused", "approve", "installed", p, 90, "either", 7, 50));
        Assert.Equal("name", Reclamation.Validate(" ", "approve", "installed", p, 90, "either", 7, 50)?.Field);
        Assert.Equal("mode", Reclamation.Validate("x", "sometimes", "installed", p, 90, "either", 7, 50)?.Field);
        Assert.Equal("source", Reclamation.Validate("x", "preview", "intune", p, 90, "either", 7, 50)?.Field);
        Assert.Equal("productId", Reclamation.Validate("x", "preview", "installed", null, 90, "either", 7, 50)?.Field);
        Assert.Equal("unusedDays", Reclamation.Validate("x", "preview", "installed", p, 7, "either", 7, 50)?.Field);   // too short to judge
        Assert.Equal("m365Condition", Reclamation.Validate("x", "preview", "m365", p, 90, "never", 7, 50)?.Field);
        Assert.Equal("noticeDays", Reclamation.Validate("x", "preview", "installed", p, 90, "either", 61, 50)?.Field);
        Assert.Equal("maxPerRun", Reclamation.Validate("x", "preview", "installed", p, 90, "either", 7, 0)?.Field);
    }

    [Fact]
    public void The_user_is_told_what_happens_and_how_to_keep_it()
    {
        Assert.Contains("in 7 day(s)", Reclamation.NoticeText("Microsoft Visio", 7));
        Assert.Contains("just open it", Reclamation.NoticeText("Microsoft Visio", 7));
        Assert.Contains("IT is removing Microsoft Visio", Reclamation.NoticeText("Microsoft Visio", 0));
    }

    [Fact]
    public void Microsoft_365_refusals_are_explained()
    {
        Assert.Contains("LicenseAssignment.ReadWrite.All", M365Sync.AssignLicenseError(HttpStatusCode.Forbidden, "{\"error\":{\"code\":\"Authorization_RequestDenied\",\"message\":\"Insufficient privileges\"}}"));
        Assert.Contains("through a group", M365Sync.AssignLicenseError(HttpStatusCode.BadRequest,
            "{\"error\":{\"code\":\"Request_BadRequest\",\"message\":\"User license is inherited from a group membership and it cannot be removed directly from the user.\"}}"));
        Assert.Contains("no longer exists", M365Sync.AssignLicenseError(HttpStatusCode.NotFound, "{}"));
        Assert.Contains("(500", M365Sync.AssignLicenseError(HttpStatusCode.InternalServerError, "not json"));
    }

    [Fact]
    public void Software_functions_point_at_the_catalogue()
    {
        var catalog = SoftwareCatalog.Standard;
        Assert.True(Overlaps.Functions.Count >= 15);
        Assert.Equal(Overlaps.Functions.Count, Overlaps.Functions.Select(f => f.Key).Distinct().Count());
        foreach (var f in Overlaps.Functions)
        {
            foreach (var k in f.CatalogKeys) Assert.True(catalog.Find(k) is not null, $"{f.Key}: {k} is not in the catalogue");
            Assert.True(f.CatalogKeys.Count + f.Extra.Count >= 2, $"{f.Key} has fewer than two applications");
            Assert.All(f.Extra, x => Assert.NotEmpty(x.NamePatterns));
        }
        Assert.False(Overlaps.Functions.Single(f => f.Key == "browsers").Enabled);   // several browsers are normal
        var apps = Overlaps.Apps(catalog.Entries);
        Assert.Contains(apps, a => a.FunctionKey == "compression" && a.Key == "7-zip");
        Assert.Contains(apps, a => a.FunctionKey == "screenshots" && a.Key == "snagit");
        // The organisation's own entry of a key replaces the built-in one.
        var own = new SoftwareCatalog.Entry { Key = "winrar", Name = "WinRAR (ours)", NamePatterns = ["WinRAR*"], BuiltIn = false };
        Assert.Equal("WinRAR (ours)", Overlaps.Apps(catalog.Entries.Append(own)).Single(a => a.Key == "winrar").Name);
        Assert.Contains("7-Zip as the standard", Reclamation.NoticeText("WinRAR", 14, "7-Zip"));
        Assert.Contains("in 14 day(s)", Reclamation.NoticeText("WinRAR", 14, "7-Zip"));
    }

    // ---- PostgreSQL ---------------------------------------------------------------------------------------------------

    private static async Task<object?> Scalar(NpgsqlDataSource ds, string sql, params (string, object)[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteScalarAsync();
    }

    /// <summary>A Windows device with Visio installed, metered since <paramref name="meteredDays"/> ago, last used <paramref name="usedDaysAgo"/> ago.</summary>
    private static async Task<Guid> Device(NpgsqlDataSource ds, string name, int meteredDays, int? usedDaysAgo, string user = "CONTOSO\\anna", string category = "endpoint")
    {
        var asset = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family) VALUES (@h, @c, 'active', 'windows') RETURNING id", ("h", name), ("c", category)))!;
        await using (var cmd = ds.CreateCommand("INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, capabilities, platform, last_checkin_at) VALUES (@a, '1.1.1.163', 'active', @c, 'windows-x64', now())"))
        {
            cmd.Parameters.AddWithValue("a", asset);
            cmd.Parameters.AddWithValue("c", new[] { "software-uninstall", "user-notice" });
            await cmd.ExecuteNonQueryAsync();
        }
        await Scalar(ds, "INSERT INTO zentriq.software_inventory (asset_id, name, publisher, version) VALUES (@a, 'Microsoft Visio Professional 2021', 'Microsoft Corporation', '16.0')", ("a", asset));
        await Scalar(ds, "INSERT INTO zentriq.software_usage_devices (asset_id, since, reported_at) VALUES (@a, current_date - @d, now())", ("a", asset), ("d", meteredDays));
        await Scalar(ds, "INSERT INTO zentriq.asset_inventory_documents (asset_id, source, collected_at, document) VALUES (@a, 'agent', now(), jsonb_build_object('users', jsonb_build_object('loggedOn', @u::text)))",
            ("a", asset), ("u", user));
        if (usedDaysAgo is { } d) await Used(ds, asset, d);
        return asset;
    }

    private static Task Used(NpgsqlDataSource ds, Guid asset, int daysAgo) => Scalar(ds, """
        INSERT INTO zentriq.software_usage (asset_id, day, path, exe, user_name, minutes, launches)
        VALUES (@a, current_date - @d, 'C:\Program Files\Microsoft Office\root\Office16\VISIO.EXE', 'VISIO.EXE', 'CONTOSO\anna', 30, 1)
        ON CONFLICT DO NOTHING
        """, ("a", asset), ("d", daysAgo));

    private static async Task<string> StateOf(NpgsqlDataSource ds, long id) => (string)(await Scalar(ds, "SELECT state FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", id)))!;

    private static async Task<long[]> Items(NpgsqlDataSource ds, string state) =>
        await Ids(ds, "SELECT id FROM zentriq.sam_reclaim_items WHERE state = @s ORDER BY id", ("s", state));

    private static async Task<long[]> Ids(NpgsqlDataSource ds, string sql, params (string, object)[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var list = new List<long>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(r.GetInt64(0));
        return [.. list];
    }

    [DbFact]
    public async Task Unused_installations_are_previewed_approved_told_kept_when_used_and_otherwise_removed_with_the_value_saved()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        var reclaim = new Reclamation(ds, new M365Sync(ds, protector), new MailService(ds, protector), new AuditWriter(ds));

        var product = (Guid)(await Scalar(ds, """
            INSERT INTO zentriq.sam_products (name, publisher, name_patterns, exe_patterns) VALUES ('Microsoft Visio', 'Microsoft', '{Microsoft Visio*}', '{visio.exe}') RETURNING id
            """))!;
        var license = (Guid)(await Scalar(ds, """
            INSERT INTO zentriq.sam_licenses (product_id, name, license_type, quantity, unit_cost, currency) VALUES (@p, 'Visio Plan 2', 'subscription', 10, 500, 'INR') RETURNING id
            """, ("p", product)))!;

        var idle = await Device(ds, "PC-IDLE", 200, 120);            // the one to reclaim
        await Device(ds, "PC-BUSY", 200, 2);                         // used two days ago
        await Device(ds, "SRV-IDLE", 200, null, category: "server"); // servers are left out by default
        await Device(ds, "PC-CEO", 200, null, user: "CONTOSO\\ceo"); // excluded user
        await Device(ds, "PC-NEW", 10, null);                        // metered for only 10 days: too early to tell
        await Scalar(ds, "INSERT INTO zentriq.sam_allocations (license_id, asset_id) VALUES (@l, @a)", ("l", license), ("a", idle));

        var rule = (Guid)(await Scalar(ds, """
            INSERT INTO zentriq.sam_reclaim_rules (name, mode, source, product_id, unused_days, notice_days, exclude_users)
            VALUES ('Visio unused', 'preview', 'installed', @p, 90, 7, ARRAY['contoso\ceo']) RETURNING id
            """, ("p", product)))!;

        // Preview: listed only.
        var o = await reclaim.RunAsync(default);
        Assert.Equal(0, o.Found);
        var preview = Assert.Single(await Items(ds, "preview"));
        Assert.Equal(idle, await Scalar(ds, "SELECT asset_id FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", preview)));
        Assert.Contains("last used", (string)(await Scalar(ds, "SELECT reason FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", preview)))!);
        Assert.Equal(0L, await Scalar(ds, "SELECT count(*) FROM zentriq.asset_actions"));

        // Approve first: found, waits.
        await Scalar(ds, "UPDATE zentriq.sam_reclaim_rules SET mode = 'approve' WHERE id = @r", ("r", rule));
        o = await reclaim.RunAsync(default);
        Assert.Equal(1, o.Found);
        Assert.Empty(await Items(ds, "preview"));
        var first = Assert.Single(await Items(ds, "candidate"));

        // Approved: the user is told on the device, the removal is due in 7 days.
        Assert.Equal(1, await reclaim.ApproveAsync([first], null, "admin@contoso.com", default));
        Assert.Equal("notified", await StateOf(ds, first));
        var notice = (string)(await Scalar(ds, "SELECT target FROM zentriq.asset_actions WHERE kind = 'notice' AND asset_id = @a", ("a", idle)))!;
        Assert.Contains("Microsoft Visio Professional 2021", notice);
        Assert.Contains("in 7 day(s)", notice);
        Assert.Contains("device notice", (string)(await Scalar(ds, "SELECT notice FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", first)))!);
        Assert.True((bool)(await Scalar(ds, "SELECT due_at BETWEEN now() + interval '6 days' AND now() + interval '7 days 1 minute' FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", first)))!);

        // Used again in the notice period: kept.
        await Used(ds, idle, 0);
        o = await reclaim.RunAsync(default);
        Assert.Equal(1, o.Kept);
        Assert.Equal("kept", await StateOf(ds, first));

        // Unused again for the period (the use is gone): found again, approved with no notice, removed by the agent.
        await Scalar(ds, "DELETE FROM zentriq.software_usage WHERE asset_id = @a AND day = current_date", ("a", idle));
        await reclaim.RunAsync(default);
        var second = Assert.Single(await Items(ds, "candidate"));
        Assert.Equal(1, await reclaim.ApproveAsync([second], 0, "admin@contoso.com", default));
        Assert.Contains("IT is removing", (string)(await Scalar(ds, "SELECT target FROM zentriq.asset_actions WHERE kind = 'notice' ORDER BY requested_at DESC LIMIT 1"))!);
        o = await reclaim.RunAsync(default);
        Assert.Equal(1, o.Started);
        Assert.Equal("reclaiming", await StateOf(ds, second));
        Assert.Equal("Microsoft Visio Professional 2021", await Scalar(ds, """
            SELECT a.target FROM zentriq.asset_actions a JOIN zentriq.sam_reclaim_items x ON x.action_id = a.id WHERE x.id = @id AND a.kind = 'uninstall'
            """, ("id", second)));
        // Nothing double: another run while the agent is busy starts no second removal.
        Assert.Equal(0, (await reclaim.RunAsync(default)).Started);

        // The agent reports success: reclaimed, the value saved, the allocation freed.
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', detail = 'Uninstalled', completed_at = now() WHERE kind = 'uninstall'");
        o = await reclaim.RunAsync(default);
        Assert.Equal(1, o.Reclaimed);
        Assert.Equal("reclaimed", await StateOf(ds, second));
        Assert.Equal(500m, await Scalar(ds, "SELECT unit_cost FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", second)));
        Assert.Equal("INR", await Scalar(ds, "SELECT currency FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", second)));
        Assert.Equal(0L, await Scalar(ds, "SELECT count(*) FROM zentriq.sam_allocations WHERE asset_id = @a", ("a", idle)));

        // Excluded: never found again. A failed removal can be retried.
        var other = await Device(ds, "PC-IDLE2", 200, 150);
        await reclaim.RunAsync(default);
        var third = (await Ids(ds, "SELECT id FROM zentriq.sam_reclaim_items WHERE asset_id = @a AND state = 'candidate'", ("a", other))).Single();
        Assert.Equal(1, await reclaim.DecideAsync("exclude", [third], "admin@contoso.com", default));
        await reclaim.RunAsync(default);
        Assert.Equal(0L, await Scalar(ds, "SELECT count(*) FROM zentriq.sam_reclaim_items WHERE asset_id = @a AND state = 'candidate'", ("a", other)));
        Assert.Equal(1, await reclaim.DecideAsync("include", [third], "admin@contoso.com", default));
        await reclaim.RunAsync(default);
        var fourth = (await Ids(ds, "SELECT id FROM zentriq.sam_reclaim_items WHERE asset_id = @a AND state = 'candidate'", ("a", other))).Single();
        await reclaim.ApproveAsync([fourth], 0, "admin@contoso.com", default);
        await reclaim.RunAsync(default);
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'failed', detail = 'Uninstall failed with exit code 1603', completed_at = now() WHERE kind = 'uninstall' AND asset_id = @a", ("a", other));
        await reclaim.RunAsync(default);
        Assert.Equal("failed", await StateOf(ds, fourth));
        Assert.Contains("1603", (string)(await Scalar(ds, "SELECT detail FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", fourth)))!);
        Assert.Equal(1, await reclaim.ApproveAsync([fourth], 0, "admin@contoso.com", default));
        Assert.Equal("notified", await StateOf(ds, fourth));

        // Chosen in the console (product page › Reclaim): told first, then removed.
        var chosen = await Device(ds, "PC-CHOSEN", 5, null);
        var (added, skipped) = await reclaim.AddChosenAsync(product, [chosen, Guid.NewGuid()], 3, "admin@contoso.com", default);
        Assert.Single(added);
        Assert.Empty(skipped);   // an unknown device is simply not found
        Assert.Equal("notified", await StateOf(ds, added[0]));
        Assert.Contains("in 3 day(s)", (string)(await Scalar(ds, "SELECT target FROM zentriq.asset_actions WHERE kind = 'notice' AND asset_id = @a", ("a", chosen)))!);

        // Uninstalled some other way while waiting: cancelled.
        await Scalar(ds, "DELETE FROM zentriq.software_inventory WHERE asset_id = @a", ("a", chosen));
        Assert.Equal(1, (await reclaim.RunAsync(default)).Cancelled);
        Assert.Equal("cancelled", await StateOf(ds, added[0]));
    }

    [DbFact]
    public async Task Microsoft_365_licences_of_disabled_users_are_removed_only_when_the_connection_allows_it()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        var calls = new List<string>();
        var status = HttpStatusCode.OK;
        var handler = new Graph(req =>
        {
            var u = req.RequestUri!.AbsoluteUri;
            if (u.Contains("/oauth2/v2.0/token")) return (HttpStatusCode.OK, "{\"access_token\":\"t\"}");
            if (u.Contains("/assignLicense")) { calls.Add(u + " " + req.Content!.ReadAsStringAsync().Result); return (status, status == HttpStatusCode.OK ? "{}" : "{\"error\":{\"code\":\"Authorization_RequestDenied\",\"message\":\"Insufficient privileges\"}}"); }
            return (HttpStatusCode.NotFound, "{}");
        });
        var reclaim = new Reclamation(ds, new M365Sync(ds, protector, handler), new MailService(ds, protector), new AuditWriter(ds));

        var conn = Guid.NewGuid();
        await Scalar(ds, "INSERT INTO zentriq.sam_cloud_connections (id, name, tenant_id, client_id, client_protected) VALUES (@id, 'Contoso', 'contoso.onmicrosoft.com', 'c', @s)",
            ("id", conn), ("s", M365Sync.Protect(protector, conn, "value")));
        const string e3 = "05e9a617-0261-4cee-bb44-138d3ef5d965";
        await Scalar(ds, "INSERT INTO zentriq.sam_cloud_skus (connection_id, sku_id, sku_part, enabled_units, consumed) VALUES (@c, @k, 'SPE_E3', 3, 3)", ("c", conn), ("k", e3));
        await Scalar(ds, """
            INSERT INTO zentriq.sam_cloud_users (connection_id, user_id, upn, account_enabled, last_sign_in, skus) VALUES
              (@c, 'u1', 'anna@contoso.com', true, now() - interval '2 days', ARRAY[@k]),
              (@c, 'u2', 'bob@contoso.com', false, now() - interval '200 days', ARRAY[@k]),
              (@c, 'u3', 'carl@contoso.com', true, now() - interval '200 days', ARRAY[@k])
            """, ("c", conn), ("k", e3));
        var product = (Guid)(await Scalar(ds, "INSERT INTO zentriq.sam_products (name, kind, cloud_skus) VALUES ('Microsoft 365 E3', 'cloud', '{SPE_E3}') RETURNING id"))!;
        await Scalar(ds, "INSERT INTO zentriq.sam_licenses (product_id, name, license_type, quantity, unit_cost, currency) VALUES (@p, 'E3', 'subscription', 3, 3000, 'INR')", ("p", product));
        await Scalar(ds, """
            INSERT INTO zentriq.sam_reclaim_rules (name, mode, source, product_id, unused_days, m365_condition, notice_days)
            VALUES ('E3 of leavers', 'automatic', 'm365', @p, 90, 'disabled', 0)
            """, ("p", product));

        // Automatic, no notice: the disabled user's licence is due at once — but the connection is read only.
        var o = await reclaim.RunAsync(default);
        Assert.Equal(1, o.Found);
        var bob = (await Ids(ds, "SELECT id FROM zentriq.sam_reclaim_items WHERE cloud_user_id = 'u2'")).Single();
        Assert.Equal("failed", await StateOf(ds, bob));
        Assert.Contains("read only", (string)(await Scalar(ds, "SELECT detail FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", bob)))!);
        Assert.Empty(calls);
        Assert.Equal(0L, await Scalar(ds, "SELECT count(*) FROM zentriq.sam_reclaim_items WHERE cloud_user_id IN ('u1','u3')"));   // active / inactive: not this rule

        // Allowed, but the app registration lacks the permission: explained.
        await Scalar(ds, "UPDATE zentriq.sam_cloud_connections SET allow_license_removal = true WHERE id = @id", ("id", conn));
        status = HttpStatusCode.Forbidden;
        await reclaim.ApproveAsync([bob], 0, "admin@contoso.com", default);
        await reclaim.RunAsync(default);
        Assert.Equal("failed", await StateOf(ds, bob));
        Assert.Contains("LicenseAssignment.ReadWrite.All", (string)(await Scalar(ds, "SELECT detail FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", bob)))!);

        // With the permission: removed in Microsoft 365, the user's licences updated at once, the value saved.
        status = HttpStatusCode.OK;
        await reclaim.ApproveAsync([bob], 0, "admin@contoso.com", default);
        o = await reclaim.RunAsync(default);
        Assert.Equal(1, o.Reclaimed);
        Assert.Equal("reclaimed", await StateOf(ds, bob));
        Assert.Contains("/users/u2/assignLicense", calls[^1]);
        Assert.Contains($"\"removeLicenses\":[\"{e3}\"]", calls[^1]);
        Assert.Equal(0, await Scalar(ds, "SELECT cardinality(skus) FROM zentriq.sam_cloud_users WHERE user_id = 'u2'"));
        Assert.Equal(3000m, await Scalar(ds, "SELECT unit_cost FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", bob)));

        // Inactive users with a notice period: a sign-in in between keeps the licence.
        await Scalar(ds, "UPDATE zentriq.sam_reclaim_rules SET m365_condition = 'inactive', notice_days = 7");
        await reclaim.RunAsync(default);
        var carl = (await Ids(ds, "SELECT id FROM zentriq.sam_reclaim_items WHERE cloud_user_id = 'u3'")).Single();
        Assert.Equal("notified", await StateOf(ds, carl));
        await Scalar(ds, "UPDATE zentriq.sam_cloud_users SET last_sign_in = now() WHERE user_id = 'u3'");
        Assert.Equal(1, (await reclaim.RunAsync(default)).Kept);
        Assert.Equal("kept", await StateOf(ds, carl));
    }

    [DbFact]
    public async Task Overlapping_applications_are_found_and_a_retired_one_is_removed_naming_the_standard()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        var reclaim = new Reclamation(ds, new M365Sync(ds, protector), new MailService(ds, protector), new AuditWriter(ds));

        async Task<Guid> Pc(string name, params (string Name, string Publisher)[] sw)
        {
            var a = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family) VALUES (@h, 'endpoint', 'active', 'windows') RETURNING id", ("h", name)))!;
            await using (var cmd = ds.CreateCommand("INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, capabilities, platform, last_checkin_at) VALUES (@a, '1.1.1.163', 'active', @c, 'windows-x64', now())"))
            {
                cmd.Parameters.AddWithValue("a", a);
                cmd.Parameters.AddWithValue("c", new[] { "software-uninstall", "user-notice" });
                await cmd.ExecuteNonQueryAsync();
            }
            foreach (var (n, p) in sw) await Scalar(ds, "INSERT INTO zentriq.software_inventory (asset_id, name, publisher, version) VALUES (@a, @n, @p, '1')", ("a", a), ("n", n), ("p", p));
            return a;
        }
        var both = await Pc("PC-BOTH", ("7-Zip 23.01 (x64)", "Igor Pavlov"), ("WinRAR 6.24 (64-bit)", "win.rar GmbH"), ("Foxit PDF Reader", "Foxit Software Inc."));
        await Pc("PC-7Z", ("7-Zip 23.01 (x64)", "Igor Pavlov"));
        await Pc("PC-FAKE", ("WinRAR 6.24 (64-bit)", "Someone Else"));   // another publisher: not WinRAR
        await Scalar(ds, "INSERT INTO zentriq.software_usage_devices (asset_id, since, reported_at) VALUES (@a, current_date - 100, now())", ("a", both));
        await Scalar(ds, """
            INSERT INTO zentriq.software_usage (asset_id, day, path, exe, product, user_name, minutes, launches)
            VALUES (@a, current_date - 3, 'C:\Program Files\WinRAR\WinRAR.exe', 'WinRAR.exe', 'WinRAR', 'CONTOSO\anna', 5, 1)
            """, ("a", both));

        JsonElement Fn(JsonElement root, string key) => root.GetProperty("functions").EnumerateArray().Single(f => f.GetProperty("key").GetString() == key);
        JsonElement App(JsonElement fn, string key) => fn.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("key").GetString() == key);
        var root = JsonDocument.Parse(await Overlaps.LoadAsync(ds, default)).RootElement;
        var zip = Fn(root, "compression");
        Assert.True(zip.GetProperty("overlap").GetBoolean());
        Assert.Equal(2, zip.GetProperty("installed").GetInt32());
        Assert.Equal(1, zip.GetProperty("devicesWithSeveral").GetInt64());
        Assert.Equal(2, App(zip, "7-zip").GetProperty("stats").GetProperty("devices").GetInt64());
        var rar = App(zip, "winrar").GetProperty("stats");
        Assert.Equal(1, rar.GetProperty("devices").GetInt64());
        Assert.Equal(1, rar.GetProperty("used").GetInt64());
        Assert.Equal(1, rar.GetProperty("metered").GetInt64());
        Assert.False(Fn(root, "pdf").GetProperty("overlap").GetBoolean());   // one PDF reader only

        // A function switched off is not an overlap.
        await Scalar(ds, "INSERT INTO zentriq.software_function_settings (function_key, enabled) VALUES ('compression', false)");
        Assert.False(Fn(JsonDocument.Parse(await Overlaps.LoadAsync(ds, default)).RootElement, "compression").GetProperty("overlap").GetBoolean());
        await Scalar(ds, "UPDATE zentriq.software_function_settings SET enabled = true");

        // One standard per function.
        await Scalar(ds, "INSERT INTO zentriq.software_function_decisions (function_key, app_key, decision) VALUES ('compression', '7-zip', 'standard'), ('compression', 'winrar', 'retire')");
        await Assert.ThrowsAsync<PostgresException>(() => Scalar(ds, "INSERT INTO zentriq.software_function_decisions (function_key, app_key, decision) VALUES ('compression', 'peazip', 'standard')"));

        // Retired: removed with a notice naming the standard; using it does not keep it.
        var product = (Guid)(await Scalar(ds, """
            INSERT INTO zentriq.sam_products (name, publisher, name_patterns, publisher_patterns, needs_license, catalog_key)
            VALUES ('WinRAR', 'win.rar GmbH', '{WinRAR*}', '{win.rar GmbH}', false, 'app:winrar') RETURNING id
            """))!;
        var (added, _) = await reclaim.AddChosenAsync(product, [both], 0, "admin@contoso.com", default, replacement: "7-Zip");
        var id = Assert.Single(added);
        Assert.Equal("retire", await Scalar(ds, "SELECT purpose FROM zentriq.sam_reclaim_items WHERE id = @id", ("id", id)));
        Assert.Contains("7-Zip as the standard", (string)(await Scalar(ds, "SELECT target FROM zentriq.asset_actions WHERE kind = 'notice' AND asset_id = @a", ("a", both)))!);
        await Scalar(ds, """
            INSERT INTO zentriq.software_usage (asset_id, day, path, exe, product, user_name, minutes, launches)
            VALUES (@a, current_date, 'C:\Program Files\WinRAR\WinRAR.exe', 'WinRAR.exe', 'WinRAR', 'CONTOSO\anna', 5, 1)
            """, ("a", both));
        var o = await reclaim.RunAsync(default);
        Assert.Equal(0, o.Kept);
        Assert.Equal(1, o.Started);
        var app = App(Fn(JsonDocument.Parse(await Overlaps.LoadAsync(ds, default)).RootElement, "compression"), "winrar").GetProperty("stats");
        Assert.Equal("retire", app.GetProperty("decision").GetString());
        Assert.Equal(1, app.GetProperty("removing").GetInt64());
    }

    private sealed class Graph(Func<HttpRequestMessage, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (code, body) = answer(request);
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
