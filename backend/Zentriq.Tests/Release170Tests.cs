using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Reports;

namespace Zentriq.Tests;

/// <summary>Build 170: devices offline more than 7, 15, 30, 60 and 90 days in reports (built-in reports and the
/// "Offline for" column).</summary>
public sealed class Release170Tests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public void Offline_for_is_a_report_column_of_assets()
    {
        var col = ReportCatalog.Find("assets")!.Column("offline_for");
        Assert.NotNull(col);
        Assert.Equal(ReportColumnType.Text, col!.Type);
        Assert.Contains("90 days or more", col.Expr);
        Assert.NotNull(ReportCatalog.Find("assets")!.Column("offline_days"));
    }

    [DbFact]
    public async Task Offline_reports_count_devices_by_days_without_contact()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.0.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        // Devices last heard from 1, 10, 20, 40, 70 and 100 days ago.
        foreach (var days in new[] { 1, 10, 20, 40, 70, 100 })
        {
            await using var cmd = ds.CreateCommand("INSERT INTO zentriq.assets (hostname, category, status, os_family, last_seen_at) VALUES (@h, 'endpoint', 'active', 'windows', now() - make_interval(days => @d, hours => 1))");
            cmd.Parameters.AddWithValue("h", $"off-{days}");
            cmd.Parameters.AddWithValue("d", days);
            await cmd.ExecuteNonQueryAsync();
        }

        var builtIn = new Dictionary<string, (string Dataset, string Def)>();
        await using (var c = ds.CreateCommand("SELECT name, dataset, definition::text FROM zentriq.report_definitions WHERE system AND name LIKE 'Devices offline%'"))
        await using (var r = await c.ExecuteReaderAsync())
            while (await r.ReadAsync()) builtIn[r.GetString(0)] = (r.GetString(1), r.GetString(2));
        Assert.Equal(6, builtIn.Count);

        // "More than N days": cumulative, longest first.
        foreach (var (days, expected) in new[] { (7, 5), (15, 4), (30, 3), (60, 2), (90, 1) })
        {
            var (dataset, def) = builtIn[$"Devices offline more than {days} days"];
            var res = await ReportEngine.RunAsync(ds, dataset, ReportSpec.Parse(def), 100, default);
            Assert.Equal(expected, res.Total);
            var host = res.Columns.ToList().FindIndex(x => x.Key == "hostname");
            Assert.Equal("off-100", res.Rows[0][host]);
        }

        // Summary by time offline: one row per range, in order of days.
        var (sds, sdef) = builtIn["Devices offline by time"];
        var sum = await ReportEngine.RunAsync(ds, sds, ReportSpec.Parse(sdef), 100, default);
        var labels = sum.Rows.Select(x => (string?)x[0]).ToList();
        Assert.Equal(["Less than 7 days", "7–14 days", "15–29 days", "30–59 days", "60–89 days", "90 days or more"], labels);
        var count = sum.Columns.ToList().FindIndex(x => x.Key == "count");
        Assert.All(sum.Rows, x => Assert.Equal(1L, Convert.ToInt64(x[count])));
    }
}
