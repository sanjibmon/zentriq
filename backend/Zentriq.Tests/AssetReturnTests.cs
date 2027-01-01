using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Application.Licensing;
using Zentriq.Domain.Licensing;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Infrastructure.Lifecycle;
using Zentriq.Inventory;
using Zentriq.Worker.Discovery;

namespace Zentriq.Tests;

/// <summary>
/// New, retired, reactivated and removed devices through the code that agents and scans use: a retired device that is seen again
/// keeps its record, its first discovery and its history, and is never counted as new.
/// </summary>
public sealed class AssetReturnTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.1-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private static LicenseStatus Trial(int devices = 500) => new(LicenseMode.Trial, "trial", null, 14, ["*"], new Dictionary<string, int> { ["devices"] = devices }, null, null);
    private static LicensingService Lic() => new(null!, null!, null!, null!, null!);
    private static readonly Fingerprint None = new();
    private const string Uuid = "4C4C4544-0062-3510-8051-B4C04F4B0062", Serial = "5CG062XYZ", Mac = "3C:52:82:62:10:01";

    private static InventoryDocument Doc(string host = "PC-62", string uuid = Uuid, string serial = Serial, string mac = Mac, string ip = "10.62.1.10")
    {
        var d = new InventoryDocument { Source = "agent", CollectorVersion = "test" };
        d.Device.Hostname = host; d.Device.Manufacturer = "Dell Inc."; d.Device.Model = "OptiPlex 7010"; d.Device.SmbiosUuid = uuid; d.Device.SerialNumber = serial;
        d.Device.Category = "endpoint"; d.Os.Family = "windows"; d.Os.Name = "Windows 11 Pro";
        d.Network.Add(new NetworkAdapter { Name = "Ethernet", Mac = mac, Ipv4 = [ip] });
        return d;
    }
    private static async Task<object?> One(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        return await cmd.ExecuteScalarAsync();
    }
    private static Task<ApplyResult> Agent(NpgsqlConnection c, Guid agent, InventoryDocument doc, int licence = 500) =>
        new InventoryStore(Lic()).ApplyAsync(c, doc, new MatchHints(AgentId: agent), Trial(licence), default);
    private static async Task<bool> Retire(NpgsqlConnection c, Guid id)
    {
        await using var tx = await c.BeginTransactionAsync();
        var changed = await LifecycleStore.RetireAsync(c, tx, id, "Retired from the device inventory", "anna@example.test", default);
        await tx.CommitAsync();
        return changed;
    }
    /// <summary>As if the retirement had been longer ago.</summary>
    private static Task Earlier(NpgsqlConnection c, int hours) => TestDatabase.Exec(c, $"UPDATE zentriq.assets SET retired_at = retired_at - interval '{hours} hours' WHERE status = 'retired'");
    private static async Task<string> State(NpgsqlConnection c, Guid id) => (string)(await One(c, $"SELECT a.status || ' ' || l.stage FROM zentriq.assets a JOIN zentriq.asset_lifecycle l ON l.asset_id = a.id WHERE a.id = '{id}'"))!;
    private static async Task<string> Events(NpgsqlConnection c, Guid id) => (string)(await One(c, $"SELECT string_agg(event_type, ' ' ORDER BY id) FROM zentriq.asset_inventory_events WHERE device_id = '{id}'"))!;
    private static async Task<string> Moves(NpgsqlConnection c, DateTime from) => (string)(await One(c, $"""
        SELECT concat_ws(' ', COALESCE(sum(added), 0), COALESCE(sum(reactivated), 0), COALESCE(sum(newly_retired), 0), COALESCE(sum(removed_merged + removed_deleted + removed_other), 0))
          FROM zentriq.asset_inventory_movements('{from:O}', clock_timestamp())
        """))!;

    [DbFact]
    public async Task Retired_rediscovered_reactivated_and_retired_again_is_one_record()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var agent = Guid.NewGuid();
        var t = (DateTime)(await One(c, "SELECT clock_timestamp()"))!;
        var id = (await Agent(c, agent, Doc())).AssetId!.Value;
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET first_seen_at = '2025-02-03Z' WHERE id = '{id}'");
        Assert.Equal("1 0 0 0", await Moves(c, t));                     // new

        t = (DateTime)(await One(c, "SELECT clock_timestamp()"))!;
        Assert.True(await Retire(c, id));
        Assert.False(await Retire(c, id));                              // twice: nothing happens twice
        Assert.Equal("retired retired", await State(c, id));
        Assert.Equal("0 0 1 0", await Moves(c, t));

        // Still switched on: it stays retired, gets no second record, and the note is made once.
        foreach (var _ in new[] { 1, 2 })
        {
            var r = await Agent(c, agent, Doc());
            Assert.Equal((id, false), (r.AssetId!.Value, r.Created));
        }
        Assert.Equal("retired retired", await State(c, id));
        Assert.Equal(1L, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'seen_again' AND to_stage = 'retired'"));

        // A day later a scan without an agent sees the adapter: the same record, in service again.
        await Earlier(c, 25);
        t = (DateTime)(await One(c, "SELECT clock_timestamp()"))!;
        var discovery = new DiscoveryAssets(ds, Lic());
        var scan = await discovery.ReconcileAsync(IPAddress.Parse("10.62.1.77"), "pc-62.corp.example.com", Mac, [135, 445], None, Trial(), true, default);
        Assert.Equal((id, false), (scan.Id!.Value, scan.Created));
        Assert.Equal("active in_use", await State(c, id));
        Assert.Equal("0 1 0 0", await Moves(c, t));                     // reactivated, not new
        Assert.Equal("seen_again retired in_use discovery", await One(c, $"SELECT concat_ws(' ', kind, from_stage, to_stage, detail ->> 'source') FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' ORDER BY id DESC LIMIT 1"));
        Assert.Equal(true, await One(c, $"SELECT first_seen_at = '2025-02-03Z' AND retired_at IS NULL FROM zentriq.assets WHERE id = '{id}'"));

        // The agent comes back as well: nothing more to record. Then retired again, and back through the agent at once (setting 0).
        await Agent(c, agent, Doc());
        Assert.True(await Retire(c, id));
        await TestDatabase.Exec(c, "INSERT INTO zentriq.system_settings (key, value) VALUES ('lifecycle.reactivate_after_hours', '0')");
        await Agent(c, agent, Doc());
        Assert.Equal("active in_use", await State(c, id));
        Assert.True(await Retire(c, id));
        Assert.Equal("created retired reactivated retired reactivated retired", await Events(c, id));
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.assets"));
        Assert.Equal(true, await One(c, $"SELECT first_seen_at = '2025-02-03Z' FROM zentriq.assets WHERE id = '{id}'"));
    }

    [DbFact]
    public async Task A_new_device_with_the_name_or_address_of_a_retired_one_is_new()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var discovery = new DiscoveryAssets(ds, Lic());
        var old = (await Agent(c, Guid.NewGuid(), Doc())).AssetId!.Value;
        await Retire(c, old);
        await Earlier(c, 100);

        // The successor has the same name and address, but other hardware.
        var successor = await Agent(c, Guid.NewGuid(), Doc(uuid: "4C4C4544-0063-3510-8051-B4C04F4B0063", serial: "5CG063NEW", mac: "3C:52:82:63:10:01"));
        Assert.True(successor.Created);
        // A retired device of which only the name is known, and a new computer that has this name and hardware of its own.
        var named = (Guid)(await One(c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC-NAMED', 'endpoint', 'discovery') RETURNING id"))!;
        await Retire(c, named);
        await Earlier(c, 100);
        Assert.True((await Agent(c, Guid.NewGuid(), Doc("PC-NAMED", "4C4C4544-0066-3510-8051-B4C04F4B0066", "5CG066NEW", "3C:52:82:66:10:01", "10.62.1.66"))).Created);
        Assert.Equal("retired retired", await State(c, named));
        // Only an address, or only a name: no proof.
        Assert.True((await discovery.ReconcileAsync(IPAddress.Parse("10.62.9.9"), "pc-other", null, [443], None, Trial(), true, default)).Created);
        // A copy of the machine (same hardware identity, other adapter and name) is a case for a person.
        Assert.True((await Agent(c, Guid.NewGuid(), Doc(host: "CLONE-1", mac: "3C:52:82:99:10:01"))).Created);
        Assert.Equal("retired retired", await State(c, old));
        Assert.Equal("created retired", await Events(c, old));
    }

    [DbFact]
    public async Task The_hardware_decides_when_a_new_device_has_taken_the_name()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var old = (await Agent(c, Guid.NewGuid(), Doc())).AssetId!.Value;
        await Retire(c, old);
        await Earlier(c, 100);
        // A device known only by its name from a scan; then the old computer reports with its hardware.
        var named = (Guid)(await One(c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC-62', 'endpoint', 'discovery') RETURNING id"))!;
        var back = await Agent(c, Guid.NewGuid(), Doc());
        Assert.Equal((old, false), (back.AssetId!.Value, back.Created));
        Assert.Equal("active in_use", await State(c, old));
        Assert.Equal(DBNull.Value, await One(c, $"SELECT serial_number FROM zentriq.assets WHERE id = '{named}'"));   // nothing was written to the other one
    }

    [DbFact]
    public async Task Disposed_and_replaced_devices_come_back_as_themselves()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var id = (await Agent(c, Guid.NewGuid(), Doc())).AssetId!.Value;
        var other = (await Agent(c, Guid.NewGuid(), Doc("PC-NEW", "4C4C4544-0064-3510-8051-B4C04F4B0064", "5CG064NEW", "3C:52:82:64:10:01", "10.62.1.64"))).AssetId!.Value;
        await Retire(c, id);
        await using (var tx = await c.BeginTransactionAsync())
        {
            await LifecycleStore.ChangeAsync(c, tx, id, new StageChange("disposed", DisposedOn: new DateOnly(2026, 5, 1), SanitizationMethod: "not_required"), "anna@example.test", default);
            await tx.CommitAsync();
        }
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET replaced_by = '{other}' WHERE id = '{id}'");
        await Earlier(c, 100);
        await Agent(c, Guid.NewGuid(), Doc());
        Assert.Equal("active in_use", await State(c, id));
        Assert.Equal(DBNull.Value, await One(c, $"SELECT replaced_by FROM zentriq.assets WHERE id = '{id}'"));
        // What was known about the disposal stays in the history.
        Assert.Equal($"disposed {other}", await One(c, $"SELECT from_stage || ' ' || (detail ->> 'replacedBy') FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'seen_again'"));
        Assert.Equal("created retired replaced reactivated", await Events(c, id));
    }

    [DbFact]
    public async Task Two_observations_at_once_reactivate_once_and_two_people_retire_once()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var agent = Guid.NewGuid();
        var id = (await Agent(c, agent, Doc())).AssetId!.Value;
        async Task<T> On<T>(Func<NpgsqlConnection, Task<T>> f) { await using var x = new NpgsqlConnection(_db.AppConnection); await x.OpenAsync(); return await f(x); }
        const int rounds = 12;
        for (var round = 0; round < rounds; round++)
        {
            var retired = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => On(x => Retire(x, id))));
            Assert.Equal(1, retired.Count(r => r));
            await Earlier(c, 30);
            var seen = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => On(x => Agent(x, agent, Doc()))));
            Assert.Equal(6, seen.Count(r => r.AssetId == id && !r.Created));
        }
        Assert.Equal("created" + string.Concat(Enumerable.Repeat(" retired reactivated", rounds)), await Events(c, id));
        Assert.Equal((long)rounds, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'seen_again'"));
        Assert.Equal((long)rounds, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND to_stage = 'retired'"));
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.assets"));
    }

    [DbFact]
    public async Task A_full_licence_keeps_the_device_retired()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var id = (await Agent(c, Guid.NewGuid(), Doc())).AssetId!.Value;
        await Retire(c, id);
        await Earlier(c, 100);
        Assert.True((await Agent(c, Guid.NewGuid(), Doc("PC-X", "4C4C4544-0065-3510-8051-B4C04F4B0065", "5CG065NEW", "3C:52:82:65:10:01", "10.62.1.65"), 1)).Created);
        var full = await Agent(c, Guid.NewGuid(), Doc(), 1);
        Assert.Null(full.AssetId);
        Assert.Contains("not reactivated", full.Note!);
        Assert.Equal("retired retired", await State(c, id));
        Assert.Equal("created retired", await Events(c, id));
        Assert.Equal(id, (await Agent(c, Guid.NewGuid(), Doc(), 2)).AssetId);
    }

    [DbFact]
    public async Task Retiring_works_from_every_stage_repairs_old_records_and_is_undone_as_a_whole()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        foreach (var stage in new[] { "planned", "on_order", "in_stock", "in_use", "in_maintenance", "missing" })
        {
            var id = (Guid)(await One(c, $"INSERT INTO zentriq.assets (hostname, category, source) VALUES ('{stage}', 'endpoint', 'manual') RETURNING id"))!;
            await TestDatabase.Exec(c, $"UPDATE zentriq.asset_lifecycle SET stage = '{stage}', status = '{LifecycleStore.DefaultStatus(stage, null)}' WHERE asset_id = '{id}'");
            await using (var tx = await c.BeginTransactionAsync())
            {
                await LifecycleStore.RetireAsync(c, tx, id, "Test of the rollback", "anna@example.test", default);
                await tx.RollbackAsync();
            }
            Assert.Equal($"active {stage}", await State(c, id));
            Assert.Equal("created", await Events(c, id));
            Assert.True(await Retire(c, id));
            Assert.Equal("retired retired", await State(c, id));
            Assert.Equal($"{stage} retired", await One(c, $"SELECT from_stage || ' ' || to_stage FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}'"));
        }
        // Retired before this change, without the stage: retiring again puts the stage right, without a second retirement.
        var half = (Guid)(await One(c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('half', 'endpoint', 'manual') RETURNING id"))!;
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET status = 'retired', retired_at = now() WHERE id = '{half}'");
        Assert.Equal("retired in_use", await State(c, half));
        Assert.True(await Retire(c, half));
        Assert.Equal("retired retired", await State(c, half));
        Assert.Equal("created retired", await Events(c, half));
    }
}
