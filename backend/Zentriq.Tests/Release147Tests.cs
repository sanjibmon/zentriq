using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Application.Licensing;
using Zentriq.Domain.Licensing;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Licenses;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Inventory;

namespace Zentriq.Tests;

/// <summary>Build 147: accounts signed in to software and licence keys found by detection rules; the named-account metric.</summary>
public sealed class Release147Tests : IAsyncLifetime, IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "zq147-" + Guid.NewGuid().ToString("N"));
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    /// <summary>Two user profiles under a temporary folder, Windows-style folder variables, a registry in memory.</summary>
    private sealed class Source(string root, Dictionary<string, Dictionary<string, string>>? registry = null) : IDetectionSource
    {
        public string Os => "windows";
        public IDictionary<string, string> Variables { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["PROGRAMDATA"] = Path.Combine(root, "ProgramData") };
        public IEnumerable<DetectionProfile> Profiles() => new[] { "anita", "rahul" }.Select(u =>
        {
            var home = Path.Combine(root, "Users", u);
            var p = new DetectionProfile { User = "CONTOSO\\" + u, Home = home, Hive = @"HKEY_USERS\S-1-5-21-1-" + u };
            p.Variables["USERPROFILE"] = home;
            p.Variables["APPDATA"] = Path.Combine(home, "AppData", "Roaming");
            p.Variables["LOCALAPPDATA"] = Path.Combine(home, "AppData", "Local");
            return p;
        });
        public IEnumerable<string> RegistryKeys(string path)
        {
            var rx = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(path).Replace("\\*", "[^\\\\]*") + "$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return (registry ?? new Dictionary<string, Dictionary<string, string>>()).Keys.Where(k => rx.IsMatch(k));
        }
        public IEnumerable<KeyValuePair<string, string>> RegistryValues(string key) => registry is not null && registry.TryGetValue(key, out var v) ? v : [];
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_file_rule_finds_the_account_of_each_user()
    {
        Write(@"Users\anita\AppData\Local\Autodesk\Web Services\AdskLicensingAgent\34fafd89\WebServicesCache.xml", "<cache><email>Anita.Rao@Contoso.com</email><support>help@autodesk.com</support></cache>");
        Write(@"Users\rahul\AppData\Local\Autodesk\Web Services\AdskLicensingAgent\77aa\WebServicesCache.xml", "<cache><email>rahul@contoso.com</email></cache>");
        var rule = new DetectionRule
        {
            Id = Guid.NewGuid().ToString(), Name = "Autodesk", Kind = "account", Source = "file", Os = "windows",
            Path = @"%LOCALAPPDATA%\Autodesk\Web Services\AdskLicensingAgent\*\WebServicesCache.xml", Exclude = "*@autodesk.com",
        };
        var r = AccountDetector.Run([rule], new Source(_root));
        Assert.Empty(r.Errors);
        Assert.Equal([("CONTOSO\\anita", "anita.rao@contoso.com"), ("CONTOSO\\rahul", "rahul@contoso.com")], r.Accounts.Select(a => (a.User, a.Account)));
        Assert.All(r.Accounts, a => Assert.EndsWith("WebServicesCache.xml", a.Location));
    }

    [Fact]
    public void A_search_finds_the_most_frequent_address_and_skips_caches_and_credentials()
    {
        Write(@"Users\anita\AppData\Roaming\SketchUp\SketchUp 2025\PrivatePreferences.json", "{\"user\":\"anita@contoso.com\",\"last\":\"anita@contoso.com\"}");
        Write(@"Users\anita\AppData\Roaming\SketchUp\SketchUp 2025\Recent.json", "{\"sharedBy\":\"vendor.partner@fabrikam.com\",\"me\":\"anita@contoso.com\"}");
        Write(@"Users\anita\AppData\Roaming\SketchUp\Cache\big.json", "{\"x\":\"cached@contoso.com\"}");
        Write(@"Users\anita\AppData\Roaming\SketchUp\Login Data", "stolen@contoso.com");
        Write(@"Users\anita\AppData\Roaming\SketchUp\notes.docx", "doc@contoso.com");
        var rule = new DetectionRule { Id = Guid.NewGuid().ToString(), Name = "SketchUp", Kind = "account", Source = "search", Path = @"%APPDATA%\SketchUp", Exclude = "*@trimble.com" };
        var r = AccountDetector.Run([rule], new Source(_root));
        Assert.Equal("anita@contoso.com", r.Accounts[0].Account);
        Assert.DoesNotContain(r.Accounts, a => a.Account is "cached@contoso.com" or "stolen@contoso.com" or "doc@contoso.com");
        Assert.True(r.Accounts.Count <= 3);
        Assert.All(r.Accounts, a => Assert.Equal("CONTOSO\\anita", a.User));
    }

    [Fact]
    public void Registry_rules_read_the_users_hive_and_key_rules_give_product_keys()
    {
        var reg = new Dictionary<string, Dictionary<string, string>>
        {
            [@"HKEY_USERS\S-1-5-21-1-anita\Software\Microsoft\Office\16.0\Common\Identity\Identities\abc_ADAL"] = new() { ["EmailAddress"] = "Anita@contoso.com", ["FriendlyName"] = "Anita" },
            [@"HKEY_LOCAL_MACHINE\SOFTWARE\Bentley\Licensing"] = new() { ["Activation"] = "site=MUM;key=BNT-4471-9QX2-ZZ81;" },
        };
        var office = new DetectionRule { Id = Guid.NewGuid().ToString(), Name = "Office", Kind = "account", Source = "registry", Path = @"HKCU\Software\Microsoft\Office\16.0\Common\Identity\Identities\*", ValueName = "EmailAddress" };
        var key = new DetectionRule { Id = Guid.NewGuid().ToString(), Name = "Bentley activation", Vendor = "Bentley", Product = "MicroStation", Kind = "key", Source = "registry", Path = @"HKLM\SOFTWARE\Bentley\Licensing", ValueName = "Activation", Pattern = "key=(?<v>[A-Z0-9-]+)" };
        var r = AccountDetector.Run([office, key], new Source(_root, reg));
        var a = Assert.Single(r.Accounts);
        Assert.Equal(("CONTOSO\\anita", "anita@contoso.com"), (a.User, a.Account));
        var k = Assert.Single(r.Keys);
        Assert.Equal(("MicroStation", "BNT-4471-9QX2-ZZ81", "rule", "other"), (k.Product, k.Key, k.Source, k.Application));
    }

    [Theory]
    [InlineData("file", @"%USERPROFILE%\.ssh\config")]
    [InlineData("file", @"%LOCALAPPDATA%\Google\Chrome\User Data\Default\Login Data")]
    [InlineData("file", @"%APPDATA%\Mozilla\Firefox\Profiles\*\logins.json")]
    [InlineData("search", @"%APPDATA%\Microsoft\Protect")]
    [InlineData("file", @"%PROGRAMDATA%\Vendor\..\Zentriq\Agent\agent.pfx")]
    [InlineData("file", @"C:\certs\server.pfx")]
    [InlineData("registry", @"HKLM\SAM\SAM\Domains")]
    [InlineData("registry", @"HKLM\SECURITY\Policy\Secrets")]
    [InlineData("registry", @"HKLM\SOFTWARE\Zentriq\Agent")]
    public void Locations_with_credentials_are_refused(string source, string path)
    {
        var rule = new DetectionRule { Name = "x", Kind = "account", Source = source, Path = path, ValueName = "*" };
        Assert.NotNull(AccountDetector.Validate(rule));
    }

    [Fact]
    public void Rules_are_validated()
    {
        DetectionRule R(Action<DetectionRule> f) { var r = new DetectionRule { Name = "Vendor", Kind = "account", Source = "file", Path = @"%APPDATA%\Vendor\settings.xml" }; f(r); return r; }
        Assert.Null(AccountDetector.Validate(R(_ => { })));
        Assert.NotNull(AccountDetector.Validate(R(r => r.Pattern = "(unclosed")));
        Assert.NotNull(AccountDetector.Validate(R(r => { r.Kind = "key"; r.Source = "search"; r.Path = @"%APPDATA%\Vendor"; })));
        Assert.NotNull(AccountDetector.Validate(R(r => r.Kind = "key")));                               // a key from a file needs a pattern
        Assert.NotNull(AccountDetector.Validate(R(r => { r.Source = "registry"; r.Path = @"HKCR\Vendor"; r.ValueName = "x"; })));
        Assert.NotNull(AccountDetector.Validate(R(r => { r.Source = "registry"; r.Os = "macos"; r.Path = @"HKCU\Vendor"; r.ValueName = "x"; })));
        Assert.NotNull(AccountDetector.Validate(R(r => { r.Source = "search"; r.Path = @"%APPDATA%\Vendor*"; })));
        Assert.Null(AccountDetector.Validate(R(r => { r.Os = "macos"; r.Path = "~/Library/Application Support/Vendor/user.plist"; })));
    }

    [Fact]
    public void Paths_are_expanded_per_user_and_per_system()
    {
        var mac = UnixDetectionSource.For("anita", "/Users/anita", mac: true);
        var machine = new Dictionary<string, string> { ["PROGRAMDATA"] = "/Library/Application Support" };
        Assert.Equal("/Users/anita/Library/Application Support/Adobe/OOBE", AccountDetector.Expand("~/Library/Application Support/Adobe/OOBE", mac, machine));
        Assert.Equal("/Users/anita/Library/Application Support/Vendor", AccountDetector.Expand("%APPDATA%/Vendor", mac, machine));
        Assert.Equal("/Library/Application Support/Vendor", AccountDetector.Expand("%PROGRAMDATA%/Vendor", null, machine));
        Assert.Null(AccountDetector.Expand("%UNKNOWN%/x", mac, machine));
        Assert.True(AccountDetector.PerUser(new DetectionRule { Source = "file", Path = "%LOCALAPPDATA%\\x" }));
        Assert.False(AccountDetector.PerUser(new DetectionRule { Source = "registry", Path = "HKLM\\SOFTWARE\\x" }));
    }

    [Fact]
    public void Patterns_capture_the_value_and_ignore_excluded_addresses()
    {
        var rule = new DetectionRule { Kind = "account", Exclude = "*@fabrikam.com" };
        Assert.Equal(["a.user@contoso.com"], AccountDetector.Extract(rule, "From: A.User@Contoso.com, noreply@contoso.com, x@fabrikam.com, logo@2x.png, test@example.com"));
        var withGroup = new DetectionRule { Kind = "account", Pattern = "\"login\":\"(?<v>[^\"]+)\"" };
        Assert.Equal(["anita"], AccountDetector.Extract(withGroup, "{\"login\":\"anita\"}"));
        // UTF-16 files (Windows programs often write them) are read as well.
        var file = Write(@"utf16\settings.xml", "<u>rahul@contoso.com</u>");
        File.WriteAllBytes(file, System.Text.Encoding.Unicode.GetBytes("<u>rahul@contoso.com</u>"));
        Assert.Equal(["rahul@contoso.com"], AccountDetector.Extract(rule, AccountDetector.ReadText(file, 4096)!));
    }

    [Fact]
    public void Named_accounts_count_the_vendor_list_or_else_the_accounts_on_devices()
    {
        var row = new ComplianceRow { Metric = "account", NeedsLicense = true, ValidLicenses = 1, Entitled = 5, NamedAccounts = 7 };
        Assert.Equal(7, LicenseCompliance.Evaluate(row, 25).Consumed);
        Assert.Equal("shortfall", LicenseCompliance.Evaluate(row, 25).Status);
        Assert.Equal(4, LicenseCompliance.Evaluate(row with { Accounts = 4 }, 25).Consumed);
    }

    private static LicenseStatus Trial() => new(LicenseMode.Trial, "trial", null, 14, ["*"], new Dictionary<string, int> { ["devices"] = 30 }, null, null);

    private static InventoryDocument Doc(string host, params DetectedAccount[]? accounts)
    {
        var d = new InventoryDocument { Source = "agent" };
        d.Device.Hostname = host;
        d.Device.Category = "endpoint";
        d.Device.SmbiosUuid = host == "des-ws-01" ? "4c4c4544-0042-3510-8054-b7c04f4e0001" : "4c4c4544-0042-3510-8054-b7c04f4e0002";
        d.Os.Family = "windows";
        d.Software.Add(new SoftwareItem { Name = "Autodesk AutoCAD 2025", Publisher = "Autodesk, Inc.", Version = "25.0" });
        d.Accounts = accounts?.ToList();
        d.DetectionRevision = accounts is null ? null : 10;
        return d;
    }

    [DbFact]
    public async Task Accounts_found_on_devices_are_stored_and_counted_as_named_licences()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var conn = new NpgsqlConnection(_db.AppConnection);
        await conn.OpenAsync();
        var appKeys = new AppSecrets { CredentialKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) };
        var store = new InventoryStore(new LicensingService(null!, null!, null!, null!, null!), new CredentialProtector(() => appKeys));
        async Task<object?> Scalar(string sql) { await using var c = new NpgsqlCommand(sql, conn); return await c.ExecuteScalarAsync(); }
        async Task Exec(string sql) { await using var c = new NpgsqlCommand(sql, conn); await c.ExecuteNonQueryAsync(); }

        var rule = ((Guid)(await Scalar("SELECT id FROM zentriq.sam_detection_rules WHERE builtin_key = 'autodesk'"))!).ToString();
        Assert.Equal(8L, Convert.ToInt64(await Scalar("SELECT count(*) FROM zentriq.sam_detection_rules WHERE builtin_key IS NOT NULL")));
        DetectedAccount A(string user, string account) => new() { RuleId = rule, User = user, Account = account, Location = "WebServicesCache.xml" };

        var one = (await store.ApplyAsync(conn, Doc("des-ws-01", A("CONTOSO\\anita", "anita@contoso.com"), A("CONTOSO\\rahul", "rahul@contoso.com")), new MatchHints(AgentId: Guid.NewGuid()), Trial(), default)).AssetId!.Value;
        var two = (await store.ApplyAsync(conn, Doc("des-ws-02", A("CONTOSO\\anita", "Anita@Contoso.com"), new DetectedAccount { RuleId = Guid.NewGuid().ToString(), User = "x", Account = "unknown-rule@contoso.com" }), new MatchHints(AgentId: Guid.NewGuid()), Trial(), default)).AssetId!.Value;
        Assert.Equal(3L, Convert.ToInt64(await Scalar("SELECT count(*) FROM zentriq.sam_device_accounts")));       // the unknown rule is ignored
        Assert.DoesNotContain("anita@contoso.com", (string)(await Scalar($"SELECT document::text FROM zentriq.asset_inventory_documents WHERE asset_id = '{one}'"))!);

        await Exec("""
            INSERT INTO zentriq.sam_products (id, name, publisher, name_patterns, metric) VALUES ('00000000-0000-4000-8000-000000000147', 'AutoCAD', 'Autodesk', '{"Autodesk AutoCAD*"}', 'account');
            INSERT INTO zentriq.sam_licenses (product_id, name, license_type, quantity) VALUES ('00000000-0000-4000-8000-000000000147', 'AutoCAD named users', 'subscription', 1);
            """);
        var pid = Guid.Parse("00000000-0000-4000-8000-000000000147");
        var pos = Assert.Single(await LicenseCompliance.LoadAsync(conn, pid, 25, default));
        Assert.Equal((2L, 2L, "shortfall", 1L), (pos.NamedAccounts, pos.Consumed!.Value, pos.Status, pos.Shortfall));   // anita on two devices counts once

        // The vendor's list (a web app linked to the product) is what counts once there is one.
        await Exec("""
            INSERT INTO zentriq.webapps (id, name) VALUES ('00000000-0000-4000-8000-0000000001a7', 'Autodesk Account');
            INSERT INTO zentriq.webapp_accounts (app_id, user_name) VALUES ('00000000-0000-4000-8000-0000000001a7', 'anita@contoso.com');
            UPDATE zentriq.sam_products SET webapp_id = '00000000-0000-4000-8000-0000000001a7' WHERE id = '00000000-0000-4000-8000-000000000147';
            """);
        pos = Assert.Single(await LicenseCompliance.LoadAsync(conn, pid, 25, default));
        Assert.Equal((1L, "compliant"), (pos.Consumed!.Value, pos.Status));

        // An account no longer signed in disappears with the next inventory; detection switched off on the agent removes them all.
        await store.ApplyAsync(conn, Doc("des-ws-01", A("CONTOSO\\anita", "anita@contoso.com")), new MatchHints(PreferredAssetId: one), Trial(), default);
        Assert.Equal(1L, Convert.ToInt64(await Scalar($"SELECT count(*) FROM zentriq.sam_device_accounts WHERE asset_id = '{one}'")));
        await store.ApplyAsync(conn, Doc("des-ws-01", null), new MatchHints(PreferredAssetId: one), Trial(), default);     // older agent: unchanged
        Assert.Equal(1L, Convert.ToInt64(await Scalar($"SELECT count(*) FROM zentriq.sam_device_accounts WHERE asset_id = '{one}'")));
        var off = Doc("des-ws-02");
        off.Accounts = [];
        off.DetectionRevision = 0;
        await store.ApplyAsync(conn, off, new MatchHints(PreferredAssetId: two), Trial(), default);
        Assert.Equal(0L, Convert.ToInt64(await Scalar($"SELECT count(*) FROM zentriq.sam_device_accounts WHERE asset_id = '{two}'")));
    }
}
