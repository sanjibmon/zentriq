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
    /// <summary>As if nothing had been heard of the retired devices for these hours: everything known about them is that much older.</summary>
    private async Task Away(int hours)
    {
        await using var owner = new NpgsqlConnection(_db.OwnerConnection);
        await owner.OpenAsync();
        await TestDatabase.Exec(owner, $"""
        UPDATE zentriq.assets SET retired_at = retired_at - interval '{hours} hours', last_seen_at = last_seen_at - interval '{hours} hours' WHERE status = 'retired';
        UPDATE zentriq.retired_device_contacts SET last_contact_at = last_contact_at - interval '{hours} hours', returned_at = returned_at - interval '{hours} hours';
        UPDATE zentriq.service_outages SET started_at = started_at - interval '{hours} hours', ended_at = ended_at - interval '{hours} hours';
        ALTER TABLE zentriq.agent_registrations DISABLE TRIGGER tr_agent_registrations_contact;
        UPDATE zentriq.agent_registrations SET last_checkin_at = last_checkin_at - interval '{hours} hours';
        ALTER TABLE zentriq.agent_registrations ENABLE TRIGGER tr_agent_registrations_contact;
        ALTER TABLE zentriq.asset_lifecycle_events DISABLE TRIGGER USER;
        UPDATE zentriq.asset_lifecycle_events SET at = at - interval '{hours} hours';
        ALTER TABLE zentriq.asset_lifecycle_events ENABLE TRIGGER USER;
        """);
    }
    private static async Task Stage(NpgsqlConnection c, Guid id, StageChange change, LifecycleStore.Reactivation? reactivation = null)
    {
        await using var tx = await c.BeginTransactionAsync();
        await LifecycleStore.ChangeAsync(c, tx, id, change, "anna@example.test", default, reactivation: reactivation);
        await tx.CommitAsync();
    }
    private static async Task<Guid> Registered(NpgsqlConnection c, Guid asset) => (Guid)(await One(c, $"""
        INSERT INTO zentriq.agent_registrations (id, asset_id, agent_version, cert_thumbprint, status, hostname, enrolled_at, last_checkin_at)
        VALUES (gen_random_uuid(), '{asset}', '1', md5(random()::text), 'active', 'PC-62', now(), now()) RETURNING id
        """))!;
    private static Task CheckIn(NpgsqlConnection c, Guid registration) => TestDatabase.Exec(c, $"UPDATE zentriq.agent_registrations SET last_checkin_at = clock_timestamp() WHERE id = '{registration}'");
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

        // Nothing is heard for a day. Then a scan sees the adapter: the same record, still retired, because a scan cannot tell
        // whether the device was away. Its agent can: in service again.
        await Away(25);
        t = (DateTime)(await One(c, "SELECT clock_timestamp()"))!;
        var discovery = new DiscoveryAssets(ds, Lic());
        var scan = await discovery.ReconcileAsync(IPAddress.Parse("10.62.1.77"), "pc-62.corp.example.com", Mac, [135, 445], None, Trial(), true, default);
        Assert.Equal((id, false), (scan.Id!.Value, scan.Created));
        Assert.Equal("retired retired", await State(c, id));
        await Agent(c, agent, Doc());
        Assert.Equal("active in_use", await State(c, id));
        Assert.Equal("0 1 0 0", await Moves(c, t));                     // reactivated, not new
        Assert.Equal("seen_again retired in_use agent", await One(c, $"SELECT concat_ws(' ', kind, from_stage, to_stage, detail ->> 'source') FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' ORDER BY id DESC LIMIT 1"));
        Assert.Equal(true, await One(c, $"SELECT first_seen_at = '2025-02-03Z' AND retired_at IS NULL FROM zentriq.assets WHERE id = '{id}'"));

        // Retired again. The absence before this retirement does not count, and a shorter waiting time than 24 hours has no effect.
        await Agent(c, agent, Doc());
        Assert.True(await Retire(c, id));
        await TestDatabase.Exec(c, "INSERT INTO zentriq.system_settings (key, value) VALUES ('lifecycle.reactivate_after_hours', '0')");
        await Agent(c, agent, Doc());
        Assert.Equal("retired retired", await State(c, id));
        await Away(25);
        await Agent(c, agent, Doc());
        Assert.Equal("active in_use", await State(c, id));
        Assert.True(await Retire(c, id));
        Assert.Equal("created retired reactivated retired reactivated retired", await Events(c, id));
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.assets"));
        Assert.Equal(true, await One(c, $"SELECT first_seen_at = '2025-02-03Z' FROM zentriq.assets WHERE id = '{id}'"));
    }

    /// <summary>Retired on a Monday and never switched off: it stays retired for good, however rarely it sends an inventory.</summary>
    [DbFact]
    public async Task A_retired_device_that_never_stops_reporting_stays_retired()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var agent = Guid.NewGuid();
        var id = (await Agent(c, agent, Doc())).AssetId!.Value;
        var reg = await Registered(c, id);
        await Retire(c, id);
        // Check-ins every 6 hours, an inventory only every 48: ten days.
        for (var h = 6; h <= 240; h += 6)
        {
            await Away(6);
            await CheckIn(c, reg);
            if (h % 48 == 0) await Agent(c, agent, Doc());
        }
        Assert.Equal("retired retired", await State(c, id));
        Assert.Equal("created retired", await Events(c, id));
        Assert.Equal(1L, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'seen_again'"));

        // 23 hours without contact are not enough; 24 are, and the check-in that comes before the inventory does not hide them.
        await Away(23);
        await CheckIn(c, reg);
        await Agent(c, agent, Doc());
        Assert.Equal("retired retired", await State(c, id));
        await Away(24);
        await CheckIn(c, reg);
        await CheckIn(c, reg);
        Assert.Equal("retired retired", await State(c, id));             // a check-in alone changes nothing
        await Agent(c, agent, Doc());
        Assert.Equal("active in_use", await State(c, id));
        Assert.Equal("created retired reactivated", await Events(c, id));
    }

    /// <summary>The server was off for a weekend. Every retired device that is still on reports again, and none was away.</summary>
    [DbFact]
    public async Task An_outage_of_the_server_is_not_an_absence_of_the_device()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var agent = Guid.NewGuid();
        var id = (await Agent(c, agent, Doc())).AssetId!.Value;
        await Retire(c, id);
        await Agent(c, agent, Doc());
        await Away(60);
        // Before the worker is back: its last heartbeat tells since when nobody listened.
        await TestDatabase.Exec(c, "INSERT INTO zentriq.worker_heartbeats (worker_id, host_name, version, started_at, last_beat_at) VALUES ('w', 'h', '1', now() - interval '90 hours', now() - interval '59 hours')");
        await Agent(c, agent, Doc());
        Assert.Equal("retired retired", await State(c, id));
        // After it is back: the outage is noted. 59 of 75 hours do not count, the remaining 16 are not enough.
        await TestDatabase.Exec(c, "INSERT INTO zentriq.service_outages VALUES (now() - interval '59 hours', now()); UPDATE zentriq.worker_heartbeats SET last_beat_at = now()");
        Assert.Equal(16, (int)Math.Round((double)(await One(c, "SELECT extract(epoch FROM zentriq.device_absence(now() - interval '75 hours', now()))::float8 / 3600"))!));
        await Agent(c, agent, Doc());
        Assert.Equal("retired retired", await State(c, id));
        // Really away afterwards.
        await Away(30);
        await Agent(c, agent, Doc());
        Assert.Equal("active in_use", await State(c, id));
    }

    [DbFact]
    public async Task A_new_device_with_the_name_or_address_of_a_retired_one_is_new()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var discovery = new DiscoveryAssets(ds, Lic());
        var old = (await Agent(c, Guid.NewGuid(), Doc())).AssetId!.Value;
        await Retire(c, old);
        await Away(100);

        // The successor has the same name and address, but other hardware.
        var successor = await Agent(c, Guid.NewGuid(), Doc(uuid: "4C4C4544-0063-3510-8051-B4C04F4B0063", serial: "5CG063NEW", mac: "3C:52:82:63:10:01"));
        Assert.True(successor.Created);
        // A retired device of which only the name is known, and a new computer that has this name and hardware of its own.
        var named = (Guid)(await One(c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC-NAMED', 'endpoint', 'discovery') RETURNING id"))!;
        await Retire(c, named);
        await Away(100);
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
        await Away(100);
        // A device known only by its name from a scan; then the old computer reports with its hardware.
        var named = (Guid)(await One(c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC-62', 'endpoint', 'discovery') RETURNING id"))!;
        var back = await Agent(c, Guid.NewGuid(), Doc());
        Assert.Equal((old, false), (back.AssetId!.Value, back.Created));
        Assert.Equal("active in_use", await State(c, old));
        Assert.Equal(DBNull.Value, await One(c, $"SELECT serial_number FROM zentriq.assets WHERE id = '{named}'"));   // nothing was written to the other one
    }

    [DbFact]
    public async Task A_disposed_device_comes_back_only_through_a_person()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var agent = Guid.NewGuid();
        var id = (await Agent(c, agent, Doc())).AssetId!.Value;
        var other = (await Agent(c, Guid.NewGuid(), Doc("PC-NEW", "4C4C4544-0064-3510-8051-B4C04F4B0064", "5CG064NEW", "3C:52:82:64:10:01", "10.62.1.64"))).AssetId!.Value;
        await Retire(c, id);
        await Stage(c, id, new StageChange("disposed", DisposedOn: new DateOnly(2026, 5, 1), SanitizationMethod: "purge", SanitizedBy: "IT", SanitizedOn: new DateOnly(2026, 4, 30), CertificateRef: "COD-62"));
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET replaced_by = '{other}' WHERE id = '{id}'");
        // Away and back three times, by its agent, by a new agent and by a scan: always disposed, always reported.
        foreach (var a in new[] { agent, agent, Guid.NewGuid() })
        {
            await Away(100);
            Assert.Equal((id, false), ((await Agent(c, a, Doc())).AssetId!.Value, false));
        }
        await new DiscoveryAssets(ds, Lic()).ReconcileAsync(IPAddress.Parse("10.62.1.77"), "pc-62.corp.example.com", Mac, [135, 445], None, Trial(), true, default);
        Assert.Equal("retired disposed", await State(c, id));
        Assert.Equal("created retired replaced", await Events(c, id));
        Assert.Equal(3L, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'seen_again' AND to_stage = 'disposed'"));

        // A person: with a reason, the licence check and the audit entry, all or nothing.
        var calls = new List<string>();
        LifecycleStore.Reactivation note = (_, _, from, category, _) => { calls.Add(from + " " + category); return Task.CompletedTask; };
        LifecycleStore.Reactivation full = (_, _, _, _, _) => throw new LifecycleValidationException("stage", "no room");
        foreach (var (change, r) in new (StageChange, LifecycleStore.Reactivation?)[] { (new("in_use"), note), (new("in_use", null, " no "), note), (new("in_use", null, "Sold by mistake"), null), (new("in_use", null, "Sold by mistake"), full), (new("in_maintenance", null, "Sold by mistake"), note) })
            await Assert.ThrowsAsync<LifecycleValidationException>(() => Stage(c, id, change, r));
        Assert.Empty(calls);
        Assert.Equal("retired disposed", await State(c, id));
        await Stage(c, id, new StageChange("in_use", null, "Sold by mistake"), note);
        Assert.Equal(["disposed endpoint"], calls);
        Assert.Equal("active in_use", await State(c, id));
        Assert.Equal("created retired replaced reactivated", await Events(c, id));
        Assert.Equal(DBNull.Value, await One(c, $"SELECT replaced_by FROM zentriq.assets WHERE id = '{id}'"));
        Assert.Equal("anna@example.test disposed in_use Sold by mistake", await One(c, $"SELECT concat_ws(' ', actor, from_stage, to_stage, reason) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' ORDER BY id DESC LIMIT 1"));
        // The proof of the disposal is still in the history.
        Assert.Equal("COD-62 IT 2026-04-30 2026-05-01", await One(c, $"SELECT concat_ws(' ', detail ->> 'certificate', detail ->> 'sanitizedBy', detail ->> 'sanitizedOn', detail ->> 'disposedOn') FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'disposed'"));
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
            await Away(30);
            var seen = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => On(x => Agent(x, agent, Doc()))));
            Assert.Equal(6, seen.Count(r => r.AssetId == id && !r.Created));
        }
        Assert.Equal("created" + string.Concat(Enumerable.Repeat(" retired reactivated", rounds)), await Events(c, id));
        Assert.Equal((long)rounds, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'seen_again'"));
        Assert.Equal((long)rounds, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND to_stage = 'retired'"));
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.assets"));
    }

    /// <summary>The first inventory of a new device from two agents and a scan at the same moment: one record.</summary>
    [DbFact]
    public async Task A_new_device_seen_several_times_at_once_is_one_record()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        for (var n = 1; n <= 15; n++)
        {
            var (uuid, serial, mac, ip) = ($"4C4C4544-0{n:000}-3510-8051-B4C04F4B7000", $"5CGNEW{n:000}", $"3C:52:82:70:00:{n:X2}", $"10.62.7.{n}");
            async Task Seen(int i)
            {
                await using var c = await ds.OpenConnectionAsync();
                if (i == 0) await new DiscoveryAssets(ds, Lic()).ReconcileAsync(IPAddress.Parse(ip), null, mac, [135, 445], None, Trial(), true, default);
                else await Agent(c, Guid.NewGuid(), Doc($"NEW-{n}", uuid, serial, mac, ip));
            }
            await Task.WhenAll(Enumerable.Range(0, 5).Select(Seen));
            await using var x = await ds.OpenConnectionAsync();
            Assert.Equal((long)n, await One(x, "SELECT count(*) FROM zentriq.assets"));
        }
    }

    [DbFact]
    public async Task A_full_licence_keeps_the_device_retired()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var id = (await Agent(c, Guid.NewGuid(), Doc())).AssetId!.Value;
        await Retire(c, id);
        await Away(100);
        Assert.True((await Agent(c, Guid.NewGuid(), Doc("PC-X", "4C4C4544-0065-3510-8051-B4C04F4B0065", "5CG065NEW", "3C:52:82:65:10:01", "10.62.1.65"), 1)).Created);
        var full = await Agent(c, Guid.NewGuid(), Doc(), 1);
        Assert.Null(full.AssetId);
        Assert.Contains("not reactivated", full.Note!);
        Assert.Equal("retired retired", await State(c, id));
        Assert.Equal("created retired", await Events(c, id));
        Assert.Equal(id, (await Agent(c, Guid.NewGuid(), Doc(), 2)).AssetId);
        Assert.Equal("active in_use", await State(c, id));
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
