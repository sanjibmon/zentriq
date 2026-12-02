using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Inventory;

namespace Zentriq.Infrastructure.Patches;

/// <summary>What the staging pipeline does with new updates and how it tests them (system setting patch.staging).</summary>
public sealed class StagingSettings
{
    /// <summary>New Windows updates that devices miss go to the staging server by themselves.</summary>
    public bool AutoStage { get; set; } = true;
    public string[] Classifications { get; set; } = ["critical", "security", "updates", "update-rollup", "service-pack", "feature-pack"];
    /// <summary>The Windows test machines (devices and device groups).</summary>
    public Guid[] TestAssetIds { get; set; } = [];
    public Guid[] TestGroupIds { get; set; } = [];
    /// <summary>Days the update is watched on the test machines after a healthy installation.</summary>
    public int SoakDays { get; set; } = 3;
    /// <summary>Approved for production by itself once the soak period ends healthy (otherwise someone approves it).</summary>
    public bool AutoPromote { get; set; }
    /// <summary>Windows services that must be running on a test machine after the update.</summary>
    public string[] Services { get; set; } = [];
    /// <summary>systemd units that must be active on a Linux test machine after the update (build 157).</summary>
    public string[] LinuxServices { get; set; } = [];
    /// <summary>Critical events (System log) allowed after the installation; crashes and unexpected shutdowns always fail.</summary>
    public int MaxCriticalEvents { get; set; }
    /// <summary>Where Windows updates and Linux packages come from by default for new deployments and policies: direct or staging.</summary>
    public string DefaultSource { get; set; } = "direct";
    /// <summary>The same for Linux packages (build 157).</summary>
    public string LinuxDefaultSource { get; set; } = "direct";
}

/// <summary>
/// Patch staging (build 152; Linux packages from build 157): the staging server (an enrolled Windows device) downloads each Windows update once from
/// Microsoft, verifies Microsoft's signature, scans it with the antivirus and stores it; the update is installed on the
/// test machines, checked and watched for some days, then approved for production. Devices install the stored file
/// (same SHA-256) from the staging server instead of the internet.
/// </summary>
public static partial class StagingStore
{
    public const string SettingsKey = "patch.staging";
    /// <summary>Agents that can act as the staging server and install from it.</summary>
    public const string Capability = "patch-staging";
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromDays(8);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static readonly string[] States = ["queued", "downloading", "scanning", "ready", "blocked", "failed", "testing", "test_failed", "untested", "soaking", "passed", "approved", "rejected"];

    public sealed record StagedFile(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("sha256")] string Sha256,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("signer")] string? Signer,
        [property: JsonPropertyName("source")] string? Source);

    // ---- settings ---------------------------------------------------------------------------------------------------

    public static async Task<StagingSettings> SettingsAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"SELECT value::text FROM zentriq.system_settings WHERE key = '{SettingsKey}'");
        return await cmd.ExecuteScalarAsync(ct) is string text ? JsonSerializer.Deserialize<StagingSettings>(text, Json) ?? new() : new();
    }

    /// <summary>Why the settings cannot be saved (null: valid); cleans lists.</summary>
    public static string? Validate(StagingSettings s)
    {
        s.Classifications = (s.Classifications ?? []).Distinct().ToArray();
        if (s.Classifications.Any(c => !PatchStore.Classifications.Contains(c) || c is "definition" or "application")) return "classifications";
        if (s.SoakDays is < 0 or > 60) return "soakDays";
        if (s.MaxCriticalEvents is < 0 or > 1000) return "maxCriticalEvents";
        if (s.DefaultSource is not ("direct" or "staging")) return "defaultSource";
        s.LinuxDefaultSource ??= "direct";
        if (s.LinuxDefaultSource is not ("direct" or "staging")) return "linuxDefaultSource";
        s.TestAssetIds = (s.TestAssetIds ?? []).Distinct().Take(200).ToArray();
        s.TestGroupIds = (s.TestGroupIds ?? []).Distinct().Take(50).ToArray();
        s.Services = (s.Services ?? []).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
        if (s.Services.Any(x => x.Length > 80 || !ServiceName().IsMatch(x))) return "services";
        s.LinuxServices = (s.LinuxServices ?? []).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).Take(30).ToArray();
        if (s.LinuxServices.Any(x => x.Length > 120 || !UnitName().IsMatch(x))) return "linuxServices";
        return null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9_.\-$ ]+$")]
    private static partial System.Text.RegularExpressions.Regex ServiceName();
    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.@:\-]*$")]
    private static partial System.Text.RegularExpressions.Regex UnitName();

    public static async Task SaveSettingsAsync(NpgsqlDataSource ds, StagingSettings s, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.system_settings (key, value, updated_at) VALUES (@k, @v::jsonb, now())
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now()
            """);
        cmd.Parameters.AddWithValue("k", SettingsKey);
        cmd.Parameters.AddWithValue("v", JsonSerializer.Serialize(s, Json));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- the staging server -----------------------------------------------------------------------------------------

    /// <param name="Platform">windows (default) or linux: one staging server each (build 157).</param>
    public sealed record ServerBody(Guid AssetId, string? Address, int? Port, string? StorePath, int? RetentionDays, string? AvMode, string? AvCommand,
        string? AvArguments, string? AvCleanCodes, string? AvFolder, int? AvWaitSeconds, string? Platform = null)
    {
        public string Family => Platform == "linux" ? "linux" : "windows";
    }

    public static readonly string[] Platforms = ["windows", "linux"];

    /// <summary>Why the configuration is not valid (field, message), or null.</summary>
    public static (string Field, string Message)? Validate(ServerBody b)
    {
        if (b.AssetId == Guid.Empty) return ("assetId", "Choose the device that is the staging server.");
        if (b.Platform is { } pf && !Platforms.Contains(pf)) return ("platform", "Choose Windows or Linux.");
        var linux = b.Family == "linux";
        bool PathOk(string? x) => x is { Length: > 0 } && x.Trim().Length <= 260 && (linux ? UnixPath().IsMatch(x.Trim()) : LocalPath().IsMatch(x.Trim()));
        if (b.Address is { Length: > 0 } a && (a.Trim().Length > 255 || !HostName().IsMatch(a.Trim()))) return ("address", "Enter a host name or IP address (letters, digits, dots and hyphens).");
        if (b.Port is { } p && (p < 1024 || p > 65535 || p is 8444 or 443)) return ("port", "Use a free port from 1024 to 65535 (not 443 or 8444).");
        if (b.StorePath is { Length: > 0 } sp && !PathOk(sp)) return ("storePath", linux ? "Enter a local folder such as /srv/zentriq-patches." : @"Enter a local folder such as D:\ZentriqPatches.");
        if (b.RetentionDays is { } rd && (rd < 7 || rd > 3650)) return ("retentionDays", "Keep files 7 to 3650 days.");
        var mode = b.AvMode ?? "defender";
        if (linux ? mode is not ("defender" or "clamav" or "command" or "folder") : mode is not ("defender" or "command" or "folder"))
            return ("avMode", linux ? "Choose Microsoft Defender for Endpoint, ClamAV, a command-line scanner or a watched folder." : "Choose Microsoft Defender, a command-line scanner or a watched folder.");
        if (mode == "command")
        {
            if (!PathOk(b.AvCommand) || (!linux && !b.AvCommand!.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                return ("avCommand", linux ? "Enter the full path of the scanner program (/usr/bin/…)." : @"Enter the full path of the scanner program (…\scanner.exe).");
            if ((b.AvArguments ?? "").Length > 500 || (b.AvArguments ?? "").IndexOfAny(['\r', '\n', '|', '&', '>', '<', ';', '`', '$']) >= 0) return ("avArguments", "Enter the arguments on one line, without | & < > ; ` $; {file} is the file to scan.");
            if (string.IsNullOrWhiteSpace(b.AvCleanCodes) || !CleanCodes().IsMatch(b.AvCleanCodes.Trim())) return ("avCleanCodes", "Enter the exit codes that mean clean, such as 0 or 0,1.");
        }
        if (mode == "folder")
        {
            if (!PathOk(b.AvFolder)) return ("avFolder", linux ? "Enter the folder the antivirus watches, such as /srv/avscan." : @"Enter the folder the antivirus watches, such as D:\AVScan.");
            if (b.AvWaitSeconds is { } w && (w < 10 || w > 3600)) return ("avWaitSeconds", "Wait 10 to 3600 seconds.");
        }
        return null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9.\-]*[A-Za-z0-9])?$")]
    private static partial System.Text.RegularExpressions.Regex HostName();
    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z]:\\[^<>:""/|?*\r\n]*$")]
    private static partial System.Text.RegularExpressions.Regex LocalPath();
    [System.Text.RegularExpressions.GeneratedRegex(@"^/[A-Za-z0-9._+@/\-]*$")]
    private static partial System.Text.RegularExpressions.Regex UnixPath();
    [System.Text.RegularExpressions.GeneratedRegex(@"^-?\d{1,10}(\s*,\s*-?\d{1,10}){0,9}$")]
    private static partial System.Text.RegularExpressions.Regex CleanCodes();

    /// <summary>Creates or changes the staging server of the platform (one each for Windows and Linux: another device replaces it).</summary>
    public static async Task<Guid> SaveServerAsync(NpgsqlDataSource ds, CredentialProtector protector, ServerBody b, Guid? userId, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var del = new NpgsqlCommand("DELETE FROM zentriq.patch_staging_servers WHERE (platform = @pf AND asset_id <> @a) OR (asset_id = @a AND platform <> @pf)", conn, tx))
        {
            del.Parameters.AddWithValue("a", b.AssetId);
            del.Parameters.AddWithValue("pf", b.Family);
            await del.ExecuteNonQueryAsync(ct);
        }
        var id = Guid.NewGuid();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO zentriq.patch_staging_servers (id, asset_id, address, port, store_path, retention_days, av_mode, av_command, av_arguments, av_clean_codes, av_folder, av_wait_seconds, ticket_key, created_by, platform)
            VALUES (@id, @a, @addr, @port, @sp, @rd, @m, @cmd, @args, @codes, @folder, @wait, @key, @by, @pf)
            ON CONFLICT (asset_id) DO UPDATE SET address = EXCLUDED.address, port = EXCLUDED.port, store_path = EXCLUDED.store_path, retention_days = EXCLUDED.retention_days,
                av_mode = EXCLUDED.av_mode, av_command = EXCLUDED.av_command, av_arguments = EXCLUDED.av_arguments, av_clean_codes = EXCLUDED.av_clean_codes,
                av_folder = EXCLUDED.av_folder, av_wait_seconds = EXCLUDED.av_wait_seconds, revision = patch_staging_servers.revision + 1, updated_at = now(),
                state = CASE WHEN patch_staging_servers.port <> EXCLUDED.port OR patch_staging_servers.store_path IS DISTINCT FROM EXCLUDED.store_path THEN 'pending' ELSE patch_staging_servers.state END
            RETURNING id, ticket_key
            """, conn, tx);
        var mode = b.AvMode ?? "defender";
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("a", b.AssetId);
        cmd.Parameters.Add(Text("addr", Clean(b.Address)));
        cmd.Parameters.AddWithValue("port", b.Port ?? PatchStaging.DefaultPort);
        cmd.Parameters.Add(Text("sp", Clean(b.StorePath) is { } spath && spath.Length > 1 ? spath.TrimEnd('\\', '/') : null));
        cmd.Parameters.AddWithValue("pf", b.Family);
        cmd.Parameters.AddWithValue("rd", b.RetentionDays ?? 90);
        cmd.Parameters.AddWithValue("m", mode);
        cmd.Parameters.Add(Text("cmd", mode == "command" ? Clean(b.AvCommand) : null));
        cmd.Parameters.Add(Text("args", mode == "command" ? Clean(b.AvArguments) : null));
        cmd.Parameters.AddWithValue("codes", mode == "command" ? Clean(b.AvCleanCodes) ?? "0" : "0");
        cmd.Parameters.Add(Text("folder", mode == "folder" ? Clean(b.AvFolder)?.TrimEnd('\\', '/') : null));
        cmd.Parameters.AddWithValue("wait", b.AvWaitSeconds ?? 120);
        cmd.Parameters.AddWithValue("key", protector.Protect(id, new CredentialSecret { Password = key }));
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
        Guid saved;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            saved = r.GetGuid(0);
        }
        await tx.CommitAsync(ct);
        return saved;
    }

    public static async Task<bool> RemoveServerAsync(NpgsqlDataSource ds, string platform, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("DELETE FROM zentriq.patch_staging_servers WHERE platform = @pf");
        cmd.Parameters.AddWithValue("pf", platform == "linux" ? "linux" : "windows");
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static NpgsqlParameter Text(string name, string? value) => new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };

    /// <summary>The staging server of the platform as the console shows it.</summary>
    public static async Task<object?> ServerAsync(NpgsqlDataSource ds, string platform, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"""
            SELECT s.id, s.asset_id, COALESCE(a.hostname, host(a.primary_ip)), s.address, s.port, s.store_path, s.retention_days, s.av_mode, s.av_command, s.av_arguments,
                   s.av_clean_codes, s.av_folder, s.av_wait_seconds, s.state, s.message, s.pin, s.host_name, s.av_engine, s.free_bytes, s.used_bytes, s.files, s.last_report_at,
                   s.updated_at, r.last_checkin_at, COALESCE('{Capability}' = ANY(r.capabilities), false), r.platform
              FROM zentriq.patch_staging_servers s JOIN zentriq.assets a ON a.id = s.asset_id
              LEFT JOIN LATERAL (SELECT x.last_checkin_at, x.capabilities, x.platform FROM zentriq.agent_registrations x WHERE x.asset_id = s.asset_id AND x.status = 'active'
                                  ORDER BY x.last_checkin_at DESC NULLS LAST LIMIT 1) r ON true
             WHERE s.platform = @pf
             ORDER BY s.created_at LIMIT 1
            """);
        cmd.Parameters.AddWithValue("pf", platform == "linux" ? "linux" : "windows");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        var address = S(3) ?? S(16) ?? S(2);
        return new
        {
            id = r.GetGuid(0), assetId = r.GetGuid(1), device = S(2), address = S(3), port = r.GetInt32(4), storePath = S(5), retentionDays = r.GetInt32(6),
            avMode = r.GetString(7), avCommand = S(8), avArguments = S(9), avCleanCodes = r.GetString(10), avFolder = S(11), avWaitSeconds = r.GetInt32(12),
            state = r.GetString(13), message = S(14), pin = S(15), hostName = S(16), avEngine = S(17),
            freeBytes = r.IsDBNull(18) ? (long?)null : r.GetInt64(18), usedBytes = r.IsDBNull(19) ? (long?)null : r.GetInt64(19), files = r.IsDBNull(20) ? (int?)null : r.GetInt32(20),
            lastReportAt = r.IsDBNull(21) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(21), updatedAt = r.GetFieldValue<DateTimeOffset>(22),
            lastSeenAt = r.IsDBNull(23) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(23), agentCapable = r.GetBoolean(24),
            windows = AppControlStore.Family(S(25)) == "windows", deviceFamily = S(25) is null ? null : AppControlStore.Family(S(25)), platform = platform == "linux" ? "linux" : "windows", url = address is null ? null : $"https://{address}:{r.GetInt32(4)}",
        };
    }

    /// <summary>How devices reach the staging server: address, key pin and the key that signs their download tickets.</summary>
    public sealed record Delivery(string Url, string Pin, byte[] Key)
    {
        public string TicketFor(Guid assetId) => PatchStaging.CreateTicket(Key, assetId, DateTimeOffset.UtcNow.Add(TicketLifetime));
    }

    /// <summary>The ready staging server of the platform (null: none, or it has not reported its certificate yet).</summary>
    public static async Task<Delivery?> DeliveryAsync(NpgsqlDataSource ds, CredentialProtector protector, string platform, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            SELECT s.id, COALESCE(s.address, s.host_name, a.hostname), s.port, s.pin, s.ticket_key
              FROM zentriq.patch_staging_servers s JOIN zentriq.assets a ON a.id = s.asset_id
             WHERE s.state = 'ready' AND s.pin IS NOT NULL AND s.ticket_key IS NOT NULL AND s.platform = @pf
             ORDER BY s.created_at LIMIT 1
            """);
        cmd.Parameters.AddWithValue("pf", platform == "linux" ? "linux" : "windows");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct) || r.IsDBNull(1)) return null;
        var key = Key(protector, r.GetGuid(0), r.GetString(4));
        return key is null ? null : new Delivery($"https://{r.GetString(1)}:{r.GetInt32(2)}", r.GetString(3), key);
    }

    private static byte[]? Key(CredentialProtector protector, Guid serverId, string value)
    {
        try { return protector.Unprotect(serverId, value).Password is { } k ? Convert.FromBase64String(k) : null; }
        catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException) { return null; }
    }

    /// <summary>The devices among <paramref name="assetIds"/> whose agent can install from the staging server.</summary>
    public static async Task<HashSet<Guid>> CapableAssetsAsync(NpgsqlDataSource ds, Guid[] assetIds, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"SELECT DISTINCT asset_id FROM zentriq.agent_registrations WHERE status = 'active' AND asset_id = ANY(@a) AND '{Capability}' = ANY(capabilities)");
        cmd.Parameters.AddWithValue("a", assetIds);
        var set = new HashSet<Guid>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) set.Add(r.GetGuid(0));
        return set;
    }

    /// <summary>The stored files of the given updates (only updates the staging server stored).</summary>
    public static async Task<Dictionary<string, List<StagedFile>>> FilesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string[] ids, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT patch_id, files::text FROM zentriq.patch_stage
             WHERE patch_id = ANY(@ids) AND state NOT IN ('queued','downloading','scanning','blocked','failed','rejected') AND jsonb_array_length(files) > 0
            """, conn, tx);
        cmd.Parameters.AddWithValue("ids", ids);
        var map = new Dictionary<string, List<StagedFile>>(StringComparer.Ordinal);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) map[r.GetString(0)] = JsonSerializer.Deserialize<List<StagedFile>>(r.GetString(1), Json) ?? [];
        return map;
    }

    // ---- what the staging server's agent asks and reports -------------------------------------------------------------

    /// <summary>The configuration revision for the agent on this device (null: it is not the staging server).</summary>
    public static async Task<long?> RevisionAsync(NpgsqlDataSource ds, Guid assetId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT revision FROM zentriq.patch_staging_servers WHERE asset_id = @a");
        cmd.Parameters.AddWithValue("a", assetId);
        return await cmd.ExecuteScalarAsync(ct) is long rev ? rev : null;
    }

    /// <summary>The configuration for the agent on the staging server (null: this device is not the staging server).</summary>
    public static async Task<object?> ConfigForAgentAsync(NpgsqlDataSource ds, CredentialProtector protector, Guid assetId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            SELECT id, port, store_path, retention_days, av_mode, av_command, av_arguments, av_clean_codes, av_folder, av_wait_seconds, ticket_key, revision, platform
              FROM zentriq.patch_staging_servers WHERE asset_id = @a
            """);
        cmd.Parameters.AddWithValue("a", assetId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        var key = r.IsDBNull(10) ? null : Key(protector, r.GetGuid(0), r.GetString(10));
        return new
        {
            port = r.GetInt32(1), storePath = S(2), retentionDays = r.GetInt32(3), avMode = r.GetString(4), avCommand = S(5), avArguments = S(6), avCleanCodes = r.GetString(7),
            avFolder = S(8), avWaitSeconds = r.GetInt32(9), ticketKey = key is null ? null : Convert.ToBase64String(key), revision = r.GetInt64(11), platform = r.GetString(12),
        };
    }

    public sealed record StatusReport(string? State, string? Message, string? Pin, string? HostName, string? AvEngine, long? FreeBytes, long? UsedBytes, int? Files);

    public static async Task<bool> StatusAsync(NpgsqlDataSource ds, Guid assetId, StatusReport s, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_staging_servers SET state = @st, message = @m, pin = COALESCE(@pin, pin), host_name = COALESCE(@h, host_name), av_engine = COALESCE(@av, av_engine),
                   free_bytes = @free, used_bytes = @used, files = @files, last_report_at = now()
             WHERE asset_id = @a
            """);
        cmd.Parameters.AddWithValue("a", assetId);
        cmd.Parameters.AddWithValue("st", s.State is "ready" or "error" ? s.State : "pending");
        cmd.Parameters.Add(Text("m", Trunc(s.Message, 1000)));
        cmd.Parameters.Add(Text("pin", s.Pin is { Length: > 20 and <= 100 } ? s.Pin : null));
        cmd.Parameters.Add(Text("h", s.HostName is { Length: > 0 } h && h.Length <= 255 && HostName().IsMatch(h) ? h : null));
        cmd.Parameters.Add(Text("av", Trunc(s.AvEngine, 200)));
        cmd.Parameters.Add(new NpgsqlParameter("free", NpgsqlDbType.Bigint) { Value = (object?)s.FreeBytes ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("used", NpgsqlDbType.Bigint) { Value = (object?)s.UsedBytes ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("files", NpgsqlDbType.Integer) { Value = (object?)s.Files ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    private static string? Trunc(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    public static async Task<bool> HasServerAsync(NpgsqlDataSource ds, string platform, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT EXISTS (SELECT 1 FROM zentriq.patch_staging_servers WHERE platform = @pf)");
        cmd.Parameters.AddWithValue("pf", platform);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>The platform of the staging server on this device (null: it is not a staging server).</summary>
    public static async Task<string?> PlatformOfAsync(NpgsqlDataSource ds, Guid assetId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT platform FROM zentriq.patch_staging_servers WHERE asset_id = @a");
        cmd.Parameters.AddWithValue("a", assetId);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    /// <summary>
    /// Work for the staging server: updates of its platform to download (at most three at a time; one that stayed
    /// unfinished for three hours is handed out again, at most five times), and the files to keep. Linux packages that no
    /// device reported download addresses for (yet) fail with an explanation.
    /// </summary>
    public static async Task<object?> WorkAsync(NpgsqlDataSource ds, Guid assetId, CancellationToken ct)
    {
        var platform = await PlatformOfAsync(ds, assetId, ct);
        if (platform is null) return null;
        await using (var giveUp = ds.CreateCommand("""
            UPDATE zentriq.patch_stage s SET state = 'failed', updated_at = now(),
                   message = 'The staging server did not finish the download after 5 attempts. ' || COALESCE(s.message, '')
              FROM zentriq.patches p
             WHERE p.id = s.patch_id AND p.platform = @pf AND s.state IN ('downloading','scanning') AND s.attempts >= 5 AND s.updated_at < now() - interval '3 hours'
            """))
        {
            giveUp.Parameters.AddWithValue("pf", platform);
            await giveUp.ExecuteNonQueryAsync(ct);
        }
        if (platform == "linux")
        {
            // A Linux package can only be fetched once a device's scan has said where its file is. Until then it waits (and the
            // devices that miss it are asked to scan once); after a day without such a scan it fails.
            await using (var none = ds.CreateCommand("""
                UPDATE zentriq.patch_stage s SET state = 'failed', updated_at = now(),
                       message = 'No device reported where to download this package within a day (SUSE devices with zypper do not; apt and dnf / yum devices do from agent build 157 on, when they scan). Send it to staging again after the next scan.'
                  FROM zentriq.patches p
                 WHERE p.id = s.patch_id AND p.platform = 'linux' AND s.state = 'queued' AND jsonb_array_length(p.linux_files) = 0
                   AND s.queued_at < now() - interval '24 hours'
                """))
                await none.ExecuteNonQueryAsync(ct);
            var ask = new List<Guid>();
            await using (var wait = ds.CreateCommand("""
                WITH w AS (
                    UPDATE zentriq.patch_stage s SET message = @wm, updated_at = now()
                      FROM zentriq.patches p
                     WHERE p.id = s.patch_id AND p.platform = 'linux' AND s.state = 'queued' AND jsonb_array_length(p.linux_files) = 0
                       AND s.message IS DISTINCT FROM @wm
                    RETURNING s.patch_id)
                SELECT DISTINCT ap.asset_id FROM zentriq.asset_patches ap JOIN w ON w.patch_id = ap.patch_id WHERE ap.state <> 'installed'
                """))
            {
                wait.Parameters.AddWithValue("wm", WaitingForScan);
                await using var r = await wait.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) ask.Add(r.GetGuid(0));
            }
            if (ask.Count > 0) await PatchStore.RequestScanAsync(ds, [.. ask], null, ct);
        }
        var items = new List<object>();
        await using (var cmd = ds.CreateCommand("""
            WITH next AS (
                SELECT s.patch_id FROM zentriq.patch_stage s JOIN zentriq.patches p ON p.id = s.patch_id
                 WHERE p.platform = @pf AND (p.platform <> 'linux' OR jsonb_array_length(p.linux_files) > 0) AND (s.state = 'queued' OR (s.state IN ('downloading','scanning') AND s.updated_at < now() - interval '3 hours' AND s.attempts < 5))
                 ORDER BY s.fast_track DESC, s.queued_at LIMIT 3 FOR UPDATE OF s SKIP LOCKED)
            UPDATE zentriq.patch_stage s SET state = 'downloading', attempts = s.attempts + 1, updated_at = now(),
                   message = CASE WHEN @pf = 'linux' THEN 'Downloading from the repositories.' ELSE 'Downloading from Microsoft.' END
              FROM next, zentriq.patches p
             WHERE s.patch_id = next.patch_id AND p.id = s.patch_id
            RETURNING s.patch_id, p.kb, p.title, p.product, p.download_urls, p.package, p.version, p.linux_files::text
            """))
        {
            cmd.Parameters.AddWithValue("pf", platform);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                items.Add(platform == "linux"
                    ? new
                    {
                        patchId = r.GetString(0), title = r.GetString(2), package = r.IsDBNull(5) ? null : r.GetString(5), version = r.IsDBNull(6) ? null : r.GetString(6),
                        files = JsonSerializer.Deserialize<List<LinuxPackageFile>>(r.GetString(7), Json) ?? [],
                    }
                    : (object)new { patchId = r.GetString(0), updateId = PatchStaging.UpdateGuid(r.GetString(0)), kb = r.IsDBNull(1) ? null : r.GetString(1), title = r.GetString(2),
                        product = r.IsDBNull(3) ? null : r.GetString(3), urls = r.GetFieldValue<string[]>(4) });
        }
        // Files still needed: anything not rejected, plus everything stored within the retention period.
        var keep = new List<string>();
        await using (var k = ds.CreateCommand("""
            SELECT DISTINCT f->>'sha256' FROM zentriq.patch_stage s JOIN zentriq.patches p ON p.id = s.patch_id AND p.platform = @pf
              CROSS JOIN LATERAL jsonb_array_elements(s.files) f
              JOIN zentriq.patch_staging_servers v ON v.asset_id = @a
             WHERE s.state NOT IN ('rejected','blocked','failed') OR s.updated_at > now() - make_interval(days => v.retention_days)
            """))
        {
            k.Parameters.AddWithValue("a", assetId);
            k.Parameters.AddWithValue("pf", platform);
            await using var r = await k.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) if (!r.IsDBNull(0)) keep.Add(r.GetString(0));
        }
        return new { items, keep };
    }

    public sealed record StageReport(string PatchId, string State, string? Message, List<StagedFile>? Files, string? AvResult);

    /// <summary>Progress and outcome from the staging server. Returns the patch title when the update was blocked (for the audit log).</summary>
    public static async Task<(bool Ok, string? Blocked)> ReportAsync(NpgsqlDataSource ds, Guid assetId, StageReport rep, CancellationToken ct)
    {
        var platform = await PlatformOfAsync(ds, assetId, ct);
        if (platform is null) return (false, null);
        if (rep.State is not ("downloading" or "scanning" or "ready" or "blocked" or "failed")) return (false, null);
        var files = (rep.Files ?? []).Where(f => Sha256().IsMatch(f.Sha256 ?? "") && f.Size > 0 && !string.IsNullOrWhiteSpace(f.Name))
            .Select(f => f with
            {
                Sha256 = f.Sha256.ToLowerInvariant(),
                Name = platform == "linux" ? LinuxStaging.SafeName(f.Name) : PatchStaging.SafeFileName("https://x/" + f.Name),
                Signer = Trunc(f.Signer, 300), Source = Trunc(f.Source, 1000),
            })
            .Where(f => platform != "linux" || LinuxStaging.FormatOf(f.Name) is not null)
            .Take(platform == "linux" ? 40 : 20).ToList();
        if (rep.State == "ready" && files.Count == 0) return (false, null);
        await using var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage s SET state = @st, message = @m, updated_at = now(),
                   files = CASE WHEN @st = 'ready' THEN @f::jsonb ELSE s.files END,
                   av_result = COALESCE(@av, s.av_result),
                   stored_at = CASE WHEN @st = 'ready' THEN now() ELSE s.stored_at END
              FROM zentriq.patches p
             WHERE s.patch_id = @id AND p.id = s.patch_id AND p.platform = @pf AND s.state IN ('downloading','scanning')
            RETURNING p.title
            """);
        cmd.Parameters.AddWithValue("id", rep.PatchId);
        cmd.Parameters.AddWithValue("pf", platform);
        cmd.Parameters.AddWithValue("st", rep.State);
        cmd.Parameters.Add(Text("m", Trunc(rep.Message, 1000) ?? rep.State switch { "ready" => platform == "linux" ? "Stored: checksum verified, antivirus scan clean." : "Stored: signature verified, antivirus scan clean.", "scanning" => "Scanning with the antivirus.", _ => null }));
        cmd.Parameters.AddWithValue("f", JsonSerializer.Serialize(files, Json));
        cmd.Parameters.Add(Text("av", Trunc(rep.AvResult, 500)));
        var title = await cmd.ExecuteScalarAsync(ct) as string;
        return (title is not null, rep.State == "blocked" ? title : null);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial System.Text.RegularExpressions.Regex Sha256();

    /// <summary>A health check result from a device.</summary>
    public static async Task SaveHealthAsync(NpgsqlDataSource ds, Guid assetId, bool ok, string? message, JsonElement? details, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.patch_health (asset_id, checked_at, ok, message, details) VALUES (@a, now(), @ok, @m, COALESCE(@d::jsonb, '{}'::jsonb))
            ON CONFLICT (asset_id) DO UPDATE SET checked_at = now(), ok = EXCLUDED.ok, message = EXCLUDED.message, details = EXCLUDED.details
            """);
        cmd.Parameters.AddWithValue("a", assetId);
        cmd.Parameters.AddWithValue("ok", ok);
        cmd.Parameters.Add(Text("m", Trunc(message, 1000)));
        var json = details is { ValueKind: JsonValueKind.Object } d ? d.GetRawText() : null;
        cmd.Parameters.Add(Text("d", json is { Length: <= 20000 } ? json : null));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- the pipeline -----------------------------------------------------------------------------------------------

    /// <summary>Puts updates on the staging server's list (Windows updates that are not definition updates; Linux packages
    /// when a Linux staging server is set up).</summary>
    /// <summary>The message of a queued Linux package until a device's scan has said where its file is (build 157).</summary>
    public const string WaitingForScan = "Waiting for a device's scan to say where to download this package; the devices that miss it were asked to scan.";

    public static async Task<int> QueueAsync(NpgsqlDataSource ds, string[] ids, Guid? userId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.patch_stage (patch_id, queued_by, message)
            SELECT p.id, @by, 'Waiting for the staging server.' FROM zentriq.patches p
             WHERE p.id = ANY(@ids)
               AND ((p.platform = 'windows' AND p.kind IN ('os','microsoft') AND p.classification <> 'definition')
                    OR (p.platform = 'linux' AND EXISTS (SELECT 1 FROM zentriq.patch_staging_servers v WHERE v.platform = 'linux')))
            ON CONFLICT (patch_id) DO NOTHING
            """);
        cmd.Parameters.AddWithValue("ids", ids);
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>New Windows updates and Linux packages that devices miss, in the chosen classifications, go on the list of
    /// the staging server of their platform (when there is one).</summary>
    public static async Task<int> AutoQueueAsync(NpgsqlDataSource ds, StagingSettings s, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.patch_stage (patch_id, message)
            SELECT p.id, 'Waiting for the staging server.' FROM zentriq.patches p
             WHERE ((p.platform = 'windows' AND p.kind IN ('os','microsoft') AND p.classification <> 'definition') OR p.platform = 'linux')
               AND EXISTS (SELECT 1 FROM zentriq.patch_staging_servers v WHERE v.platform = p.platform)
               AND p.classification = ANY(@cls)
               AND p.approval <> 'declined'
               AND NOT EXISTS (SELECT 1 FROM zentriq.patch_stage x WHERE x.patch_id = p.id)
               AND EXISTS (SELECT 1 FROM zentriq.asset_patches ap WHERE ap.patch_id = p.id AND ap.state IN ('missing','failed'))
             ORDER BY p.first_seen_at LIMIT 200
            ON CONFLICT (patch_id) DO NOTHING
            """);
        cmd.Parameters.AddWithValue("cls", s.Classifications);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// approve: a passed update (or, with <paramref name="fastTrack"/>, one that is stored and clean but still in testing,
    /// untested or soaking) goes to production. reject: withdrawn (also when approved). retry: download again
    /// (blocked, failed) or test again (test failed, untested, rejected).
    /// </summary>
    public static async Task<int> DecideAsync(NpgsqlDataSource ds, string[] ids, string action, bool fastTrack, Guid? userId, CancellationToken ct)
    {
        var sql = action switch
        {
            "approve" when fastTrack => """
                UPDATE zentriq.patch_stage SET state = 'approved', fast_track = true, decided_by = @by, decided_at = now(), updated_at = now(),
                       message = 'Approved for production with fast-track (testing or the soak period skipped).'
                 WHERE patch_id = ANY(@ids) AND state IN ('ready','testing','untested','soaking','passed')
                """,
            "approve" => """
                UPDATE zentriq.patch_stage SET state = 'approved', decided_by = @by, decided_at = now(), updated_at = now(), message = 'Approved for production.'
                 WHERE patch_id = ANY(@ids) AND state = 'passed'
                """,
            "reject" => """
                UPDATE zentriq.patch_stage SET state = 'rejected', decided_by = @by, decided_at = now(), updated_at = now(), message = 'Rejected: not installed through the staging server.'
                 WHERE patch_id = ANY(@ids) AND state NOT IN ('rejected','downloading','scanning')
                """,
            "retry" => """
                WITH t AS (DELETE FROM zentriq.patch_stage_tests WHERE patch_id = ANY(@ids)
                            AND patch_id IN (SELECT patch_id FROM zentriq.patch_stage WHERE state IN ('test_failed','untested','rejected')))
                UPDATE zentriq.patch_stage SET
                       state = CASE WHEN state IN ('blocked','failed') OR jsonb_array_length(files) = 0 THEN 'queued' ELSE 'ready' END,
                       attempts = CASE WHEN state IN ('blocked','failed') THEN 0 ELSE attempts END,
                       message = CASE WHEN state IN ('blocked','failed') OR jsonb_array_length(files) = 0 THEN 'Waiting for the staging server.' ELSE 'Waiting for the test machines.' END,
                       fast_track = fast_track OR @ft, test_job_id = NULL, test_started_at = NULL, soak_until = NULL, passed_at = NULL,
                       decided_by = @by, decided_at = now(), updated_at = now()
                 WHERE patch_id = ANY(@ids) AND state IN ('blocked','failed','test_failed','untested','rejected')
                """,
            _ => throw new ArgumentException("Unknown action.", nameof(action)),
        };
        await using var cmd = ds.CreateCommand(sql);
        cmd.Parameters.AddWithValue("ids", ids);
        cmd.Parameters.AddWithValue("ft", fastTrack);
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public sealed record RunResult(int Queued, int TestsStarted, int Failed, int Soaking, int Passed, int Approved);

    /// <summary>One round of the pipeline (Worker, every minute): queue new updates, start and follow tests, end soak periods.</summary>
    public static async Task<RunResult?> RunAsync(NpgsqlDataSource ds, CredentialProtector protector, DateTimeOffset now, CancellationToken ct)
    {
        await using (var exists = ds.CreateCommand("SELECT count(*) FROM zentriq.patch_staging_servers"))
            if (await exists.ExecuteScalarAsync(ct) is 0L) return null;
        var s = await SettingsAsync(ds, ct);
        var queued = s.AutoStage ? await AutoQueueAsync(ds, s, ct) : 0;
        var started = await StartTestsAsync(ds, protector, s, ct);
        var (failed, soaking) = await FollowTestsAsync(ds, s, now, ct);
        var (passed, approved) = await EndSoakAsync(ds, s, now, ct);
        return new RunResult(queued, started, failed, soaking, passed, approved);
    }

    /// <summary>Stored, clean updates are installed on the test machines that miss them.</summary>
    private static async Task<int> StartTestsAsync(NpgsqlDataSource ds, CredentialProtector protector, StagingSettings s, CancellationToken ct)
    {
        var ready = new List<(string Id, string Title, string Platform)>();
        await using (var q = ds.CreateCommand("SELECT s.patch_id, p.title, p.platform FROM zentriq.patch_stage s JOIN zentriq.patches p ON p.id = s.patch_id WHERE s.state = 'ready' ORDER BY s.fast_track DESC, s.stored_at LIMIT 20"))
        await using (var r = await q.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) ready.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        if (ready.Count == 0) return 0;
        if (s.TestAssetIds.Length == 0 && s.TestGroupIds.Length == 0)
        {
            await SetStateAsync(ds, ready.Select(x => x.Id).ToArray(), "untested", "No test machines are chosen (Staging › Testing). Approve it with fast-track, or choose test machines and test it again.", ct);
            return 0;
        }
        var all = await DeviceTargets.ResolveAsync(ds, new TargetSpec(s.TestAssetIds, s.TestGroupIds, null, false), PatchStore.Capability, ct, 500);
        var started = 0;
        foreach (var (id, title, platform) in ready)
        {
            var testers = all.Where(t => t.Family == platform).Select(t => t.AssetId).ToArray();
            var os = platform == "linux" ? "Linux" : "Windows";
            var missing = new List<Guid>();
            await using (var q = ds.CreateCommand("SELECT asset_id FROM zentriq.asset_patches WHERE patch_id = @p AND state IN ('missing','failed') AND asset_id = ANY(@a)"))
            {
                q.Parameters.AddWithValue("p", id);
                q.Parameters.AddWithValue("a", testers);
                await using var r = await q.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) missing.Add(r.GetGuid(0));
            }
            if (missing.Count == 0)
            {
                await SetStateAsync(ds, [id], "untested", testers.Length == 0
                    ? $"None of the chosen test machines has a {os} agent that can install updates."
                    : platform == "linux"
                        ? "No Linux test machine misses this package (it may be for another distribution or architecture). Add a test machine like the devices that need it, or approve it with fast-track."
                        : "No test machine misses this update (it may be for another Windows version or product). Add a test machine like the devices that need it, or approve it with fast-track.", ct);
                continue;
            }
            PatchJobResult job;
            try
            {
                job = await PatchStore.CreateJobAsync(ds, new PatchJobRequest($"Test: {title}", [id], false, null, "when-needed", new TargetSpec([.. missing], null, null, false),
                    platform, "Installed on the test machines by the staging pipeline.", null, "staging", "test"), null, ct, protector);
            }
            catch (InvalidOperationException ex)
            {
                await using var w = ds.CreateCommand("UPDATE zentriq.patch_stage SET message = @m, updated_at = now() WHERE patch_id = @p AND state = 'ready'");
                w.Parameters.AddWithValue("p", id);
                w.Parameters.AddWithValue("m", "Waiting: " + ex.Message);
                await w.ExecuteNonQueryAsync(ct);
                continue;
            }
            await using var conn = await ds.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            int sent;
            string? skipped = null;
            await using (var ins = new NpgsqlCommand("""
                INSERT INTO zentriq.patch_stage_tests (patch_id, asset_id, state, message)
                SELECT @p, d.asset_id, 'installing', 'Installing from the staging server.' FROM zentriq.patch_job_devices d WHERE d.job_id = @j AND d.action_id IS NOT NULL
                ON CONFLICT (patch_id, asset_id) DO UPDATE SET state = 'installing', message = EXCLUDED.message, installed_at = NULL, checked_at = NULL, updated_at = now()
                """, conn, tx))
            {
                ins.Parameters.AddWithValue("p", id);
                ins.Parameters.AddWithValue("j", job.Id);
                sent = await ins.ExecuteNonQueryAsync(ct);
            }
            if (sent == 0)
                await using (var why = new NpgsqlCommand("SELECT skipped FROM zentriq.patch_job_devices WHERE job_id = @j AND skipped IS NOT NULL LIMIT 1", conn, tx))
                {
                    why.Parameters.AddWithValue("j", job.Id);
                    skipped = await why.ExecuteScalarAsync(ct) as string;
                }
            await using (var up = new NpgsqlCommand("""
                UPDATE zentriq.patch_stage SET state = @st, message = @m, test_job_id = @j, test_started_at = CASE WHEN @st = 'testing' THEN now() END, updated_at = now()
                 WHERE patch_id = @p AND state = 'ready'
                """, conn, tx))
            {
                up.Parameters.AddWithValue("p", id);
                up.Parameters.AddWithValue("j", job.Id);
                up.Parameters.AddWithValue("st", sent > 0 ? "testing" : "untested");
                up.Parameters.AddWithValue("m", sent > 0 ? $"Installing on {sent} test machine(s)." : "Could not be sent to a test machine: " + (skipped ?? "no capable agent."));
                await up.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            if (sent > 0) started++;
        }
        return started;
    }

    private static async Task SetStateAsync(NpgsqlDataSource ds, string[] ids, string state, string message, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("UPDATE zentriq.patch_stage SET state = @st, message = @m, updated_at = now() WHERE patch_id = ANY(@ids)");
        cmd.Parameters.AddWithValue("ids", ids);
        cmd.Parameters.AddWithValue("st", state);
        cmd.Parameters.AddWithValue("m", message);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Follows the test machines: the installation result (from the device's next scan, or the failed action), a scan
    /// after a restart, a health check once installed; a failure fails the test, all healthy starts the soak period.
    /// </summary>
    private static async Task<(int Failed, int Soaking)> FollowTestsAsync(NpgsqlDataSource ds, StagingSettings s, DateTimeOffset now, CancellationToken ct)
    {
        // Installed or failed, as the device reported after the test started.
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage_tests t
               SET state = CASE ap.state WHEN 'installed' THEN 'installed' ELSE 'failed' END,
                   message = CASE ap.state WHEN 'installed' THEN 'Installed; checking the device.' ELSE COALESCE(ap.message, 'The installation failed.') END,
                   installed_at = CASE WHEN ap.state = 'installed' THEN COALESCE(ap.installed_at, now()) END, updated_at = now()
              FROM zentriq.patch_stage s, zentriq.asset_patches ap
             WHERE t.state = 'installing' AND s.patch_id = t.patch_id AND s.state = 'testing'
               AND ap.asset_id = t.asset_id AND ap.patch_id = t.patch_id AND ap.state IN ('installed','failed') AND ap.updated_at >= s.test_started_at
            """))
            await cmd.ExecuteNonQueryAsync(ct);
        // The installation action failed without a result for the update (e.g. the download from the staging server failed).
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage_tests t SET state = 'failed', message = COALESCE(x.detail, 'The installation failed on the device.'), updated_at = now()
              FROM zentriq.patch_stage s, zentriq.patch_job_devices d, zentriq.asset_actions x
             WHERE t.state = 'installing' AND s.patch_id = t.patch_id AND s.state = 'testing' AND d.job_id = s.test_job_id AND d.asset_id = t.asset_id
               AND x.id = d.action_id AND x.status IN ('failed','expired') AND x.completed_at < now() - interval '2 minutes'
               AND NOT EXISTS (SELECT 1 FROM zentriq.asset_patches ap WHERE ap.asset_id = t.asset_id AND ap.patch_id = t.patch_id AND ap.state = 'pending_reboot')
            """))
            await cmd.ExecuteNonQueryAsync(ct);
        // Waiting for the restart: scan again every 30 minutes (after the restart the update shows as installed).
        await using (var cmd = ds.CreateCommand($"""
            INSERT INTO zentriq.asset_actions (asset_id, agent_id, channel, kind, target, operation, detail, automatic)
            SELECT DISTINCT ON (t.asset_id) t.asset_id, r.id, 'agent', 'patch', 'scan', 'scan', 'Scan after the restart (staging test)', true
              FROM zentriq.patch_stage_tests t
              JOIN zentriq.patch_stage s ON s.patch_id = t.patch_id AND s.state = 'testing'
              JOIN zentriq.asset_patches ap ON ap.asset_id = t.asset_id AND ap.patch_id = t.patch_id AND ap.state = 'pending_reboot'
              JOIN LATERAL (SELECT x.id FROM zentriq.agent_registrations x WHERE x.asset_id = t.asset_id AND x.status = 'active' AND '{PatchStore.Capability}' = ANY(x.capabilities)
                             ORDER BY x.last_checkin_at DESC NULLS LAST LIMIT 1) r ON true
             WHERE t.state = 'installing'
               AND NOT EXISTS (SELECT 1 FROM zentriq.asset_actions o WHERE o.asset_id = t.asset_id AND o.kind = 'patch'
                                 AND (o.status IN ('queued','sent','running') OR (o.operation = 'scan' AND o.requested_at > now() - interval '30 minutes')))
            """))
            await cmd.ExecuteNonQueryAsync(ct);
        // Installed: a health check; its result decides.
        await QueueHealthAsync(ds, s, "t.state = 'installed' AND s.state = 'testing'", "COALESCE(t.installed_at, now()) - interval '10 minutes'", "COALESCE(t.installed_at, s.test_started_at)", ct);
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage_tests t SET state = CASE WHEN h.ok THEN 'healthy' ELSE 'unhealthy' END, message = h.message, checked_at = h.checked_at, updated_at = now()
              FROM zentriq.patch_health h, zentriq.patch_stage s
             WHERE t.state = 'installed' AND s.patch_id = t.patch_id AND s.state = 'testing' AND h.asset_id = t.asset_id AND h.checked_at > t.installed_at
            """))
            await cmd.ExecuteNonQueryAsync(ct);
        // A failure on any test machine fails the test; all healthy starts the soak period.
        int failed, soaking;
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage s SET state = 'test_failed', updated_at = now(),
                   message = 'Failed on ' || COALESCE(a.hostname, 'a test machine') || ': ' || COALESCE(t.message, t.state)
              FROM zentriq.patch_stage_tests t JOIN zentriq.assets a ON a.id = t.asset_id
             WHERE s.state = 'testing' AND t.patch_id = s.patch_id AND t.state IN ('failed','unhealthy')
            """))
            failed = await cmd.ExecuteNonQueryAsync(ct);
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage s SET state = 'soaking', updated_at = now(),
                   soak_until = CASE WHEN s.fast_track THEN @now ELSE @now + make_interval(days => @days) END,
                   message = CASE WHEN s.fast_track OR @days = 0 THEN 'Healthy on every test machine.'
                                  ELSE 'Healthy on every test machine; watched until ' || to_char((@now + make_interval(days => @days)) AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI') || ' UTC.' END
             WHERE s.state = 'testing'
               AND EXISTS (SELECT 1 FROM zentriq.patch_stage_tests t WHERE t.patch_id = s.patch_id)
               AND NOT EXISTS (SELECT 1 FROM zentriq.patch_stage_tests t WHERE t.patch_id = s.patch_id AND t.state <> 'healthy')
            """))
        {
            cmd.Parameters.AddWithValue("now", now);
            cmd.Parameters.AddWithValue("days", s.SoakDays);
            soaking = await cmd.ExecuteNonQueryAsync(ct);
        }
        return (failed, soaking);
    }

    /// <summary>Queues a health check (patch/health) on test machines matching <paramref name="where"/> (aliases t, s) that
    /// have no check newer than <paramref name="newerThan"/> and no patch action under way.</summary>
    private static async Task QueueHealthAsync(NpgsqlDataSource ds, StagingSettings s, string where, string since, string newerThan, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"""
            INSERT INTO zentriq.asset_actions (asset_id, agent_id, channel, kind, target, operation, argument, detail, automatic)
            SELECT DISTINCT ON (t.asset_id) t.asset_id, r.id, 'agent', 'patch', 'health', 'health',
                   json_build_object('since', to_char(({since}) AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
                                     'services', CASE WHEN r.platform LIKE 'linux%' THEN @lsvc::text[] ELSE @svc::text[] END, 'maxCriticalEvents', @max)::text,
                   'Health check after installing ' || p.title, true
              FROM zentriq.patch_stage_tests t
              JOIN zentriq.patch_stage s ON s.patch_id = t.patch_id
              JOIN zentriq.patches p ON p.id = t.patch_id
              JOIN LATERAL (SELECT x.id, x.platform FROM zentriq.agent_registrations x WHERE x.asset_id = t.asset_id AND x.status = 'active' AND '{Capability}' = ANY(x.capabilities)
                             ORDER BY x.last_checkin_at DESC NULLS LAST LIMIT 1) r ON true
              LEFT JOIN zentriq.patch_health h ON h.asset_id = t.asset_id
             WHERE {where} AND (h.checked_at IS NULL OR h.checked_at <= {newerThan})
               AND NOT EXISTS (SELECT 1 FROM zentriq.asset_actions o WHERE o.asset_id = t.asset_id AND o.kind = 'patch' AND o.status IN ('queued','sent','running'))
               AND NOT EXISTS (SELECT 1 FROM zentriq.asset_actions o WHERE o.asset_id = t.asset_id AND o.kind = 'patch' AND o.operation = 'health'
                                 AND o.status IN ('failed','expired') AND o.requested_at > now() - interval '30 minutes')
            """);
        cmd.Parameters.AddWithValue("svc", s.Services);
        cmd.Parameters.AddWithValue("lsvc", s.LinuxServices ?? []);
        cmd.Parameters.AddWithValue("max", s.MaxCriticalEvents);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>At the end of the soak period every test machine is checked once more; healthy: passed (and approved
    /// when automatic promotion is on).</summary>
    private static async Task<(int Passed, int Approved)> EndSoakAsync(NpgsqlDataSource ds, StagingSettings s, DateTimeOffset now, CancellationToken ct)
    {
        int passed = 0, approved = 0;
        // Fast-track or no soak period: passed at once (the check after the installation was the check).
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage SET state = 'passed', passed_at = now(), updated_at = now(), message = 'Passed: installed and healthy on every test machine.'
             WHERE state = 'soaking' AND soak_until <= @now AND (fast_track OR @days = 0)
            """))
        {
            cmd.Parameters.AddWithValue("now", now);
            cmd.Parameters.AddWithValue("days", s.SoakDays);
            passed += await cmd.ExecuteNonQueryAsync(ct);
        }
        await QueueHealthAsync(ds, s, "s.state = 'soaking' AND s.soak_until <= now() AND t.state = 'healthy'", "s.test_started_at", "s.soak_until", ct);
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage_tests t SET state = CASE WHEN h.ok THEN 'healthy' ELSE 'unhealthy' END, message = h.message, checked_at = h.checked_at, updated_at = now()
              FROM zentriq.patch_health h, zentriq.patch_stage s
             WHERE s.patch_id = t.patch_id AND s.state = 'soaking' AND s.soak_until <= @now AND h.asset_id = t.asset_id AND h.checked_at > s.soak_until
            """))
        {
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage s SET state = 'test_failed', updated_at = now(),
                   message = 'Failed during the soak period on ' || COALESCE(a.hostname, 'a test machine') || ': ' || COALESCE(t.message, t.state)
              FROM zentriq.patch_stage_tests t JOIN zentriq.assets a ON a.id = t.asset_id
             WHERE s.state = 'soaking' AND t.patch_id = s.patch_id AND t.state = 'unhealthy'
            """))
            await cmd.ExecuteNonQueryAsync(ct);
        await using (var cmd = ds.CreateCommand("""
            UPDATE zentriq.patch_stage s SET state = 'passed', passed_at = now(), updated_at = now(), message = 'Passed: healthy on every test machine through the soak period.'
             WHERE s.state = 'soaking' AND s.soak_until <= @now
               AND NOT EXISTS (SELECT 1 FROM zentriq.patch_stage_tests t WHERE t.patch_id = s.patch_id AND (t.state <> 'healthy' OR t.checked_at IS NULL OR t.checked_at <= s.soak_until))
            """))
        {
            cmd.Parameters.AddWithValue("now", now);
            passed += await cmd.ExecuteNonQueryAsync(ct);
        }
        if (s.AutoPromote)
        {
            await using var cmd = ds.CreateCommand("UPDATE zentriq.patch_stage SET state = 'approved', decided_at = now(), updated_at = now(), message = 'Approved for production automatically after passing the tests.' WHERE state = 'passed'");
            approved = await cmd.ExecuteNonQueryAsync(ct);
        }
        return (passed, approved);
    }

    // ---- what the console lists -------------------------------------------------------------------------------------

    public static async Task<List<object>> ListAsync(NpgsqlDataSource ds, string? state, string? q, CancellationToken ct, string? platform = null)
    {
        await using var cmd = ds.CreateCommand("""
            SELECT s.patch_id, p.kb, p.title, p.classification, p.severity, p.product, p.released_at, s.state, s.message, s.files::text, s.av_result, s.fast_track, s.attempts,
                   s.queued_at, s.stored_at, s.test_started_at, s.soak_until, s.passed_at, s.decided_at, u.email, s.updated_at,
                   (SELECT count(*) FROM zentriq.patch_stage_tests t WHERE t.patch_id = s.patch_id),
                   (SELECT count(*) FROM zentriq.patch_stage_tests t WHERE t.patch_id = s.patch_id AND t.state = 'healthy'),
                   (SELECT count(*) FROM zentriq.patch_stage_tests t WHERE t.patch_id = s.patch_id AND t.state IN ('failed','unhealthy')),
                   (SELECT count(*) FROM zentriq.asset_patches ap WHERE ap.patch_id = s.patch_id AND ap.state IN ('missing','failed')), p.platform, p.package, p.version
              FROM zentriq.patch_stage s JOIN zentriq.patches p ON p.id = s.patch_id LEFT JOIN zentriq.users u ON u.id = s.decided_by
             WHERE (@st = '' OR s.state = @st OR (@st = 'active' AND s.state IN ('queued','downloading','scanning','ready','testing','soaking'))
                    OR (@st = 'attention' AND s.state IN ('blocked','failed','test_failed','untested','passed')))
               AND (@q = '' OR p.title ILIKE '%' || @q || '%' OR p.kb = ltrim(upper(@q), 'KB') OR p.package ILIKE '%' || @q || '%')
               AND (@pf = '' OR p.platform = @pf)
             ORDER BY CASE s.state WHEN 'passed' THEN 0 WHEN 'blocked' THEN 1 WHEN 'test_failed' THEN 2 WHEN 'failed' THEN 3 WHEN 'untested' THEN 4 ELSE 5 END, s.updated_at DESC
             LIMIT 1000
            """);
        cmd.Parameters.AddWithValue("st", state ?? "");
        cmd.Parameters.AddWithValue("q", (q ?? "").Trim());
        cmd.Parameters.AddWithValue("pf", platform is "windows" or "linux" ? platform : "");
        var list = new List<object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            DateTimeOffset? D(int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
            list.Add(new
            {
                id = r.GetString(0), kb = r.IsDBNull(1) ? null : r.GetString(1), title = r.GetString(2), classification = r.GetString(3), severity = r.GetString(4),
                product = r.IsDBNull(5) ? null : r.GetString(5), releasedAt = r.IsDBNull(6) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(6), state = r.GetString(7),
                message = r.IsDBNull(8) ? null : r.GetString(8), files = JsonSerializer.Deserialize<List<StagedFile>>(r.GetString(9), Json), avResult = r.IsDBNull(10) ? null : r.GetString(10),
                fastTrack = r.GetBoolean(11), attempts = r.GetInt32(12), queuedAt = D(13), storedAt = D(14), testStartedAt = D(15), soakUntil = D(16), passedAt = D(17),
                decidedAt = D(18), decidedBy = r.IsDBNull(19) ? null : r.GetString(19), updatedAt = D(20),
                tests = r.GetInt64(21), healthy = r.GetInt64(22), testFailed = r.GetInt64(23), missingOn = r.GetInt64(24),
                platform = r.GetString(25), package = r.IsDBNull(26) ? null : r.GetString(26), version = r.IsDBNull(27) ? null : r.GetString(27),
            });
        }
        return list;
    }

    public static async Task<List<object>> TestsAsync(NpgsqlDataSource ds, string patchId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            SELECT t.asset_id, COALESCE(a.hostname, host(a.primary_ip)), t.state, t.message, t.installed_at, t.checked_at, t.updated_at, h.details::text
              FROM zentriq.patch_stage_tests t JOIN zentriq.assets a ON a.id = t.asset_id LEFT JOIN zentriq.patch_health h ON h.asset_id = t.asset_id
             WHERE t.patch_id = @p ORDER BY lower(a.hostname)
            """);
        cmd.Parameters.AddWithValue("p", patchId);
        var list = new List<object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new
            {
                assetId = r.GetGuid(0), device = r.IsDBNull(1) ? null : r.GetString(1), state = r.GetString(2), message = r.IsDBNull(3) ? null : r.GetString(3),
                installedAt = r.IsDBNull(4) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(4), checkedAt = r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5),
                updatedAt = r.GetFieldValue<DateTimeOffset>(6), health = r.IsDBNull(7) ? (JsonElement?)null : JsonDocument.Parse(r.GetString(7)).RootElement,
            });
        return list;
    }

    /// <summary>Asks devices for a health check now (the same check the test machines run).</summary>
    public static async Task<int> RequestHealthAsync(NpgsqlDataSource ds, Guid[] assetIds, StagingSettings s, Guid? userId, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"""
            INSERT INTO zentriq.asset_actions (asset_id, agent_id, channel, kind, target, operation, argument, requested_by, detail)
            SELECT a.id, r.id, 'agent', 'patch', 'health', 'health',
                   json_build_object('since', to_char((now() - interval '24 hours') AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
                                     'services', CASE WHEN r.platform LIKE 'linux%' THEN @lsvc::text[] ELSE @svc::text[] END, 'maxCriticalEvents', @max)::text,
                   @by, 'Health check'
              FROM zentriq.assets a
              JOIN LATERAL (SELECT x.id, x.platform FROM zentriq.agent_registrations x WHERE x.asset_id = a.id AND x.status = 'active' AND '{Capability}' = ANY(x.capabilities)
                             ORDER BY x.last_checkin_at DESC NULLS LAST LIMIT 1) r ON true
             WHERE a.id = ANY(@ids) AND a.status = 'active'
               AND NOT EXISTS (SELECT 1 FROM zentriq.asset_actions o WHERE o.asset_id = a.id AND o.kind = 'patch' AND o.operation = 'health' AND o.status IN ('queued','sent','running'))
            """);
        cmd.Parameters.AddWithValue("ids", assetIds);
        cmd.Parameters.AddWithValue("svc", s.Services);
        cmd.Parameters.AddWithValue("lsvc", s.LinuxServices ?? []);
        cmd.Parameters.AddWithValue("max", s.MaxCriticalEvents);
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The test machines (Windows and Linux) with their last health check (console).</summary>
    public static async Task<List<object>> TestMachinesAsync(NpgsqlDataSource ds, StagingSettings s, CancellationToken ct)
    {
        var targets = s.TestAssetIds.Length == 0 && s.TestGroupIds.Length == 0 ? [] : await DeviceTargets.ResolveAsync(ds, new TargetSpec(s.TestAssetIds, s.TestGroupIds, null, false), Capability, ct, 500);
        var health = new Dictionary<Guid, (DateTimeOffset At, bool Ok, string? Message)>();
        await using (var cmd = ds.CreateCommand("SELECT asset_id, checked_at, ok, message FROM zentriq.patch_health WHERE asset_id = ANY(@a)"))
        {
            cmd.Parameters.AddWithValue("a", targets.Select(t => t.AssetId).ToArray());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) health[r.GetGuid(0)] = (r.GetFieldValue<DateTimeOffset>(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3));
        }
        return targets.Select(t => (object)new
        {
            assetId = t.AssetId, device = t.Name, windows = t.Family == "windows", platform = t.Family, capable = t.Capable && t.AgentId is not null,
            checkedAt = health.TryGetValue(t.AssetId, out var h) ? h.At : (DateTimeOffset?)null, ok = health.TryGetValue(t.AssetId, out var h2) ? h2.Ok : (bool?)null,
            message = health.TryGetValue(t.AssetId, out var h3) ? h3.Message : null,
        }).ToList();
    }
}
