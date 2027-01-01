using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Lifecycle;

namespace Zentriq.Tests;

/// <summary>V0063: lifecycle history and disposal evidence cannot be changed or lost, and limited users see only what is theirs.</summary>
public sealed class LifecycleEvidenceTests : IAsyncLifetime
{
    private const string Denied = "42501", Disposed = "ZQ003";
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.1-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private static async Task<NpgsqlConnection> Open(string cs) { var c = new NpgsqlConnection(cs); await c.OpenAsync(); return c; }
    private static async Task<object?> One(NpgsqlConnection c, string sql) { await using var cmd = new NpgsqlCommand(sql, c); return await cmd.ExecuteScalarAsync(); }
    private static async Task Refused(string state, NpgsqlConnection c, string sql) =>
        Assert.Equal(sql + " " + state, sql + " " + (await Assert.ThrowsAsync<PostgresException>(() => TestDatabase.Exec(c, sql))).SqlState);
    private static async Task<Guid> Device(NpgsqlConnection c, string name, string department = "NULL") =>
        (Guid)(await One(c, $"INSERT INTO zentriq.assets (hostname, category, source, department_id) VALUES ('{name}', 'endpoint', 'manual', {department}) RETURNING id"))!;
    private static async Task Stage(NpgsqlConnection c, Guid id, StageChange change)
    {
        await using var tx = await c.BeginTransactionAsync();
        await LifecycleStore.ChangeAsync(c, tx, id, change, "anna@example.test", default, reactivation: (_, _, _, _, _) => Task.CompletedTask);
        await tx.CommitAsync();
    }
    private static StageChange Disposal(string certificate) => new("disposed", "recycled", DisposedOn: new DateOnly(2026, 5, 1), DisposalVendor: "Recycler Ltd", SanitizationMethod: "purge",
        SanitizedBy: "Ravi Example", SanitizedOn: new DateOnly(2026, 4, 30), CertificateRef: certificate);
    private static async Task<string> History(NpgsqlConnection c, Guid id) =>
        (string)(await One(c, $"SELECT COALESCE(string_agg(kind || COALESCE(':' || person, ''), ' ' ORDER BY id), '') FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}'"))!;

    [DbFact]
    public async Task History_can_only_be_added_to()
    {
        await using var c = await Open(_db.AppConnection);
        await using var owner = await Open(_db.OwnerConnection);
        var id = await Device(c, "PC-1");
        await Stage(c, id, new StageChange("in_use", "assigned", AssignedTo: "Asha Example"));
        var before = await One(c, "SELECT string_agg(e::text, '|' ORDER BY id) FROM zentriq.asset_lifecycle_events e");
        foreach (var sql in new[]
                 {
                     "UPDATE zentriq.asset_lifecycle_events SET person = 'X'", "DELETE FROM zentriq.asset_lifecycle_events", "TRUNCATE zentriq.asset_lifecycle_events",
                     "INSERT INTO zentriq.asset_lifecycle_events (id, asset_id, kind) SELECT id, asset_id, 'stage' FROM zentriq.asset_lifecycle_events ON CONFLICT (id) DO UPDATE SET person = 'X'",
                 })
            foreach (var who in new[] { c, owner }) await Refused(Denied, who, sql);   // not even the owner, by accident
        await Refused(Denied, c, "DELETE FROM zentriq.asset_lifecycle");
        await Refused(Denied, c, "ALTER TABLE zentriq.asset_lifecycle_events DISABLE TRIGGER USER");
        await Refused(Denied, c, $"INSERT INTO zentriq.retired_device_contacts (device_id, last_contact_at) VALUES ('{id}', now())");
        // The protected functions do not work on a table of one's own.
        await Refused(Denied, c, $"CREATE TEMP TABLE fake (LIKE zentriq.assets); CREATE TRIGGER t AFTER UPDATE ON fake FOR EACH ROW EXECUTE FUNCTION zentriq.asset_lifecycle_merge(); INSERT INTO fake SELECT * FROM zentriq.assets; UPDATE fake SET merged_into = id");
        Assert.Equal(before, await One(c, "SELECT string_agg(e::text, '|' ORDER BY id) FROM zentriq.asset_lifecycle_events e"));
    }

    [DbFact]
    public async Task A_merge_keeps_every_entry_and_its_origin()
    {
        await using var c = await Open(_db.AppConnection);
        var (a, b, keep) = (await Device(c, "A"), await Device(c, "B"), await Device(c, "KEEP"));
        await Stage(c, a, new StageChange("in_use", "assigned", AssignedTo: "Asha Example"));
        await Stage(c, b, new StageChange("in_use", "assigned", AssignedTo: "Ravi Example"));
        await Stage(c, keep, new StageChange("in_use", "assigned", AssignedTo: "Mina Example"));
        const string content = "SELECT string_agg((to_jsonb(e) - 'asset_id' - 'origin_asset_id')::text, '|' ORDER BY id) FROM zentriq.asset_lifecycle_events e";
        var before = await One(c, content);
        await DuplicateAssets.MergeAsync(c, b, [a], default, "anna@example.test");
        await DuplicateAssets.MergeAsync(c, keep, [b], default, "anna@example.test");
        Assert.Equal(before, await One(c, content));
        Assert.Equal("assigned:Asha Example assigned:Ravi Example assigned:Mina Example", await History(c, keep));
        Assert.Equal($"{a} {b} -", await One(c, "SELECT string_agg(COALESCE(origin_asset_id::text, '-'), ' ' ORDER BY id) FROM zentriq.asset_lifecycle_events"));
        // A merge that is undone takes the history back with it.
        var late = await Device(c, "LATE");
        await Stage(c, late, new StageChange("in_use", "assigned", AssignedTo: "Omar Example"));
        await using (var tx = await c.BeginTransactionAsync())
        {
            await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET status = 'duplicate', merged_into = '{keep}' WHERE id = '{late}'");
            Assert.Equal("", await History(c, late));
            await tx.RollbackAsync();
        }
        Assert.Equal("assigned:Omar Example", await History(c, late));
    }

    [DbFact]
    public async Task Disposal_evidence_cannot_be_deleted_or_overwritten()
    {
        await using var c = await Open(_db.AppConnection);
        await using var owner = await Open(_db.OwnerConnection);
        var (id, plain) = (await Device(c, "GONE"), await Device(c, "PLAIN"));
        await Stage(c, id, new StageChange("retired", null, "Old"));
        await Stage(c, id, Disposal("COD-1"));
        await Stage(c, plain, new StageChange("in_use", "assigned", AssignedTo: "Asha Example"));
        foreach (var who in new[] { c, owner }) await Refused(Disposed, who, $"DELETE FROM zentriq.assets WHERE id = '{id}'");
        Assert.Equal(Disposed, (await Assert.ThrowsAsync<PostgresException>(() => DuplicateAssets.DeleteAsync(c, [plain, id], default, "anna@example.test"))).SqlState);
        Assert.Equal(2L, await One(c, "SELECT count(*) FROM zentriq.assets"));   // all or nothing

        // Other devices can be deleted; who had them stays known.
        Assert.Equal(1, await DuplicateAssets.DeleteAsync(c, [plain], default, "anna@example.test"));
        Assert.Equal("assigned:Asha Example", await History(c, plain));

        // A correction keeps what was there before, whoever makes it.
        await TestDatabase.Exec(c, $"UPDATE zentriq.asset_lifecycle SET certificate_ref = NULL, sanitized_by = NULL WHERE asset_id = '{id}'");
        Assert.Equal("COD-1 Ravi Example Recycler Ltd 2026-05-01", await One(c, $"SELECT concat_ws(' ', d ->> 'certificate', d ->> 'sanitizedBy', d ->> 'vendor', d ->> 'disposedOn') FROM (SELECT detail -> 'previousDisposal' AS d FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' ORDER BY id DESC LIMIT 1) x"));
        // Other changes of the record are no change of the evidence.
        var n = await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}'");
        await TestDatabase.Exec(c, $"UPDATE zentriq.asset_lifecycle SET notes = 'x' WHERE asset_id = '{id}'");
        Assert.Equal(n, await One(c, $"SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}'"));
        // Back by a person, disposed a second time, back again and deleted: both disposals are still in the history.
        await Stage(c, id, new StageChange("in_stock", null, "Found in the cupboard"));
        await Stage(c, id, new StageChange("retired", null, "Old"));
        await Stage(c, id, Disposal("COD-2"));
        await Stage(c, id, new StageChange("in_stock", null, "Wrong device"));
        Assert.Equal(1, await DuplicateAssets.DeleteAsync(c, [id], default, "anna@example.test"));
        Assert.Equal("COD-1 COD-2", await One(c, $"SELECT string_agg(detail ->> 'certificate', ' ' ORDER BY id) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'disposed'"));
    }

    [DbFact]
    public async Task Limited_users_see_the_history_of_their_devices_and_their_own_audit_entries()
    {
        await using var c = await Open(_db.AppConnection);
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var dep = (Guid)(await One(c, "INSERT INTO zentriq.departments (name) VALUES ('Finance') RETURNING id"))!;
        var user = (Guid)(await One(c, "INSERT INTO zentriq.users (email, display_name, password_hash) VALUES ('ravi@example.test', 'Ravi', 'x') RETURNING id"))!;
        const string role = "finance-only";
        await TestDatabase.Exec(c, $"INSERT INTO zentriq.roles (id, name, scope_department_ids) VALUES ('{role}', 'Finance only', ARRAY['{dep}']::uuid[])");
        await TestDatabase.Exec(c, $"INSERT INTO zentriq.user_roles (user_id, role_id) VALUES ('{user}', '{role}')");
        var (mine, other, gone) = (await Device(c, "MINE", $"'{dep}'"), await Device(c, "OTHER"), await Device(c, "WAS-MINE", $"'{dep}'"));
        foreach (var d in new[] { mine, other, gone }) await Stage(c, d, new StageChange("in_use", "assigned", AssignedTo: "Asha Example"));
        await DuplicateAssets.DeleteAsync(c, [gone], default);
        var audit = new AuditWriter(ds);
        await audit.WriteAsync(new AuditActor(Guid.NewGuid(), "anna@example.test", "10.0.0.1"), "asset.retire", "OTHER");
        await audit.WriteAsync(AuditActor.System("duplicates"), "asset.merge", "OTHER");

        var scopedString = ScopedDataSources.ConnectionStringFor(_db.AppConnection, user);
        await using (var s = await Open(scopedString))
        await using (var sds = NpgsqlDataSource.Create(scopedString))
        {
            Assert.Equal(mine.ToString(), await One(s, "SELECT string_agg(asset_id::text, ' ') FROM zentriq.asset_lifecycle_events"));
            // Their own work is recorded, in the same chain, and is all they see of the audit log.
            await new AuditWriter(sds).WriteAsync(new AuditActor(user, "ravi@example.test", null), "asset.update", "MINE");
            Assert.Equal("asset.update", await One(s, "SELECT string_agg(action, ' ') FROM zentriq.audit_events"));
            foreach (var sql in new[] { "UPDATE zentriq.asset_lifecycle_events SET person = 'X'", "DELETE FROM zentriq.asset_lifecycle_events", "DELETE FROM zentriq.audit_events", "UPDATE zentriq.audit_events SET target = ''", "SELECT count(*) FROM zentriq.log_archives", "SELECT count(*) FROM zentriq.service_outages" })
                await Refused(Denied, s, sql);
            // Merging their own devices moves the history; devices of others stay out of reach.
            var second = await Device(c, "MINE-2", $"'{dep}'");
            await Stage(c, second, new StageChange("in_use", "assigned", AssignedTo: "Mina Example"));
            await DuplicateAssets.MergeAsync(s, mine, [second, other], default, "ravi@example.test");
            Assert.Equal("assigned:Asha Example assigned:Mina Example", await History(c, mine));
            Assert.Equal("assigned:Asha Example", await History(c, other));
            Assert.Equal("active", await One(c, $"SELECT status FROM zentriq.assets WHERE id = '{other}'"));
        }
        Assert.Equal("asset.retire asset.merge asset.update", await One(c, "SELECT string_agg(action, ' ' ORDER BY id) FROM zentriq.audit_events"));
        Assert.Equal(0L, await One(c, "SELECT count(*) FROM (SELECT prev_hash, lag(hash) OVER (ORDER BY id) AS before FROM zentriq.audit_events) x WHERE before IS NOT NULL AND prev_hash <> before"));
    }
}
