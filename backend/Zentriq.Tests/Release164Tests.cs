using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Domain;
using Zentriq.Infrastructure.Accessories;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Executive;
using Zentriq.Infrastructure.Integrations;
using Zentriq.Infrastructure.Lifecycle;
using Zentriq.Infrastructure.Mail;
using Zentriq.Infrastructure.Secrets;

namespace Zentriq.Tests;

/// <summary>Build 164: equipment requests from stock (catalogue, tray and console requests, approval, reservation of IT
/// assets and accessories, waiting for stock, hand-over, cancel and decline) and the executive summary (key figures, goals,
/// status, trends, e-mail).</summary>
public sealed class Release164Tests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    // ---- rules and texts --------------------------------------------------------------------------------------------------

    [Fact]
    public void Model_patterns_and_account_names()
    {
        Assert.Equal("Latitude 54%", EquipmentRequests.ModelLike("Latitude 54*"));
        Assert.Equal("%ThinkPad T14%", EquipmentRequests.ModelLike(" ThinkPad T14 "));
        Assert.Equal(@"%50\%\_off%", EquipmentRequests.ModelLike("50%_off"));
        Assert.Null(EquipmentRequests.ModelLike("  "));
        Assert.Equal("anna.rao", EquipmentRequests.Account(@"CONTOSO\anna.rao"));
        Assert.Equal("anna.rao", EquipmentRequests.Account("anna.rao@contoso.com"));
        Assert.Null(EquipmentRequests.Account(" "));
        Assert.Equal("REQ-000042", EquipmentRequests.Number(42));
    }

    [Fact]
    public void Catalogue_items_are_validated()
    {
        CatalogInput Item(string kind = "asset", string? cls = "laptop", Guid? acc = null, int max = 1) => new("Standard laptop", null, null, kind, cls, null, acc, true, max, true, 0);
        Assert.Equal("", EquipmentRequests.Validate(Item()));
        Assert.Equal("", EquipmentRequests.Validate(Item("accessory", null, Guid.NewGuid(), 3)));
        Assert.StartsWith("name:", EquipmentRequests.Validate(Item() with { Name = " " }));
        Assert.StartsWith("kind:", EquipmentRequests.Validate(Item("software")));
        Assert.StartsWith("assetClass:", EquipmentRequests.Validate(Item(cls: "toaster")));
        Assert.StartsWith("accessoryId:", EquipmentRequests.Validate(Item("accessory", null)));
        Assert.StartsWith("maxQuantity:", EquipmentRequests.Validate(Item(max: 2)));          // devices one at a time
        Assert.StartsWith("maxQuantity:", EquipmentRequests.Validate(Item("accessory", null, Guid.NewGuid(), 51)));
    }

    [Fact]
    public void The_person_is_told_each_step()
    {
        Assert.Equal("Your request REQ-000007 for Standard laptop is ready. Collect it from IT at Pune office.",
            EquipmentRequests.NoticeText("reserved", "REQ-000007", "Standard laptop", 1, "Pune office", null));
        Assert.Contains("IT will hand it over", EquipmentRequests.NoticeText("reserved", "REQ-000007", "Standard laptop", 1, null, null));
        Assert.Contains("2 × Headset", EquipmentRequests.NoticeText("waiting_stock", "REQ-000008", "Headset", 2, null, null));
        Assert.Contains("was not approved: Your laptop is new.", EquipmentRequests.NoticeText("denied", "REQ-000009", "Standard laptop", 1, null, "Your laptop is new."));
        Assert.Contains("cancelled by IT.", EquipmentRequests.NoticeText("cancelled", "REQ-000010", "Headset", 1, null, " "));
    }

    [Fact]
    public void Goal_status_follows_the_direction_and_tolerance()
    {
        Assert.Equal("met", ExecutiveSummary.Status(96, 95, true, "%"));
        Assert.Equal("close", ExecutiveSummary.Status(91, 95, true, "%"));        // within 5 points
        Assert.Equal("behind", ExecutiveSummary.Status(89, 95, true, "%"));
        Assert.Equal("met", ExecutiveSummary.Status(3, 5, false, "count"));
        Assert.Equal("close", ExecutiveSummary.Status(6, 5, false, "count"));     // within max(1, 10 %)
        Assert.Equal("behind", ExecutiveSummary.Status(30, 20, false, "count"));
        Assert.Equal("close", ExecutiveSummary.Status(21, 20, false, "count"));
        Assert.Equal("none", ExecutiveSummary.Status(null, 20, false, "count"));
        Assert.Equal("none", ExecutiveSummary.Status(20, null, false, "count"));
        var pct = ExecutiveSummary.Find("patch_compliance")!;
        Assert.Null(ExecutiveSummary.ValidateGoal(pct, 95, new DateOnly(2027, 3, 31), "Head of IT"));
        Assert.NotNull(ExecutiveSummary.ValidateGoal(pct, 120, null, null));
        Assert.NotNull(ExecutiveSummary.ValidateGoal(ExecutiveSummary.Find("critical_vulns")!, -1, null, null));
        Assert.Equal("95.5 %", ExecutiveSummary.Format(95.5m, "%"));
        Assert.Equal("INR 1,250,000", ExecutiveSummary.Format(1250000m, "money", "INR"));
        Assert.Equal("—", ExecutiveSummary.Format(null, "days"));
    }

    [Fact]
    public void Key_figures_have_valid_keys_modules_and_permissions()
    {
        Assert.Equal(ExecutiveSummary.All.Count, ExecutiveSummary.All.Select(k => k.Key).Distinct().Count());
        foreach (var k in ExecutiveSummary.All)
        {
            Assert.Matches("^[a-z][a-z0-9_]{1,40}$", k.Key);
            Assert.Contains(k.Module, Modules.All);
            Assert.Contains(k.Permission, Permissions.All);
            Assert.Contains(k.Area, ExecutiveSummary.Areas);
            Assert.Contains(k.Unit, new[] { "%", "count", "days", "money", "score" });
            Assert.StartsWith("/", k.Link);
        }
        Assert.True(EventTypes.Exists("lifecycle.request"));
    }

    [Fact]
    public void The_summary_e_mail_lists_each_figure_with_its_goal()
    {
        var def = ExecutiveSummary.Find("patch_compliance")!;
        var (subject, text, html) = ExecutiveSummary.Email("Contoso", new DateOnly(2026, 12, 1),
            [(def, new KpiValue(91.5m, "183 of 200 scanned devices"), new Goal(def.Key, 95, new DateOnly(2027, 3, 31), "Head of IT", null, DateTimeOffset.UtcNow, "admin"), 88m)],
            "https://zentriq.contoso.com/executive");
        Assert.Contains("Contoso", subject);
        Assert.Contains("December 2026", subject);
        Assert.Contains("Devices Without Missing Security Updates: 91.5 % (goal ≥ 95 % by 31 Mar 2027 · Head of IT; Close)", text);
        Assert.Contains("88 %", html);
        Assert.Contains("https://zentriq.contoso.com/executive", html);
        Assert.DoesNotContain("Software &amp; Licences", html);   // areas without figures are left out
    }

    // ---- PostgreSQL ----------------------------------------------------------------------------------------------------------

    private static async Task<object?> Scalar(NpgsqlDataSource ds, string sql, params (string, object)[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<Guid> Location(NpgsqlDataSource ds, string name) =>
        (Guid)(await Scalar(ds, "INSERT INTO zentriq.locations (name) VALUES (@n) RETURNING id", ("n", name)))!;

    /// <summary>A laptop in stock (not seen by Zentriq yet).</summary>
    private static async Task<Guid> Stock(NpgsqlDataSource ds, string serial, string make, string model, Guid location, string status = "new")
    {
        var id = (Guid)(await Scalar(ds, """
            INSERT INTO zentriq.assets (serial_number, manufacturer, model, category, device_type, status, location_id) VALUES (@s, @m, @mo, 'endpoint', 'laptop', 'active', @l) RETURNING id
            """, ("s", serial), ("m", make), ("mo", model), ("l", location)))!;
        await Scalar(ds, "UPDATE zentriq.asset_lifecycle SET stage = 'in_stock', status = @st, auto_deploy = true, in_service_date = NULL WHERE asset_id = @a", ("st", status), ("a", id));
        return id;
    }

    private static async Task<(string Stage, string Status, string? Person)> Lifecycle(NpgsqlDataSource ds, Guid asset)
    {
        await using var cmd = ds.CreateCommand("SELECT stage, status, assigned_to FROM zentriq.asset_lifecycle WHERE asset_id = @a");
        cmd.Parameters.AddWithValue("a", asset);
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        return (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
    }

    private static async Task<string> StateOf(NpgsqlDataSource ds, Guid id) => (string)(await Scalar(ds, "SELECT state FROM zentriq.equipment_requests WHERE id = @id", ("id", id)))!;

    private (NpgsqlDataSource Ds, EquipmentRequests Requests) Services()
    {
        var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        return (ds, new EquipmentRequests(ds, new MailService(ds, protector), new AuditWriter(ds)));
    }

    [DbFact]
    public async Task Laptops_are_requested_approved_reserved_at_the_persons_location_waited_for_and_handed_over()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        var (ds, requests) = Services();
        await using var _ = ds;
        var pune = await Location(ds, "Pune office");
        var mumbai = await Location(ds, "Mumbai office");
        await Scalar(ds, "INSERT INTO zentriq.lifecycle_people (name, email, location_id) VALUES ('Anna Rao', 'anna.rao@contoso.com', @l)", ("l", pune));
        var pc = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family) VALUES ('PC-ANNA', 'endpoint', 'active', 'windows') RETURNING id"))!;
        await using (var cmd = ds.CreateCommand("INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, capabilities, platform, last_checkin_at) VALUES (@a, '1.1.1.164', 'active', @c, 'windows-x64', now())"))
        {
            cmd.Parameters.AddWithValue("a", pc);
            cmd.Parameters.AddWithValue("c", new[] { "user-notice" });
            await cmd.ExecuteNonQueryAsync();
        }
        var inMumbai = await Stock(ds, "LAT-1", "Dell Inc.", "Latitude 5440", mumbai);
        var inPune = await Stock(ds, "LAT-2", "Dell Inc.", "Latitude 5440", pune, "refurbished");
        await Stock(ds, "HP-1", "HP", "EliteBook 840 G10", pune);   // not a Latitude: never chosen
        Assert.Equal("%Latitude 54%", await Scalar(ds, "SELECT '%' || zentriq.request_model_like('Latitude 54*')"));   // SQL and C# agree
        Assert.Equal(EquipmentRequests.ModelLike("50%_off"), await Scalar(ds, "SELECT zentriq.request_model_like('50%_off')"));

        var item = await requests.SaveCatalogAsync(null, new CatalogInput("Standard laptop", "14-inch business laptop", "Computers", "asset", "laptop", "Latitude*", null, true, 1, true, 0), "admin", default);
        Assert.Equal(2L, await Scalar(ds, $"SELECT {EquipmentRequests.AvailableSql} FROM zentriq.request_catalog c WHERE c.id = @id", ("id", item)));

        // From the tray: the Windows account finds the person in the directory (e-mail anna.rao@…); IT approves first.
        var anna = await requests.SubmitAsync(new NewRequest(item, 1, "My laptop broke", null, "tray", pc, @"CONTOSO\anna.rao"), "agent:1", default);
        Assert.Equal("submitted", anna.State);
        Assert.Equal("Anna Rao", await Scalar(ds, "SELECT person FROM zentriq.equipment_requests WHERE id = @id", ("id", anna.Id)));
        Assert.Equal(pune, await Scalar(ds, "SELECT location_id FROM zentriq.equipment_requests WHERE id = @id", ("id", anna.Id)));
        var dup = await Assert.ThrowsAsync<RequestException>(() => requests.SubmitAsync(new NewRequest(item, 1, "Again", null, "tray", pc, @"CONTOSO\anna.rao"), "agent:1", default));
        Assert.Equal(409, dup.Status);
        Assert.Equal("reason", (await Assert.ThrowsAsync<RequestException>(() => requests.SubmitAsync(new NewRequest(item, 1, " ", null, "tray", pc, @"CONTOSO\ben"), "agent:1", default))).Field);

        // Approved: the laptop at her location is reserved (even though refurbished) and she is told on her device.
        Assert.Equal("reserved", await requests.ApproveAsync(anna.Id, "admin", null, null, default));
        Assert.Equal(inPune, await Scalar(ds, "SELECT reserved_asset_id FROM zentriq.equipment_requests WHERE id = @id", ("id", anna.Id)));
        Assert.Equal(("in_stock", "reserved", (string?)null), await Lifecycle(ds, inPune));
        var notice = (string)(await Scalar(ds, "SELECT target FROM zentriq.asset_actions WHERE kind = 'notice' AND asset_id = @a AND argument = 'CONTOSO\\anna.rao'", ("a", pc)))!;
        Assert.Contains($"Your request {EquipmentRequests.Number(anna.Number)} for Standard laptop is ready. Collect it from IT at Pune office.", notice);
        Assert.Equal(409, (await Assert.ThrowsAsync<RequestException>(() => requests.ApproveAsync(anna.Id, "admin", null, null, default))).Status);

        // Entered by IT: approved at once; the other Latitude is reserved. A third waits for stock.
        var ben = await requests.SubmitAsync(new NewRequest(item, 1, null, null, "console", Person: "Ben Shah", Email: "ben@contoso.com"), "admin", default);
        Assert.Equal("reserved", ben.State);
        Assert.Equal(inMumbai, await Scalar(ds, "SELECT reserved_asset_id FROM zentriq.equipment_requests WHERE id = @id", ("id", ben.Id)));
        var cara = await requests.SubmitAsync(new NewRequest(item, 1, null, null, "console", Person: "Cara Dsouza"), "admin", default);
        Assert.Equal("waiting_stock", cara.State);
        Assert.Equal(true, await Scalar(ds, "SELECT waited_for_stock FROM zentriq.equipment_requests WHERE id = @id", ("id", cara.Id)));
        Assert.Equal(0, await requests.AllocateAsync("system", default));
        Assert.Equal(0L, await Scalar(ds, $"SELECT {EquipmentRequests.AvailableSql} FROM zentriq.request_catalog c WHERE c.id = @id", ("id", item)));

        // Ben's request is cancelled: his laptop goes back to stock (New) and Cara gets it at the next allocation.
        await requests.CancelAsync(ben.Id, "admin", "Joined another team", null, default);
        Assert.Equal("cancelled", await StateOf(ds, ben.Id));
        Assert.Equal(("in_stock", "new", (string?)null), await Lifecycle(ds, inMumbai));
        Assert.Equal(1, await requests.AllocateAsync("system", default));
        Assert.Equal("reserved", await StateOf(ds, cara.Id));
        Assert.Equal(inMumbai, await Scalar(ds, "SELECT reserved_asset_id FROM zentriq.equipment_requests WHERE id = @id", ("id", cara.Id)));

        // From the tray, only the person's own request can be cancelled.
        Assert.Equal(403, (await Assert.ThrowsAsync<RequestException>(() => requests.CancelAsync(anna.Id, "agent:1", null, (pc, @"CONTOSO\ben"), default))).Status);

        // Handed over: assigned to her in the lifecycle; the request is fulfilled from stock.
        var msg = await requests.FulfilAsync(anna.Id, "admin", new Handover(), default);
        Assert.Contains("handed over to Anna Rao", msg);
        Assert.Equal(("in_use", "assigned", "Anna Rao"), await Lifecycle(ds, inPune));
        Assert.Equal("anna.rao@contoso.com", await Scalar(ds, "SELECT assigned_email FROM zentriq.asset_lifecycle WHERE asset_id = @a", ("a", inPune)));
        Assert.Equal("fulfilled", await StateOf(ds, anna.Id));
        Assert.Equal(inPune, await Scalar(ds, "SELECT fulfilled_asset_id FROM zentriq.equipment_requests WHERE id = @id", ("id", anna.Id)));
        Assert.Equal(409, (await Assert.ThrowsAsync<RequestException>(() => requests.DenyAsync(anna.Id, "admin", "Too late", default))).Status);

        // Declining needs a reason the person sees.
        var dan = await requests.SubmitAsync(new NewRequest(item, 1, "Second screen", null, "tray", pc, @"CONTOSO\dan"), "agent:1", default);
        Assert.Equal("note", (await Assert.ThrowsAsync<RequestException>(() => requests.DenyAsync(dan.Id, "admin", " ", default))).Field);
        await requests.DenyAsync(dan.Id, "admin", "Your laptop is new.", default);
        Assert.Equal("denied", await StateOf(ds, dan.Id));
        Assert.Contains("was not approved: Your laptop is new.", (string)(await Scalar(ds, "SELECT target FROM zentriq.asset_actions WHERE kind = 'notice' AND argument = 'CONTOSO\\dan'"))!);

        // An item with open requests cannot be deleted.
        Assert.Equal(409, (await Assert.ThrowsAsync<RequestException>(() => requests.DeleteCatalogAsync(item, default))).Status);

        // The executive summary measures it.
        await using var conn = await ds.OpenConnectionAsync();
        var values = await ExecutiveSummary.MeasureAsync(conn, [ExecutiveSummary.Find("request_days")!, ExecutiveSummary.Find("requests_from_stock")!], default);
        Assert.NotNull(values["request_days"].Value);
        Assert.Equal(100m, values["requests_from_stock"].Value);
    }

    [DbFact]
    public async Task Accessories_are_reserved_from_free_stock_and_issued_on_hand_over()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        var (ds, requests) = Services();
        await using var _ = ds;
        var pune = await Location(ds, "Pune office");
        var headset = (Guid)(await Scalar(ds, "INSERT INTO zentriq.accessory_items (name, category) VALUES ('Jabra Evolve2 40', 'Headset') RETURNING id"))!;
        async Task Receive(int n)
        {
            await using var conn = await ds.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await AccessoryStore.ApplyAsync(conn, tx, new Movement("receive", pune, [new MovementLine(headset, n, 40m)], ByName: "test"), default);
            await tx.CommitAsync();
        }
        await Receive(3);
        var item = await requests.SaveCatalogAsync(null, new CatalogInput("Headset", null, "Accessories", "accessory", null, null, headset, false, 2, true, 0), "admin", default);
        var pc = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family, location_id) VALUES ('PC-ANNA', 'endpoint', 'active', 'windows', @l) RETURNING id", ("l", pune)))!;

        // No approval needed: reserved at once; 1 of 3 stays free.
        var anna = await requests.SubmitAsync(new NewRequest(item, 2, "Calls", null, "tray", pc, @"CONTOSO\anna"), "agent:1", default);
        Assert.Equal("reserved", anna.State);
        Assert.Equal(1L, await Scalar(ds, $"SELECT {EquipmentRequests.AvailableSql} FROM zentriq.request_catalog c WHERE c.id = @id", ("id", item)));
        Assert.Equal("quantity", (await Assert.ThrowsAsync<RequestException>(() => requests.SubmitAsync(new NewRequest(item, 3, "x", null, "console", Person: "Ben"), "admin", default))).Field);
        var ben = await requests.SubmitAsync(new NewRequest(item, 2, null, null, "console", Person: "Ben Shah"), "admin", default);
        Assert.Equal("waiting_stock", ben.State);

        // Hand-over issues the reserved quantity from stock.
        await requests.FulfilAsync(anna.Id, "admin", new Handover(), default);
        Assert.Equal(1, await Scalar(ds, "SELECT quantity FROM zentriq.accessory_stock WHERE item_id = @i AND location_id = @l", ("i", headset), ("l", pune)));
        Assert.Equal("REQ-" + anna.Number.ToString("000000"), await Scalar(ds, "SELECT reference FROM zentriq.accessory_movements WHERE kind = 'issue'"));
        await using (var conn = await ds.OpenConnectionAsync())
            Assert.Equal(2, await AccessoryStore.HeldAsync(conn, null, headset, AccessoryStore.PersonKey(@"CONTOSO\anna")!, default));

        // Stock received: Ben's request is reserved by the next allocation.
        await Receive(2);
        Assert.Equal(1, await requests.AllocateAsync("system", default));
        Assert.Equal("reserved", await StateOf(ds, ben.Id));
        Assert.Equal(pune, await Scalar(ds, "SELECT reserved_location_id FROM zentriq.equipment_requests WHERE id = @id", ("id", ben.Id)));
    }

    [DbFact]
    public async Task Every_key_figure_is_measured_and_snapshots_give_the_trend()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        for (var i = 0; i < 4; i++)
        {
            var a = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family) VALUES (@h, 'endpoint', 'active', 'windows') RETURNING id", ("h", $"PC-{i}")))!;
            if (i < 3) await Scalar(ds, "INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, capabilities, platform) VALUES (@a, '1.1.1.164', 'active', '{}', 'windows-x64')", ("a", a));
        }

        // Every figure's query runs against the schema.
        await using (var conn = await ds.OpenConnectionAsync())
        {
            var all = await ExecutiveSummary.MeasureAsync(conn, ExecutiveSummary.All, default);
            Assert.Equal(ExecutiveSummary.All.Count, all.Count);
            foreach (var (k, v) in all) Assert.False(v.Detail?.StartsWith("Could not be measured") ?? false, $"{k}: {v.Detail}");
            Assert.Equal(75m, all["agent_coverage"].Value);
            Assert.Equal("3 of 4 computers and servers", all["agent_coverage"].Detail);
            Assert.Equal(0m, all["critical_vulns"].Value);
            Assert.Null(all["patch_compliance"].Value);   // nothing scanned yet
        }

        // Snapshots: today's value, replaced by later runs the same day; 30 days ago and the months give the trend.
        Assert.Equal(ExecutiveSummary.All.Count, await ExecutiveSummary.SnapshotAsync(ds, default));
        Assert.Equal(ExecutiveSummary.All.Count, await ExecutiveSummary.SnapshotAsync(ds, default));
        Assert.Equal((long)ExecutiveSummary.All.Count, await Scalar(ds, "SELECT count(*) FROM zentriq.kpi_snapshots"));
        await Scalar(ds, "INSERT INTO zentriq.kpi_snapshots (kpi, day, value) VALUES ('agent_coverage', current_date - 31, 50), ('agent_coverage', current_date - 70, 40)");
        await using (var conn = await ds.OpenConnectionAsync())
        {
            var trends = await ExecutiveSummary.TrendsAsync(conn, default);
            Assert.Equal(50m, trends["agent_coverage"].MonthAgo);
            Assert.Contains(trends["agent_coverage"].Months, m => m.Value == 75m);
            Assert.True(trends["agent_coverage"].Months.Count >= 2);

            await Scalar(ds, "INSERT INTO zentriq.exec_goals (kpi, target, due_date, owner) VALUES ('agent_coverage', 95, '2027-03-31', 'Head of IT')");
            var goal = (await ExecutiveSummary.GoalsAsync(conn, default))["agent_coverage"];
            Assert.Equal(95m, goal.Target);
            Assert.Equal("behind", ExecutiveSummary.Status(75m, goal.Target, true, "%"));
        }

        // Settings round-trip.
        await ExecutiveSummary.SaveSettingsAsync(ds, new ExecutiveSettings { MonthlyEmail = true, Recipients = ["cio@contoso.com"] }, default);
        var s = await ExecutiveSummary.SettingsAsync(ds, default);
        Assert.True(s.MonthlyEmail);
        Assert.Equal(new[] { "cio@contoso.com" }, s.Recipients);
    }
}
