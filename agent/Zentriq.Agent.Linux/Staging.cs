using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zentriq.Inventory;

namespace Zentriq.AgentLinux;

/// <summary>
/// Linux devices and the patch staging server (build 158): the package files of each upgrade for the scan, and the
/// installation of package files stored on the staging server. A stored file is installed only when it is the one this
/// device's own repository data names: for .deb the SHA-256 in the signed apt index (apt-cache show), for .rpm a valid
/// GPG signature from a key the device trusts (rpm -K).
/// </summary>
internal static class StagedLinux
{
    private static readonly TimeSpan DownloadBudget = TimeSpan.FromMinutes(5);

    /// <summary>deb (apt) or rpm (dnf / yum); null: staging is not possible on this device (zypper or none).</summary>
    public static string? Format => Shell.Exists("apt-get") && Shell.Exists("dpkg") ? "deb" : (Shell.Exists("dnf") || Shell.Exists("yum")) && Shell.Exists("rpm") ? "rpm" : null;

    private static string Work => Path.Combine(Paths.Data, "staged");

    // ---- the scan: which files each upgrade downloads -------------------------------------------------------------

    /// <summary>The package files each upgrade would download (package → files), from the device's package manager.</summary>
    public static Dictionary<string, List<Dictionary<string, object?>>> Downloads(string source, List<LinuxUpdate> updates)
    {
        var map = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        var sw = Stopwatch.StartNew();
        string? firstProblem = null;
        try
        {
            if (source == "apt")
            {
                // An empty archive folder, so apt names every file (also those it has already downloaded).
                var empty = Path.Combine(Paths.Data, "apt-empty");
                Directory.CreateDirectory(Path.Combine(empty, "partial"));
                foreach (var u in updates.Take(300))
                {
                    if (sw.Elapsed > DownloadBudget) { Log.Warn($"Patch management: listing the files of {updates.Count} upgrades took too long; the rest are listed at the next scan."); break; }
                    var r = Shell.Run("apt-get", ["install", "--only-upgrade", "--print-uris", "-qq", "-y", "-o", "Dir::Cache::Archives=" + empty + "/", u.Package], TimeSpan.FromMinutes(1));
                    // apt leaves the checksum out for an unsigned ([trusted=yes]) repository: take it from the apt index then.
                    var files = r.Ok ? LinuxStaging.ParseAptPrintUris(r.Output, n => AptIndexSha256(n) is { } h ? "SHA256:" + h : null) : new List<LinuxPackageFile>();
                    if (files.Count > 0) map[u.Package] = files.Select(ToDict).ToList();
                    else if (firstProblem is null) firstProblem = $"{u.Package}: " + (r.Ok ? "neither apt nor its index named a SHA-256 or SHA-512 checksum for the file (" + ServiceActions.Last(r.Output) + ")" : ServiceActions.Last(r.Text));
                }
            }
            else
            {
                var pm = source;
                var specs = updates.Where(u => u.Arch is not null).Take(500).ToList();
                foreach (var chunk in specs.Chunk(50))
                {
                    if (sw.Elapsed > DownloadBudget) break;
                    var args = new List<string>();
                    var program = pm;
                    if (pm == "dnf") args.AddRange(["-q", "-C", "repoquery", "--location"]);
                    else if (Shell.Exists("repoquery")) { program = "repoquery"; args.AddRange(["-q", "-C", "--location"]); }
                    else break;   // yum without yum-utils
                    args.AddRange(chunk.Select(u => $"{u.Package}-{StripEpoch(u.Version)}.{u.Arch}"));
                    var r = Shell.Run(program, args, TimeSpan.FromMinutes(2));
                    if (!r.Ok && r.Output.Length == 0) continue;
                    var files = LinuxStaging.ParseRpmLocations(r.Output);
                    foreach (var u in chunk)
                    {
                        var expected = $"{u.Package}-{StripEpoch(u.Version)}.{u.Arch}.rpm";
                        var mine = files.Where(f => f.Name == expected).ToList();
                        if (mine.Count > 0) map[u.Package] = mine.Select(ToDict).ToList();
                    }
                }
            }
        }
        catch (Exception ex) { Log.Warn("Patch management: could not list the package files for the staging server: " + ex.Message); }
        Log.Info($"Patch management: listed the package files of {map.Count} of {updates.Count} upgrade(s) for the staging server"
            + (firstProblem is null ? "." : $"; not for {firstProblem}"));
        return map;
    }

    private static string StripEpoch(string version) => version.IndexOf(':') is var i and >= 0 ? version[(i + 1)..] : version;

    private static Dictionary<string, object?> ToDict(LinuxPackageFile f) => new() { ["url"] = f.Url, ["name"] = f.Name, ["size"] = f.Size, ["hash"] = f.Hash };

    // ---- installing from the staging server ------------------------------------------------------------------------

    private sealed record Staged(string Name, string Sha256);

    /// <summary>
    /// Downloads the files of the chosen packages from the staging server (key pin, ticket), checks each (SHA-256 from the
    /// Zentriq server, then this device's repository data) and installs them with the package manager. Returns the
    /// package manager's result and the updates that were refused (id → reason).
    /// </summary>
    public static (Shell.Result Result, Dictionary<string, string> Refused) Install(JsonElement staging, JsonElement files, List<string> ids, string actionId,
        Dictionary<string, string> env, CancellationToken ct)
    {
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        string? S(string k) => staging.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var url = S("url")?.TrimEnd('/');
        var pin = S("pin");
        var ticket = S("ticket");
        var format = Format;
        void RefuseAll(string why) { foreach (var id in ids) refused[id] = why; }
        if (url is null || pin is null || ticket is null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            RefuseAll("The staging server's address is missing from the deployment.");
            return (new Shell.Result(0, ""), refused);
        }
        if (format is null)
        {
            RefuseAll("This device's package manager cannot install from the staging server (apt or dnf / yum is needed).");
            return (new Shell.Result(0, ""), refused);
        }
        var arches = Arches(format);
        // The stored files of every chosen update, for this device's format and architecture.
        var byId = new Dictionary<string, List<Staged>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var list = new List<Staged>();
            if (files.ValueKind == JsonValueKind.Object && files.TryGetProperty(id, out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var f in arr.EnumerateArray())
                {
                    var name = f.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? LinuxStaging.SafeName(n.GetString()!) : null;
                    var sha = f.TryGetProperty("sha256", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString()!.ToLowerInvariant() : null;
                    if (name is null || sha is not { Length: 64 } || !LinuxStaging.Fits(name, format, arches)) continue;
                    list.Add(new Staged(name, sha));
                }
            byId[id] = list;
        }
        var pool = byId.Values.SelectMany(x => x).GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        // The files this device needs: apt names them itself; for rpm the stored files of packages installed here.
        var need = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var pkg = id.Split(':') is { Length: >= 2 } parts ? parts[1] : "";
            if (byId[id].Count == 0) { refused[id] = $"The staging server has no file of {pkg} for this device ({format}, {string.Join("/", arches)}). Add a device like this one to the scans, then retry the update in Staging."; continue; }
            if (format == "deb")
            {
                var r = Shell.Run("apt-get", ["install", "--only-upgrade", "--print-uris", "-qq", "-y", "-o", "Dir::Cache::Archives=" + Path.Combine(Paths.Data, "apt-empty") + "/", pkg], TimeSpan.FromMinutes(2));
                var names = LinuxStaging.ParseAptPrintUris(r.Output, n => AptIndexSha256(n) is { } h ? "SHA256:" + h : null).Select(f => f.Name).ToList();
                if (names.Count == 0) { refused[id] = $"apt has nothing to download for {pkg} (already up to date, or its repositories changed)."; continue; }
                var missing = names.Where(n => !pool.ContainsKey(n)).ToList();
                if (missing.Count > 0) { refused[id] = $"{pkg} needs {string.Join(", ", missing.Take(5))}, which the staging server does not have; not installed. It is stored after devices like this one report it (next scan), then retry."; continue; }
                need[id] = names;
            }
            else
            {
                need[id] = byId[id].Where(f => f.Name.StartsWith(pkg + "-", StringComparison.Ordinal) || Installed(NameOfRpmFile(f.Name))).Select(f => f.Name).Distinct().ToList();
                if (need[id].Count == 0) { refused[id] = $"None of the stored files of {pkg} is for a package installed here."; continue; }
            }
        }
        if (need.Count == 0) return (new Shell.Result(0, ""), refused);

        var folder = Path.Combine(Work, new string(actionId.Where(char.IsLetterOrDigit).Take(40).ToArray()));
        Directory.CreateDirectory(folder);
        try { File.SetUnixFileMode(Work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch (Exception) { }
        try
        {
            using var http = Client(pin);
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);   // file name → local path (checked)
            foreach (var id in need.Keys.ToList())
            {
                if (!need.ContainsKey(id)) continue;   // refused with another update's file
                foreach (var name in need[id])
                {
                    if (paths.ContainsKey(name)) continue;
                    var f = pool[name];
                    var local = Path.Combine(folder, name);
                    try
                    {
                        var got = Download(http, $"{url}/files/{f.Sha256}", ticket, local, ct);
                        if (got != f.Sha256) throw new InvalidOperationException($"it does not match the file that was scanned and tested (SHA-256 {got[..12]}… instead of {f.Sha256[..12]}…)");
                        var check = format == "deb" ? CheckDeb(name, got) : CheckRpm(local);
                        if (check is not null) throw new InvalidOperationException(check);
                        Log.Info($"Patch management: {name} from the staging server: SHA-256 verified, {(format == "deb" ? "matches this device's apt index" : "rpm signature OK")}.");
                        paths[name] = local;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        var msg = ex is HttpRequestException or IOException or TaskCanceledException ? $"Could not download {name} from the staging server ({url}): {ex.Message}" : $"{name} from the staging server was refused: {ex.Message}";
                        Log.Warn("Patch management: " + msg);
                        foreach (var other in need.Where(kv => kv.Value.Contains(name)).Select(kv => kv.Key).ToList()) { refused[other] = msg; need.Remove(other); }
                        break;
                    }
                }
            }
            var install = need.Values.SelectMany(x => x).Distinct().Where(paths.ContainsKey).Select(n => paths[n]).ToList();
            if (install.Count == 0) return (new Shell.Result(0, ""), refused);
            Log.Info($"Patch management: installing {install.Count} package file(s) from the staging server.");
            var timeout = TimeSpan.FromHours(2);
            var result = format == "deb"
                ? Shell.Run("apt-get", ["install", "-y", "-q", "-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold", .. install], timeout, env)
                : Shell.Exists("dnf") ? Shell.Run("dnf", ["install", "-y", "-q", .. install], timeout, env)
                : Shell.Run("yum", ["install", "-y", "-q", .. install], timeout, env);
            return (result, refused);
        }
        finally { try { Directory.Delete(folder, true); } catch (Exception) { } }
    }

    private static List<string> Arches(string format)
    {
        if (format == "deb")
        {
            var primary = Shell.Run("dpkg", ["--print-architecture"], TimeSpan.FromSeconds(20)).Output.Trim();
            var foreign = Shell.Run("dpkg", ["--print-foreign-architectures"], TimeSpan.FromSeconds(20)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return LinuxStaging.Arches("deb", primary, foreign);
        }
        return LinuxStaging.Arches("rpm", Shell.Run("uname", ["-m"], TimeSpan.FromSeconds(20)).Output.Trim());
    }

    private static string NameOfRpmFile(string file) => LinuxPatches.NameOfNevra(file.EndsWith(".rpm", StringComparison.Ordinal) ? file[..^4] : file) ?? file;

    private static bool Installed(string package) => Shell.Run("rpm", ["-q", "--quiet", package], TimeSpan.FromSeconds(30)).Ok;

    /// <summary>The .deb must be the one this device's own (signed) apt index names for that version.</summary>
    private static string? CheckDeb(string fileName, string sha256)
    {
        if (LinuxStaging.DebNameVersion(fileName) is not { } nv) return "its file name is not name_version_arch.deb";
        var expected = AptIndexSha256(fileName);
        if (expected is null) return $"this device's apt repositories do not list {nv.Name} {nv.Version}, so it cannot be verified";
        return expected == sha256 ? null : "its SHA-256 differs from the one in this device's apt index";
    }

    /// <summary>The SHA-256 this device's apt index lists for the package file name_version_arch.deb (lower-case hex), or null.</summary>
    private static string? AptIndexSha256(string fileName)
    {
        if (LinuxStaging.DebNameVersion(fileName) is not { } nv) return null;
        var arch = LinuxStaging.ArchOf(fileName);
        var spec = arch is null or "all" ? $"{nv.Name}={nv.Version}" : $"{nv.Name}:{arch}={nv.Version}";
        var expected = LinuxStaging.AptCacheSha256(Shell.Run("apt-cache", ["show", "--no-all-versions", spec], TimeSpan.FromMinutes(1)).Output);
        if (expected is null && arch is not null and not "all") expected = LinuxStaging.AptCacheSha256(Shell.Run("apt-cache", ["show", "--no-all-versions", $"{nv.Name}={nv.Version}"], TimeSpan.FromMinutes(1)).Output);
        return expected;
    }

    /// <summary>The .rpm must carry a valid signature from a key this device trusts.</summary>
    private static string? CheckRpm(string file)
    {
        var r = Shell.Run("rpm", ["-K", file], TimeSpan.FromMinutes(2));
        return LinuxStaging.RpmSignatureOk(r.Text) ? null : "its signature is not valid or not from a key this device trusts (" + ServiceActions.Last(r.Text) + ")";
    }

    private static HttpClient Client(string pin)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null) return false;
                try { return AgentProtocol.SpkiSha256(cert.RawData) == pin; }
                catch (FormatException) { return false; }
            },
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromHours(1) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZentriqAgent/" + AgentVersion.Current);
        return http;
    }

    private static string Download(HttpClient http, string url, string ticket, string file, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Authorization", "Zentriq " + ticket);
        using var resp = http.Send(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var text = resp.Content.ReadAsStringAsync(ct).GetAwaiter().GetResult();
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {(text.Length > 200 ? text[..200] : text)}");
        }
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var src = resp.Content.ReadAsStream(ct))
        using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
        {
            var buf = new byte[81920];
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0) { sha.AppendData(buf, 0, n); dst.Write(buf, 0, n); }
        }
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }
}

/// <summary>
/// The health check after an update on a Linux test machine (patch/health, build 158): the systemd units that must be
/// active, failed units, and critical journal entries (priority 0–2) since the installation. Sent to the server.
/// </summary>
internal static class Health
{
    public static (bool Ok, string? State, string Message) Run(ServerClient client, AgentAction a, CancellationToken ct)
    {
        Dictionary<string, JsonElement> p;
        try { p = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(a.Argument ?? "{}") ?? new(); }
        catch (JsonException) { return (false, null, "The health check request is not valid."); }
        var since = p.TryGetValue("since", out var sv) && sv.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(sv.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var s) ? s : DateTimeOffset.UtcNow.AddHours(-24);
        var services = p.TryGetValue("services", out var sl) && sl.ValueKind == JsonValueKind.Array ? sl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length is > 0 and <= 120 && x.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '@' or ':' or '-')).Take(30).ToList() : [];
        var max = p.TryGetValue("maxCriticalEvents", out var mv) && mv.ValueKind == JsonValueKind.Number ? mv.GetInt32() : 0;

        var problems = new List<string>();
        var notes = new List<string>();
        var systemd = Shell.Exists("systemctl") && Directory.Exists("/run/systemd/system");
        var stopped = new List<string>();
        var failedUnits = new List<string>();
        if (systemd)
        {
            foreach (var svc in services)
            {
                var r = Shell.Run("systemctl", ["is-active", svc], TimeSpan.FromSeconds(30));
                if (r.Output.Trim() != "active") stopped.Add($"{svc} ({(r.Output.Trim().Length > 0 ? r.Output.Trim() : "not found")})");
            }
            var f = Shell.Run("systemctl", ["--failed", "--no-legend", "--plain", "--no-pager"], TimeSpan.FromSeconds(30));
            failedUnits = f.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split(' ')[0]).Where(u => u.Length > 0).Take(20).ToList();
        }
        else if (services.Count > 0) notes.Add("systemd is not running here, so the services could not be checked");
        if (stopped.Count > 0) problems.Add("not running: " + string.Join(", ", stopped));

        int? critical = null;
        if (Shell.Exists("journalctl"))
        {
            var j = Shell.Run("journalctl", ["-q", "--no-pager", "-p", "0..2", "--since", since.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss") + " UTC", "-o", "short-iso"], TimeSpan.FromMinutes(2));
            if (j.Code == 0) critical = j.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => !l.StartsWith("--", StringComparison.Ordinal));
            else notes.Add("the journal could not be read (" + ServiceActions.Last(j.Text) + ")");
        }
        else notes.Add("journalctl is not available");
        if (critical > max) problems.Add($"{critical} critical journal entr{(critical == 1 ? "y" : "ies")} since the installation (allowed: {max})");
        var crashes = 0;
        try
        {
            if (Directory.Exists("/var/crash"))
                crashes = new DirectoryInfo("/var/crash").EnumerateFiles().Count(fi => fi.LastWriteTimeUtc > since.UtcDateTime && fi.Name.EndsWith(".crash", StringComparison.Ordinal));
        }
        catch (Exception) { }
        if (crashes > 0) problems.Add($"{crashes} crash report(s) in /var/crash since the installation");

        var ok = problems.Count == 0;
        var message = ok
            ? $"Healthy: {critical ?? 0} critical journal entr{(critical == 1 ? "y" : "ies")}, {services.Count - stopped.Count} of {services.Count} service(s) active" + (failedUnits.Count > 0 ? $"; failed units (not counted): {string.Join(", ", failedUnits.Take(5))}" : "") + (notes.Count > 0 ? "; " + string.Join("; ", notes) : "") + "."
            : "Unhealthy: " + string.Join("; ", problems) + ".";
        var details = new Dictionary<string, object?>
        {
            ["platform"] = "linux", ["since"] = since.ToString("o"), ["criticalEvents"] = critical, ["maxCriticalEvents"] = max, ["crashes"] = crashes,
            ["servicesChecked"] = services, ["servicesNotRunning"] = stopped, ["failedUnits"] = failedUnits, ["notes"] = notes,
        };
        try { client.SendJsonAsync(HttpMethod.Post, "patches/health", new Dictionary<string, object?> { ["ok"] = ok, ["message"] = message, ["details"] = details }, ct).GetAwaiter().GetResult(); }
        catch (Exception ex) { return (false, null, "The health check ran but could not be sent: " + ex.Message); }
        Log.Info("Patch management: health check: " + message);
        return (true, ok ? "healthy" : "unhealthy", message);
    }
}

/// <summary>
/// The Linux patch staging server role (build 158). When the console makes this device the Linux staging server, the
/// agent downloads each package file the Linux devices named once from the repositories, checks it against the checksum
/// from the repository's signed index (.deb) or the package's own digests (.rpm), scans it with the antivirus
/// (Microsoft Defender for Endpoint, ClamAV, a command or a watched folder), stores it by its SHA-256 (root only) and
/// serves it over HTTPS (its own certificate, pinned by the devices) to devices with a ticket from the Zentriq server.
/// </summary>
internal static class StagingRole
{
    private static readonly object Gate = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static long _revision;
    private static Config? _cfg;
    private static byte[]? _key;
    private static Thread? _thread;
    private static TcpListener? _listener;
    private static int _listenPort;
    private static X509Certificate2? _cert;
    private static string? _error;
    private static string? _firewall;
    private static DateTime _lastStatus = DateTime.MinValue;
    private static DateTime _lastCleanup = DateTime.MinValue;
    private static string? _avEngine;
    private static int _connections;

    private static string RoleFile => Path.Combine(Paths.Data, "staging-role.json");
    private static string CertFile => Path.Combine(Paths.Data, "staging-cert.pfx");

    internal sealed class Config
    {
        [JsonPropertyName("port")] public int Port { get; set; } = PatchStaging.DefaultPort;
        [JsonPropertyName("storePath")] public string? StorePath { get; set; }
        [JsonPropertyName("retentionDays")] public int RetentionDays { get; set; } = 90;
        [JsonPropertyName("avMode")] public string AvMode { get; set; } = "defender";
        [JsonPropertyName("avCommand")] public string? AvCommand { get; set; }
        [JsonPropertyName("avArguments")] public string? AvArguments { get; set; }
        [JsonPropertyName("avCleanCodes")] public string? AvCleanCodes { get; set; }
        [JsonPropertyName("avFolder")] public string? AvFolder { get; set; }
        [JsonPropertyName("avWaitSeconds")] public int AvWaitSeconds { get; set; } = 120;
        [JsonPropertyName("ticketKey")] public string? TicketKey { get; set; }
        [JsonPropertyName("revision")] public long Revision { get; set; }
        [JsonPropertyName("platform")] public string? Platform { get; set; }
    }

    private sealed class WorkItem
    {
        [JsonPropertyName("patchId")] public string PatchId { get; set; } = "";
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("package")] public string? Package { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("files")] public List<FileRef>? Files { get; set; }
    }

    private sealed class FileRef
    {
        [JsonPropertyName("url")] public string Url { get; set; } = "";
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("size")] public long? Size { get; set; }
        [JsonPropertyName("hash")] public string? Hash { get; set; }
    }

    private sealed class WorkList
    {
        [JsonPropertyName("items")] public List<WorkItem>? Items { get; set; }
        [JsonPropertyName("keep")] public List<string>? Keep { get; set; }
    }

    private static string Store => string.IsNullOrWhiteSpace(_cfg?.StorePath) ? Path.Combine(Paths.Data, "patch-store") : _cfg!.StorePath!;
    private static string Files => Path.Combine(Store, "files");
    private static string Incoming => Path.Combine(Store, "incoming");

    /// <summary>Called after each check-in: starts, changes or ends the role.</summary>
    public static void Sync(ServerClient client, StagingInfo? info, CancellationToken ct)
    {
        try
        {
            if (info is null)
            {
                if (_cfg is not null || File.Exists(RoleFile)) Stop();
                return;
            }
            if (info.Revision == _revision && _cfg is not null && _listener is not null) return;
            var json = client.SendJsonAsync(HttpMethod.Get, "staging/config", null, ct).GetAwaiter().GetResult();
            var cfg = JsonSerializer.Deserialize<Config>(json) ?? throw new InvalidOperationException("The staging configuration could not be read.");
            Apply(cfg);
            _revision = info.Revision;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _error = ex.Message;
            Log.Warn("Patch staging: " + ex.Message);
        }
    }

    private static void Apply(Config cfg)
    {
        lock (Gate)
        {
            var old = _cfg;
            _cfg = cfg;
            _key = string.IsNullOrEmpty(cfg.TicketKey) ? null : Convert.FromBase64String(cfg.TicketKey);
            _avEngine = null;
            _error = null;
            foreach (var d in new[] { Store, Files, Incoming })
            {
                Directory.CreateDirectory(d);
                File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            if (old is null || old.Port != cfg.Port || _listener is null)
            {
                StopListener(old?.Port ?? _listenPort, removeFirewall: old is not null && old.Port != cfg.Port);
                try { StartListener(cfg.Port); }
                catch (SocketException ex)
                {
                    // Reported to the console by the status loop (state "error") instead of leaving the server "pending".
                    _error = ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                        ? $"Port {cfg.Port} is already in use on this device by another program; choose another port for the staging server."
                        : $"Port {cfg.Port} could not be opened: {ex.Message}";
                    Log.Warn("Patch staging: " + _error);
                }
            }
            Paths.WriteSecret(RoleFile, JsonSerializer.SerializeToUtf8Bytes(new { port = cfg.Port, firewall = _firewall }));
            Log.Info($"Patch staging: this device is the Linux staging server (port {cfg.Port}, store {Store}, antivirus {cfg.AvMode}).");
            if (_thread is null)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "staging" };
                _thread.Start();
            }
            _lastStatus = DateTime.MinValue;
            Wake.Set();
        }
    }

    private static void Stop()
    {
        lock (Gate)
        {
            var port = _cfg?.Port ?? _listenPort;
            if (File.Exists(RoleFile))
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(RoleFile));
                    if (port == 0 && doc.RootElement.TryGetProperty("port", out var pv) && pv.ValueKind == JsonValueKind.Number) port = pv.GetInt32();
                    if (_firewall is null && doc.RootElement.TryGetProperty("firewall", out var fv) && fv.ValueKind == JsonValueKind.String) _firewall = fv.GetString();
                }
                catch (Exception) { }
            _cfg = null;
            _key = null;
            _revision = 0;
            StopListener(port, removeFirewall: true);
            try { File.Delete(RoleFile); } catch (IOException) { }
            Log.Info("Patch staging: this device is no longer the Linux staging server; the port was closed (stored files stay in " + Store + ").");
        }
    }

    // ---- HTTPS ------------------------------------------------------------------------------------------------------

    private static void StartListener(int port)
    {
        _cert = Certificate();
        TcpListener l;
        try
        {
            l = new TcpListener(IPAddress.IPv6Any, port);
            l.Server.DualMode = true;
            l.Start(64);
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.ProtocolNotSupported or SocketError.OperationNotSupported)
        {
            l = new TcpListener(IPAddress.Any, port);   // no IPv6 on this system
            l.Start(64);
        }
        _listener = l;
        _listenPort = port;
        OpenFirewall(port);
        var t = new Thread(() => Accept(l)) { IsBackground = true, Name = "staging-https" };
        t.Start();
        Log.Info($"Patch staging: serving package files on https port {port} (key pin {AgentProtocol.SpkiSha256(_cert.RawData)}){(_firewall is null ? "" : $"; opened in {_firewall}")}.");
    }

    private static void StopListener(int port, bool removeFirewall)
    {
        try { _listener?.Stop(); } catch (Exception) { }
        _listener = null;
        if (removeFirewall && port > 0) CloseFirewall(port);
    }

    private static void Accept(TcpListener l)
    {
        while (true)
        {
            TcpClient c;
            try { c = l.AcceptTcpClient(); }
            catch (Exception) { return; }   // stopped
            if (Interlocked.Increment(ref _connections) > 64) { Interlocked.Decrement(ref _connections); c.Dispose(); continue; }
            ThreadPool.QueueUserWorkItem(_ => { try { Serve(c); } finally { Interlocked.Decrement(ref _connections); c.Dispose(); } });
        }
    }

    private static void Serve(TcpClient c)
    {
        var remote = (c.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
        try
        {
            c.ReceiveTimeout = 30000;
            c.SendTimeout = 120000;
            using var ssl = new SslStream(c.GetStream(), false);
            using (var hs = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _cert, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ClientCertificateRequired = false,
                }, hs.Token).GetAwaiter().GetResult();
            var head = ReadHead(ssl);
            if (head is null) return;
            var (method, path, headers) = head.Value;
            if (path == "/health") { Text(ssl, 200, "ok", method); return; }
            if (method is not ("GET" or "HEAD") || !path.StartsWith("/files/", StringComparison.Ordinal)) { Text(ssl, 404, "Not found.", method); return; }
            var auth = headers.TryGetValue("authorization", out var av) ? av : "";
            var ticket = auth.StartsWith("Zentriq ", StringComparison.Ordinal) ? auth[8..].Trim() : null;
            var key = _key;
            if (key is null || !PatchStaging.VerifyTicket(key, ticket, DateTimeOffset.UtcNow, out var asset))
            {
                Log.Warn($"Patch staging: download refused for {remote} (no valid ticket).");
                Text(ssl, 401, "A ticket from the Zentriq server is required.", method);
                return;
            }
            var sha = path[7..].ToLowerInvariant();
            if (sha.Length != 64 || !sha.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f')) { Text(ssl, 404, "Not found.", method); return; }
            var file = Path.Combine(Files, sha);
            if (!File.Exists(file)) { Text(ssl, 404, "Not stored on this staging server.", method); return; }
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
            var hdr = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {fs.Length}\r\nX-Content-SHA256: {sha}\r\nConnection: close\r\n\r\n";
            ssl.Write(Encoding.ASCII.GetBytes(hdr));
            if (method == "GET") fs.CopyTo(ssl, 81920);
            ssl.Flush();
            Log.Info($"Patch staging: {sha[..12]}… sent to {remote} (device {asset}).");
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            Log.Info($"Patch staging: a connection from {remote} ended early: {ex.Message}");
        }
    }

    private static (string Method, string Path, Dictionary<string, string> Headers)? ReadHead(Stream s)
    {
        var buf = new List<byte>(1024);
        var one = new byte[1];
        while (buf.Count < 8192)
        {
            if (s.Read(one, 0, 1) <= 0) return null;
            buf.Add(one[0]);
            var n = buf.Count;
            if (n >= 4 && buf[n - 4] == '\r' && buf[n - 3] == '\n' && buf[n - 2] == '\r' && buf[n - 1] == '\n') break;
        }
        var lines = Encoding.ASCII.GetString(buf.ToArray()).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        var path = first[1];
        var q = path.IndexOf('?');
        return (first[0], q >= 0 ? path[..q] : path, headers);
    }

    private static void Text(Stream s, int status, string text, string method)
    {
        var body = Encoding.UTF8.GetBytes(text);
        var reason = status switch { 200 => "OK", 401 => "Unauthorized", _ => "Not Found" };
        s.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
        if (method != "HEAD") s.Write(body);
        s.Flush();
    }

    /// <summary>A self-signed ECDSA P-256 certificate kept root-only in the data folder, valid 5 years, renewed 30 days before it ends.</summary>
    private static X509Certificate2 Certificate()
    {
        if (File.Exists(CertFile))
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(CertFile, null, X509KeyStorageFlags.EphemeralKeySet);
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddDays(30)) return existing;
            }
            catch (CryptographicException ex) { Log.Warn("Patch staging: the saved certificate could not be read; creating a new one: " + ex.Message); }
        var host = Dns.GetHostName();
        string fqdn;
        try { fqdn = Dns.GetHostEntry(host).HostName; } catch (SocketException) { fqdn = host; }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=Zentriq Patch Staging, O=Zentriq", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var n in new[] { host, fqdn }.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase)) san.AddDnsName(n);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        Paths.WriteSecret(CertFile, cert.Export(X509ContentType.Pkcs12));
        Log.Info($"Patch staging: certificate created for {host}.");
        return X509CertificateLoader.LoadPkcs12FromFile(CertFile, null, X509KeyStorageFlags.EphemeralKeySet);
    }

    /// <summary>Opens the port in ufw or firewalld when one of them is active (otherwise the firewall is left alone).</summary>
    private static void OpenFirewall(int port)
    {
        _firewall = null;
        if (Shell.Exists("ufw") && Shell.Run("ufw", ["status"], TimeSpan.FromSeconds(30)).Output.Contains("Status: active", StringComparison.Ordinal))
        {
            if (Shell.Run("ufw", ["allow", $"{port}/tcp", "comment", "Zentriq patch staging"], TimeSpan.FromSeconds(30)).Ok) _firewall = "ufw";
        }
        else if (Shell.Exists("firewall-cmd") && Shell.Run("firewall-cmd", ["--state"], TimeSpan.FromSeconds(30)).Output.Trim() == "running")
        {
            Shell.Run("firewall-cmd", ["--permanent", $"--add-port={port}/tcp"], TimeSpan.FromSeconds(60));
            if (Shell.Run("firewall-cmd", [$"--add-port={port}/tcp"], TimeSpan.FromSeconds(60)).Ok) _firewall = "firewalld";
        }
    }

    private static void CloseFirewall(int port)
    {
        if (_firewall == "ufw") Shell.Run("ufw", ["delete", "allow", $"{port}/tcp"], TimeSpan.FromSeconds(30));
        else if (_firewall == "firewalld")
        {
            Shell.Run("firewall-cmd", ["--permanent", $"--remove-port={port}/tcp"], TimeSpan.FromSeconds(60));
            Shell.Run("firewall-cmd", [$"--remove-port={port}/tcp"], TimeSpan.FromSeconds(60));
        }
        _firewall = null;
    }

    // ---- the work loop ----------------------------------------------------------------------------------------------

    private static void Loop()
    {
        while (true)
        {
            Wake.WaitOne(TimeSpan.FromMinutes(1));
            if (_cfg is null) continue;
            ServerClient? client = null;
            try
            {
                client = Connect();
                if (DateTime.UtcNow - _lastStatus > TimeSpan.FromMinutes(5)) ReportStatus(client);
                var json = client.SendJsonAsync(HttpMethod.Get, "staging/work", null, CancellationToken.None).GetAwaiter().GetResult();
                var work = JsonSerializer.Deserialize<WorkList>(json);
                foreach (var item in work?.Items ?? [])
                {
                    if (_cfg is null) break;
                    Process(client, item);
                }
                if (work?.Keep is { } keep && DateTime.UtcNow - _lastCleanup > TimeSpan.FromHours(12)) { CleanUp(keep); _lastCleanup = DateTime.UtcNow; }
                if ((work?.Items?.Count ?? 0) > 0) { ReportStatus(client); Wake.Set(); }
            }
            catch (ServerException ex) when (ex.Status == HttpStatusCode.NotFound) { }
            catch (Exception ex) { Log.Warn("Patch staging: " + ex.Message); }
            finally { client?.Dispose(); }
        }
    }

    private static ServerClient Connect()
    {
        var state = AgentState.Load();
        var cert = CertificateStore.Find(state.CertThumbprint) ?? throw new InvalidOperationException("The agent certificate was not found.");
        return new ServerClient(state.ServerUrl!, state.ServerPins, cert, state.ProxyUrl, timeout: TimeSpan.FromMinutes(2));
    }

    private static void ReportStatus(ServerClient client)
    {
        long free = 0, used = 0;
        var files = 0;
        try
        {
            free = new DriveInfo(Store).AvailableFreeSpace;
            foreach (var f in new DirectoryInfo(Files).EnumerateFiles()) { used += f.Length; files++; }
        }
        catch (Exception) { }
        var ok = _listener is not null && _cert is not null && _key is not null && _error is null;
        var message = !ok ? _error ?? (_key is null ? "The download ticket key is missing; save the staging server in the console again." : "Not serving package files yet.")
            : free < 10L * 1024 * 1024 * 1024 ? $"Ready, but only {free / (1024 * 1024 * 1024)} GB free on the store's file system." : "Ready.";
        if (ok && _firewall is null && _cfg is not null) message += $" Allow TCP port {_cfg.Port} from the devices if a firewall protects this server.";
        _avEngine ??= AvEngine();
        string host;
        try { host = Dns.GetHostEntry(Dns.GetHostName()).HostName; } catch (SocketException) { host = Dns.GetHostName(); }
        var body = new Dictionary<string, object?>
        {
            ["state"] = ok ? "ready" : "error", ["message"] = message, ["pin"] = _cert is null ? null : AgentProtocol.SpkiSha256(_cert.RawData),
            ["hostName"] = host, ["avEngine"] = _avEngine, ["freeBytes"] = free, ["usedBytes"] = used, ["files"] = files,
        };
        client.SendJsonAsync(HttpMethod.Post, "staging/status", body, CancellationToken.None).GetAwaiter().GetResult();
        _lastStatus = DateTime.UtcNow;
    }

    private static void Report(ServerClient client, string patchId, string state, string? message, List<Dictionary<string, object?>>? files = null, string? av = null)
    {
        var body = new Dictionary<string, object?> { ["patchId"] = patchId, ["state"] = state, ["message"] = message, ["files"] = files, ["avResult"] = av };
        try { client.SendJsonAsync(HttpMethod.Post, "staging/report", body, CancellationToken.None).GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Warn($"Patch staging: could not report {state} for {patchId}: " + ex.Message); }
    }

    /// <summary>Download, verify, scan and store the files of one package.</summary>
    private static void Process(ServerClient client, WorkItem item)
    {
        var label = item.Title ?? item.PatchId;
        var temp = new List<string>();
        try
        {
            var refs = (item.Files ?? []).Where(f => LinuxStaging.IsPackageUrl(f.Url)).ToList();
            if (refs.Count == 0)
            {
                Report(client, item.PatchId, "failed", "No device reported where to download this package. Retry after the next scan of a device that needs it.");
                return;
            }
            // Devices that report different checksums for the same address: someone changed the file or the index.
            var conflict = refs.GroupBy(f => f.Url).FirstOrDefault(g => g.Select(f => f.Hash).Where(h => h is not null).Distinct().Count() > 1);
            if (conflict is not null)
            {
                Report(client, item.PatchId, "blocked", $"Devices reported different checksums for {LinuxStaging.SafeName(conflict.First().Name ?? conflict.Key)}; not stored. Check the repositories the devices use.");
                return;
            }
            var stored = new List<Dictionary<string, object?>>();
            var scans = new List<string>();
            foreach (var f in refs.GroupBy(x => x.Url).Select(g => g.OrderByDescending(x => x.Hash is not null).First()).Take(40))
            {
                var name = LinuxStaging.SafeName(string.IsNullOrWhiteSpace(f.Name) ? f.Url[(f.Url.LastIndexOf('/') + 1)..] : f.Name);
                var tmp = Path.Combine(Incoming, Guid.NewGuid().ToString("N")[..12] + "-" + name);
                temp.Add(tmp);
                var (sha256, sha512, size) = Fetch(f.Url, tmp);
                Log.Info($"Patch staging: {label}: {name} downloaded ({size / 1024} KB, SHA-256 {sha256}).");
                string signer;
                var expected = LinuxStaging.NormalizeHash(f.Hash);
                if (expected is not null)
                {
                    var actual = expected.StartsWith("sha512:", StringComparison.Ordinal) ? "sha512:" + sha512 : "sha256:" + sha256;
                    if (actual != expected)
                    {
                        Report(client, item.PatchId, "blocked", $"{name} does not match the checksum in the repository's signed index (the devices' apt reported {expected[..19]}…, the download is {actual[..19]}…). Not stored.");
                        return;
                    }
                    signer = $"Repository index checksum ({expected[..6].ToUpperInvariant()}) matches; each device checks it against its own apt index";
                }
                else if (LinuxStaging.FormatOf(name) == "rpm")
                {
                    if (Shell.Exists("rpm"))
                    {
                        var k = Shell.Run("rpm", ["-K", "--nosignature", tmp], TimeSpan.FromMinutes(5));
                        if (!k.Ok || !k.Text.Contains("OK", StringComparison.Ordinal))
                        {
                            Report(client, item.PatchId, "blocked", $"{name} is damaged (rpm digests: {ServiceActions.Last(k.Text)}). Not stored.");
                            return;
                        }
                    }
                    signer = "rpm package; each device checks the vendor's GPG signature (rpm -K) before installing";
                }
                else
                {
                    Report(client, item.PatchId, "blocked", $"No checksum from a signed repository index was reported for {name}. Not stored.");
                    return;
                }
                Report(client, item.PatchId, "scanning", $"Scanning {name} with the antivirus.");
                var (clean, detail) = Scan(tmp, name);
                scans.Add(detail);
                if (!clean)
                {
                    Log.Warn($"Patch staging: {label}: {name} BLOCKED by the antivirus: {detail}");
                    Report(client, item.PatchId, "blocked", $"The antivirus reported {name}: {detail}. Not stored; devices will not install it.", av: detail);
                    return;
                }
                var dest = Path.Combine(Files, sha256);
                if (File.Exists(dest)) File.Delete(tmp); else File.Move(tmp, dest);
                File.SetUnixFileMode(dest, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                stored.Add(new Dictionary<string, object?> { ["name"] = name, ["sha256"] = sha256, ["size"] = size, ["signer"] = signer, ["source"] = f.Url });
            }
            Log.Info($"Patch staging: {label}: stored ({stored.Count} file(s)), checksums verified, antivirus clean.");
            Report(client, item.PatchId, "ready", $"Stored: {stored.Count} package file(s), checksums verified, antivirus scan clean.", stored, string.Join("; ", scans.Distinct()));
        }
        catch (ScanUnavailableException ex) { Report(client, item.PatchId, "failed", ex.Message); }
        catch (Exception ex)
        {
            Log.Warn($"Patch staging: {label}: {ex.Message}");
            Report(client, item.PatchId, "failed", "Download failed: " + ex.Message);
        }
        finally { foreach (var t in temp) try { if (File.Exists(t)) File.Delete(t); } catch (IOException) { } }
    }

    private static (string Sha256, string Sha512, long Size) Fetch(string url, string file)
    {
        var proxy = ServerClient.UsableProxy(AgentState.Load().ProxyUrl, new Uri(url));
        using var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            UseProxy = true,
            Proxy = proxy is null ? HttpClient.DefaultProxy : new WebProxy(proxy),
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromHours(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZentriqAgent/" + AgentVersion.Current + " (patch staging)");
        using var resp = http.Send(new HttpRequestMessage(HttpMethod.Get, url), HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"{url} answered HTTP {(int)resp.StatusCode}.");
        using var s256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var s512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        long size = 0;
        using (var src = resp.Content.ReadAsStream())
        using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
        {
            var buf = new byte[81920];
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                s256.AppendData(buf, 0, n);
                s512.AppendData(buf, 0, n);
                dst.Write(buf, 0, n);
                size += n;
                if (size > 10L * 1024 * 1024 * 1024) throw new InvalidOperationException("The file is larger than 10 GB.");
            }
        }
        if (size == 0) throw new InvalidOperationException($"{url} returned an empty file.");
        return (Convert.ToHexStringLower(s256.GetHashAndReset()), Convert.ToHexStringLower(s512.GetHashAndReset()), size);
    }

    // ---- antivirus ----------------------------------------------------------------------------------------------------

    private sealed class ScanUnavailableException(string message) : Exception(message);

    private static (bool Clean, string Detail) Scan(string file, string name)
    {
        var cfg = _cfg ?? throw new ScanUnavailableException("The staging server role was removed.");
        switch (cfg.AvMode)
        {
            case "command":
            {
                var exe = cfg.AvCommand ?? "";
                if (!File.Exists(exe)) throw new ScanUnavailableException($"The antivirus scanner {exe} was not found on the staging server. Correct it in Patch Management › Staging, then retry.");
                var r = Shell.Run(exe, Scripts.SplitArgs(PatchStaging.ExpandArguments(cfg.AvArguments, file)), TimeSpan.FromMinutes(60));
                if (r.Code == -1) throw new ScanUnavailableException($"The antivirus scanner did not finish within 60 minutes ({name}).");
                var clean = PatchStaging.ParseExitCodes(cfg.AvCleanCodes).Contains(r.Code);
                return (clean, clean ? $"{Path.GetFileName(exe)}: clean (exit code {r.Code})" : $"{Path.GetFileName(exe)} exit code {r.Code}: {ServiceActions.Last(r.Text)}");
            }
            case "folder":
            {
                var folder = cfg.AvFolder ?? "";
                Directory.CreateDirectory(folder);
                var copy = Path.Combine(folder, "zentriq-" + Guid.NewGuid().ToString("N")[..8] + "-" + name);
                var before = HashOf(file);
                File.Copy(file, copy);
                try
                {
                    var until = DateTime.UtcNow.AddSeconds(cfg.AvWaitSeconds);
                    while (DateTime.UtcNow < until)
                    {
                        Thread.Sleep(5000);
                        if (!File.Exists(copy)) return (false, $"removed by the antivirus watching {folder}");
                    }
                    string after;
                    try { after = HashOf(copy); }
                    catch (IOException ex) { return (false, $"the antivirus watching {folder} locked or quarantined it ({ex.Message})"); }
                    catch (UnauthorizedAccessException) { return (false, $"the antivirus watching {folder} blocked access to it"); }
                    return after == before ? (true, $"watched folder {folder}: left unchanged for {cfg.AvWaitSeconds} s") : (false, $"changed by the antivirus watching {folder}");
                }
                finally { try { if (File.Exists(copy)) File.Delete(copy); } catch (Exception) { } }
            }
            case "clamav":
            {
                var exe = Shell.Exists("clamscan") ? "clamscan" : throw new ScanUnavailableException("ClamAV (clamscan) is not installed on the staging server. Install it (apt install clamav / dnf install clamav, then freshclam), or choose another antivirus in Patch Management › Staging.");
                var r = Shell.Run(exe, ["--no-summary", "--stdout", file], TimeSpan.FromMinutes(60));
                if (r.Code == 0) return (true, "ClamAV: no threats" + (_avEngine is { } e ? $" ({e})" : ""));
                if (r.Code == 1) return (false, "ClamAV: " + (LinuxStaging.ClamAvFinding(r.Output) ?? "a threat was found"));
                throw new ScanUnavailableException($"ClamAV could not scan {name} (exit code {r.Code}: {ServiceActions.Last(r.Text)}). Check that its signatures are up to date (freshclam).");
            }
            default:
            {
                if (!Shell.Exists("mdatp")) throw new ScanUnavailableException("Microsoft Defender for Endpoint (mdatp) is not installed on the staging server. Install it, or choose ClamAV or your own antivirus in Patch Management › Staging.");
                var r = Shell.Run("mdatp", ["scan", "custom", "--path", file], TimeSpan.FromMinutes(60));
                var threats = LinuxStaging.MdatpThreatCount(r.Text);
                if (threats is null) throw new ScanUnavailableException($"Microsoft Defender for Endpoint could not scan {name} (exit code {r.Code}: {ServiceActions.Last(r.Text)}).");
                return threats == 0 ? (true, "Microsoft Defender for Endpoint: no threats" + (_avEngine is { } e ? $" ({e})" : "")) : (false, $"Microsoft Defender for Endpoint: {threats} threat(s) detected");
            }
        }
    }

    private static string HashOf(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }

    private static string AvEngine()
    {
        var cfg = _cfg;
        try
        {
            switch (cfg?.AvMode)
            {
                case "command": return File.Exists(cfg.AvCommand) ? cfg.AvCommand! : $"{cfg.AvCommand} (not found)";
                case "folder": return $"Watched folder {cfg.AvFolder} ({cfg.AvWaitSeconds} s)";
                case "clamav":
                    return Shell.Exists("clamscan") ? Shell.Run("clamscan", ["--version"], TimeSpan.FromSeconds(30)).Output.Trim() : "ClamAV (not installed)";
                default:
                    if (!Shell.Exists("mdatp")) return "Microsoft Defender for Endpoint (not installed)";
                    var v = Shell.Run("mdatp", ["version"], TimeSpan.FromSeconds(30)).Output.Trim();
                    var d = Shell.Run("mdatp", ["health", "--field", "definitions_version"], TimeSpan.FromSeconds(30)).Output.Trim().Trim('"');
                    return $"Microsoft Defender for Endpoint {v.Replace("Product version:", "").Trim()}" + (d.Length > 0 ? $", definitions {d}" : "");
            }
        }
        catch (Exception ex) { return "unknown (" + ex.Message + ")"; }
    }

    private static void CleanUp(List<string> keep)
    {
        var wanted = new HashSet<string>(keep.Select(k => k.ToLowerInvariant()));
        var removed = 0;
        try
        {
            foreach (var f in new DirectoryInfo(Files).EnumerateFiles())
                if (!wanted.Contains(f.Name.ToLowerInvariant()) && f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) { f.Delete(); removed++; }
            foreach (var f in new DirectoryInfo(Incoming).EnumerateFiles())
                if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) f.Delete();
        }
        catch (Exception ex) { Log.Warn("Patch staging: clean-up: " + ex.Message); }
        if (removed > 0) Log.Info($"Patch staging: {removed} file(s) no longer needed were deleted.");
    }
}
