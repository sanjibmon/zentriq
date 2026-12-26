using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Application.Discovery;
using Zentriq.Domain;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Jobs;

namespace Zentriq.Infrastructure.Discovery;

/// <summary>Active Directory source for scan type "ad": computers under BaseDn become targets.</summary>
public sealed record DirectorySource(string? Server, string? BaseDn, bool Ldaps, Guid? CredentialId, int? InactiveDays, Guid? ConnectionId = null);

/// <summary>A scan as the console, the API, a saved profile or a schedule asks for it.</summary>
/// <param name="Ports">Explicit TCP ports (API and earlier builds); ignored when a port profile is chosen.</param>
/// <param name="PortProfileId">Port profile to use; the default profile when neither this nor <paramref name="Ports"/> is given.</param>
/// <param name="NetworkIds">Saved network ranges whose targets and exclusions are added to the scan.</param>
public sealed record ScanRequest(string? Name, string ScanType, string? TargetsText, string? ExcludeText, int? Concurrency, int? TimeoutMs, int[]? Ports,
    Guid[]? CredentialIds = null, DirectorySource? Directory = null, bool? SnmpPublic = null, bool? FollowNeighbors = null,
    Guid? PortProfileId = null, Guid[]? NetworkIds = null, bool? Icmp = null, int? Retries = null, string[]? UdpProbes = null);

/// <summary>
/// Persisted scan configuration consumed by the worker (no secrets). <see cref="UdpProbes"/> is null for scans created
/// before build 173: the worker then probes as it did before (fixed identification ports, SNMP only).
/// </summary>
public sealed record ScanConfig(string ScanType, string TargetsText, string ExcludeText, int Concurrency, int TimeoutMs, int[] Ports, IReadOnlyList<string> ApprovedScopes, int MaxTargets,
    Guid[]? CredentialIds = null, DirectorySource? Directory = null, bool? SnmpPublic = null, bool? FollowNeighbors = null,
    Guid? PortProfileId = null, string? PortProfileName = null, string[]? UdpProbes = null, bool? Icmp = null, int? Retries = null, Guid[]? NetworkIds = null);

public sealed record SafeguardSettings(ScanSafeguards Safeguards, int ConfirmAbove, int DefaultConcurrency, int MaxConcurrency, int ProbeTimeoutMs, int Retries, int MaxProfilePorts);

/// <summary>Result of <see cref="ScanFactory.CreateAsync"/>: the queued scan, or the field and messages that refused it.</summary>
public sealed record ScanCreateResult(DiscoveryScan? Scan, string? Field, IReadOnlyList<string> Errors)
{
    public bool Ok => Errors.Count == 0;
    /// <summary>Addresses the scan covers (validation only).</summary>
    public long Total { get; init; }
    public static ScanCreateResult Fail(string field, params string[] errors) => new(null, field, errors);
}

public sealed record PortProfile(Guid Id, string Name, string Description, int[] TcpPorts, string[] UdpProbes, bool Icmp, bool Builtin, bool IsDefault);

/// <summary>
/// Validates a scan request against the safeguards and queues it as a durable job. Used by the console and API (ad hoc
/// scans, re-runs, profiles) and by the worker's scheduler, so every scan is checked the same way. Build 173.
/// </summary>
public static class ScanFactory
{
    public static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    public static readonly int[] LegacyDefaultPorts = [22, 80, 135, 139, 443, 445, 3389, 5985, 5986];
    public static readonly string[] SupportedTypes = ["ip", "single", "list", "ad"];

    public static async Task<SafeguardSettings> LoadSafeguardsAsync(ZentriqDbContext db, CancellationToken ct)
    {
        var s = await db.SystemSettings.AsNoTracking().Where(x => x.Key.StartsWith("discovery.")).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        int I(string k, int d) => s.TryGetValue(k, out var v) && int.TryParse(v.Trim('"'), out var n) ? n : d;
        var scopes = s.TryGetValue("discovery.approved_scopes", out var j) ? JsonSerializer.Deserialize<List<string>>(j) ?? [] : [];
        return new SafeguardSettings(new ScanSafeguards(scopes, I("discovery.max_targets", 65536), I("discovery.min_prefix", 16)),
            I("discovery.confirm_above", 4096), I("discovery.default_concurrency", 32), I("discovery.max_concurrency", 128), I("discovery.probe_timeout_ms", 1500),
            Math.Clamp(I("discovery.retries", 1), 0, 3), Math.Clamp(I("discovery.max_profile_ports", 1024), 1, 4096));
    }

    public static async Task<List<PortProfile>> PortProfilesAsync(NpgsqlConnection conn, CancellationToken ct, Guid? id = null)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT id, name, description, tcp_ports, udp_probes, icmp, builtin, is_default FROM zentriq.discovery_port_profiles
             WHERE @id::uuid IS NULL OR id = @id ORDER BY builtin DESC, name
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = (object?)id ?? DBNull.Value });
        var list = new List<PortProfile>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new PortProfile(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<int[]>(3), r.GetFieldValue<string[]>(4), r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7)));
        return list;
    }

    private static async Task<NpgsqlConnection> OpenAsync(ZentriqDbContext db, CancellationToken ct)
    {
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        return conn;
    }

    /// <param name="validateOnly">Check everything (targets, safeguards, credentials, profile, networks) without queuing a scan.</param>
    public static async Task<ScanCreateResult> CreateAsync(ScanRequest body, Guid? profileId, Guid? userId, ZentriqDbContext db, JobQueue jobs, CancellationToken ct, bool validateOnly = false)
    {
        if (!SupportedTypes.Contains(body.ScanType)) return ScanCreateResult.Fail("scanType", "Unsupported scan type.");
        var sg = await LoadSafeguardsAsync(db, ct);
        var conn = await OpenAsync(db, ct);

        var credIds = (body.CredentialIds ?? []).Distinct().Take(10).ToArray();
        if (credIds.Length > 0)
        {
            var known = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM zentriq.credentials WHERE id = ANY({credIds})").ToListAsync(ct);
            if (known.Count != credIds.Length) return ScanCreateResult.Fail("credentialIds", "One or more selected credentials no longer exist.");
        }

        // Ports and probes: a port profile (the default one unless chosen), or explicit ports given through the API.
        int[] ports;
        string[]? udp;
        bool? icmp;
        Guid? portProfileId = null;
        string? portProfileName = null;
        if (body.PortProfileId is null && body.Ports is { Length: > 0 })
        {
            ports = body.Ports.Where(p => p is > 0 and < 65536).Distinct().Take(sg.MaxProfilePorts).ToArray();
            udp = body.UdpProbes?.Where(ServiceCatalog.UdpProbeNames.Contains).Distinct().ToArray();
            icmp = body.Icmp;
        }
        else
        {
            var profiles = await PortProfilesAsync(conn, ct, body.PortProfileId);
            var profile = body.PortProfileId is null ? profiles.FirstOrDefault(p => p.IsDefault) ?? profiles.FirstOrDefault() : profiles.FirstOrDefault();
            if (profile is null)
                return body.PortProfileId is null ? await LegacyAsync() : ScanCreateResult.Fail("portProfileId", "The selected port profile no longer exists.");
            portProfileId = profile.Id;
            portProfileName = profile.Name;
            ports = profile.TcpPorts;
            udp = (body.UdpProbes ?? profile.UdpProbes).Where(ServiceCatalog.UdpProbeNames.Contains).Distinct().ToArray();
            icmp = body.Icmp ?? profile.Icmp;
        }
        var retries = Math.Clamp(body.Retries ?? sg.Retries, 0, 3);
        var concurrency = Math.Clamp(body.Concurrency ?? sg.DefaultConcurrency, 1, sg.MaxConcurrency);
        var timeout = Math.Clamp(body.TimeoutMs ?? sg.ProbeTimeoutMs, 200, 10_000);

        if (body.ScanType == "ad")
        {
            var d = body.Directory;
            if (d?.ConnectionId is { } connId)
            {
                var row = await db.Database.SqlQuery<string>($"SELECT concat_ws(chr(31), coalesce(server_host, ''), coalesce(base_dn, ''), transport, inactive_days::text) AS \"Value\" FROM zentriq.directory_connections WHERE id = {connId}").FirstOrDefaultAsync(ct);
                if (row is null) return ScanCreateResult.Fail("directory.connectionId", "The Active Directory connection no longer exists.");
                var f = row.Split('\u001f');
                d = new DirectorySource(f[0], f[1], f[2] == "ldaps", null, d.InactiveDays ?? int.Parse(f[3]), connId);
            }
            else
            {
                if (d is null || string.IsNullOrWhiteSpace(d.Server) || string.IsNullOrWhiteSpace(d.BaseDn))
                    return ScanCreateResult.Fail("directory", "Choose an Active Directory connection (Discovery > Active Directory).");
                if (!d.BaseDn.Contains("DC=", StringComparison.OrdinalIgnoreCase))
                    return ScanCreateResult.Fail("directory.baseDn", "Use a distinguished name, e.g. OU=Servers,DC=corp,DC=example,DC=com.");
                if (d.CredentialId is not { } dirCredId)
                    return ScanCreateResult.Fail("directory.credentialId", "Choose a directory (LDAP bind) or Windows domain credential with read access to the directory.");
                var kind = await db.Database.SqlQuery<string>($"SELECT kind AS \"Value\" FROM zentriq.credentials WHERE id = {dirCredId}").FirstOrDefaultAsync(ct);
                if (kind is not ("ldap_bind" or "windows_domain"))
                    return ScanCreateResult.Fail("directory.credentialId", "Choose a directory (LDAP bind) or Windows domain credential with read access to the directory.");
                d = d with { Server = d.Server.Trim(), BaseDn = d.BaseDn.Trim() };
            }
            var adConfig = new ScanConfig("ad", "", body.ExcludeText ?? "", concurrency, timeout, ports, sg.Safeguards.ApprovedScopes, sg.Safeguards.MaxTargets, credIds,
                d, body.SnmpPublic, null, portProfileId, portProfileName, udp, icmp, retries);
            return validateOnly ? new ScanCreateResult(null, null, []) : await PersistAsync(body, adConfig, 0, profileId, userId, db, jobs, ct);
        }

        // Saved network ranges add their targets and exclusions.
        var targetsText = body.TargetsText ?? "";
        var excludeText = body.ExcludeText ?? "";
        var networkIds = (body.NetworkIds ?? []).Distinct().Take(100).ToArray();
        if (networkIds.Length > 0)
        {
            await using var cmd = new NpgsqlCommand("SELECT targets, exclusions FROM zentriq.discovery_networks WHERE id = ANY(@ids)", conn);
            cmd.Parameters.AddWithValue("ids", networkIds);
            var found = 0;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                {
                    found++;
                    targetsText += "\n" + r.GetString(0);
                    if (!r.IsDBNull(1) && r.GetString(1).Length > 0) excludeText += "\n" + r.GetString(1);
                }
            if (found != networkIds.Length) return ScanCreateResult.Fail("networkIds", "One or more selected network ranges no longer exist.");
        }
        var parsed = TargetParser.Parse(targetsText, excludeText, sg.Safeguards);
        if (body.ScanType == "single" && parsed.Items.Count == 1 && parsed.Items[0].Count != 1)
            return ScanCreateResult.Fail("targetsText", "A single-host scan takes exactly one IP address or hostname.");
        if (!parsed.IsValid) return new ScanCreateResult(null, "targetsText", parsed.Errors.ToArray());
        var config = new ScanConfig(body.ScanType, targetsText.Trim(), excludeText.Trim(), concurrency, timeout, ports, sg.Safeguards.ApprovedScopes, sg.Safeguards.MaxTargets, credIds,
            null, body.SnmpPublic, body.FollowNeighbors, portProfileId, portProfileName, udp, icmp, retries, networkIds.Length > 0 ? networkIds : null);
        return validateOnly ? new ScanCreateResult(null, null, []) { Total = parsed.TotalAddresses } : await PersistAsync(body, config, parsed.TotalAddresses, profileId, userId, db, jobs, ct);

        // No port profile exists (database from before build 173 and the migration has not run): earlier behaviour.
        Task<ScanCreateResult> LegacyAsync() => CreateAsync(body with { Ports = LegacyDefaultPorts, PortProfileId = null }, profileId, userId, db, jobs, ct, validateOnly);
    }

    private static async Task<ScanCreateResult> PersistAsync(ScanRequest body, ScanConfig config, long totalAddresses, Guid? profileId, Guid? userId, ZentriqDbContext db, JobQueue jobs, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var scan = new DiscoveryScan
        {
            Id = Guid.NewGuid(),
            Name = string.IsNullOrWhiteSpace(body.Name) ? $"{(body.ScanType switch { "single" => "Single host", "ad" => "Active Directory", _ => "IP scan" })} {now:yyyy-MM-dd HH:mm} UTC" : body.Name.Trim()[..Math.Min(body.Name.Trim().Length, 200)],
            ScanType = body.ScanType, ProfileId = profileId, Config = JsonSerializer.Serialize(config, JsonOpts), Status = "queued",
            TotalTargets = (int)Math.Min(totalAddresses, int.MaxValue), CreatedBy = userId, CreatedAt = now,
        };

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.DiscoveryScans.Add(scan);
        await db.SaveChangesAsync(ct);
        scan.JobId = await jobs.EnqueueAsync(new EnqueueRequest(JobTypes.DiscoveryScan, new { scanId = scan.Id }, $"scan:{scan.Id}",
                Priority: 50, MaxAttempts: 3, TimeoutSeconds: 6 * 3600, CreatedBy: userId),
            (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new ScanCreateResult(scan, null, []);
    }
}
