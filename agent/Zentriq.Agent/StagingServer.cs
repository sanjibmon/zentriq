using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Zentriq.Inventory;

namespace Zentriq.Agent;

/// <summary>
/// The patch staging server role (build 152). When the console makes this device the staging server, the agent:
/// <list type="bullet">
/// <item>downloads each Windows update it is given once from Microsoft (the Microsoft Update Catalog, or the address a
/// device's Windows Update Agent reported), over HTTPS;</item>
/// <item>verifies that Microsoft signed it (Authenticode), or that its SHA-1 matches the one the catalog published in its
/// file name;</item>
/// <item>scans it with Microsoft Defender, the customer's command-line scanner or a folder the customer's antivirus
/// watches; any detection blocks the update;</item>
/// <item>stores it by its SHA-256 (SYSTEM and Administrators only) and serves it over HTTPS (its own certificate, pinned
/// by the devices) to devices that present a ticket from the Zentriq server.</item>
/// </list>
/// </summary>
internal static class StagingServer
{
    private const string FriendlyName = "Zentriq Patch Staging";
    private const string FirewallRule = "Zentriq Patch Staging";
    private const string AppId = "{6c1d0f3e-5d2a-4c8e-9b7a-2f5e8d4a1c52}";
    private static readonly object Gate = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static long _revision;
    private static Config? _cfg;
    private static byte[]? _key;
    private static Thread? _thread;
    private static HttpListener? _listener;
    private static int _listenPort;
    private static X509Certificate2? _cert;
    private static string? _error;
    private static DateTime _lastStatus = DateTime.MinValue;
    private static DateTime _lastCleanup = DateTime.MinValue;
    private static string? _avEngine;

    private static string RoleFile => Path.Combine(AgentPaths.Root, "staging-role.txt");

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
    }

    private sealed class WorkItem
    {
        [JsonPropertyName("patchId")] public string PatchId { get; set; } = "";
        [JsonPropertyName("updateId")] public string? UpdateId { get; set; }
        [JsonPropertyName("kb")] public string? Kb { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("urls")] public List<string>? Urls { get; set; }
    }

    private sealed class Work
    {
        [JsonPropertyName("items")] public List<WorkItem>? Items { get; set; }
        [JsonPropertyName("keep")] public List<string>? Keep { get; set; }
    }

    private static string Store => string.IsNullOrWhiteSpace(_cfg?.StorePath)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Zentriq", "PatchStore")
        : _cfg!.StorePath!;
    private static string Files => Path.Combine(Store, "files");
    private static string Incoming => Path.Combine(Store, "incoming");

    /// <summary>Called after each check-in: starts, changes or ends the role.</summary>
    public static void Sync(ServerClient client, StagingInfo? info, CancellationToken ct)
    {
        if (!UninstallProtection.CanManage) return;
        try
        {
            if (info is null)
            {
                if (_cfg is not null || File.Exists(RoleFile)) Stop();
                return;
            }
            if (info.Revision == _revision && _cfg is not null) return;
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
            Directory.CreateDirectory(Store);
            LockFolder(Store);
            Directory.CreateDirectory(Files);
            Directory.CreateDirectory(Incoming);
            if (old is null || old.Port != cfg.Port || _listener is null || !_listener.IsListening)
            {
                StopListener(old?.Port ?? _listenPort, removeBinding: old is not null && old.Port != cfg.Port);
                StartListener(cfg.Port);
            }
            File.WriteAllText(RoleFile, cfg.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Log.Info($"Patch staging: this device is the staging server (port {cfg.Port}, store {Store}, antivirus {cfg.AvMode}).");
            if (_thread is null)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "staging" };
                _thread.Start();
            }
            _lastStatus = DateTime.MinValue;
            Wake.Set();
        }
    }

    /// <summary>The role was removed in the console: stop serving, remove the port binding and the firewall rule (files stay).</summary>
    private static void Stop()
    {
        lock (Gate)
        {
            var port = _cfg?.Port ?? _listenPort;
            if (port == 0 && File.Exists(RoleFile) && int.TryParse(File.ReadAllText(RoleFile).Trim(), out var p)) port = p;
            _cfg = null;
            _key = null;
            _revision = 0;
            StopListener(port, removeBinding: true);
            try { File.Delete(RoleFile); } catch (IOException) { }
            Log.Info("Patch staging: this device is no longer the staging server; the port and firewall rule were removed (stored files stay in " + Store + ").");
        }
    }

    // ---- HTTPS ------------------------------------------------------------------------------------------------------

    private static void StartListener(int port)
    {
        _cert = Certificate();
        Netsh($"http delete sslcert ipport=0.0.0.0:{port}", quiet: true);
        Netsh($"http delete sslcert ipport=[::]:{port}", quiet: true);
        Netsh($"http add sslcert ipport=0.0.0.0:{port} certhash={_cert.Thumbprint} appid={AppId} certstorename=MY");
        Netsh($"http add sslcert ipport=[::]:{port} certhash={_cert.Thumbprint} appid={AppId} certstorename=MY", quiet: true);
        Netsh($"advfirewall firewall delete rule name=\"{FirewallRule}\"", quiet: true);
        Netsh($"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow protocol=TCP localport={port} profile=any description=\"Zentriq Agent: patch staging server\"");
        var l = new HttpListener();
        l.Prefixes.Add($"https://+:{port}/");
        l.Start();
        _listener = l;
        _listenPort = port;
        l.BeginGetContext(OnRequest, l);
        Log.Info($"Patch staging: serving updates on https port {port} (certificate {_cert.Thumbprint}, key pin {AgentProtocol.SpkiSha256(_cert.RawData)}).");
    }

    private static void StopListener(int port, bool removeBinding)
    {
        try { _listener?.Stop(); _listener?.Close(); } catch (Exception) { }
        _listener = null;
        if (removeBinding && port > 0)
        {
            Netsh($"http delete sslcert ipport=0.0.0.0:{port}", quiet: true);
            Netsh($"http delete sslcert ipport=[::]:{port}", quiet: true);
            Netsh($"advfirewall firewall delete rule name=\"{FirewallRule}\"", quiet: true);
        }
    }

    private static void OnRequest(IAsyncResult ar)
    {
        var l = (HttpListener)ar.AsyncState!;
        HttpListenerContext ctx;
        try { ctx = l.EndGetContext(ar); }
        catch (Exception) { return; }   // stopped
        try { l.BeginGetContext(OnRequest, l); } catch (Exception) { }
        ThreadPool.QueueUserWorkItem(_ => Serve(ctx));
    }

    private static void Serve(HttpListenerContext ctx)
    {
        var res = ctx.Response;
        try
        {
            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            if (path == "/health") { Text(res, 200, "ok"); return; }
            if (!path.StartsWith("/files/", StringComparison.Ordinal) || ctx.Request.HttpMethod is not ("GET" or "HEAD")) { Text(res, 404, "Not found."); return; }
            var auth = ctx.Request.Headers["Authorization"] ?? "";
            var ticket = auth.StartsWith("Zentriq ", StringComparison.Ordinal) ? auth.Substring(8).Trim() : null;
            var key = _key;
            if (key is null || !PatchStaging.VerifyTicket(key, ticket, DateTimeOffset.UtcNow, out var asset))
            {
                Log.Warn($"Patch staging: download refused for {ctx.Request.RemoteEndPoint?.Address} (no valid ticket).");
                Text(res, 401, "A ticket from the Zentriq server is required.");
                return;
            }
            var sha = path.Substring(7).ToLowerInvariant();
            if (sha.Length != 64 || !sha.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) { Text(res, 404, "Not found."); return; }
            var file = Path.Combine(Files, sha);
            if (!File.Exists(file)) { Text(res, 404, "Not stored on this staging server."); return; }
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
            res.StatusCode = 200;
            res.ContentType = "application/octet-stream";
            res.ContentLength64 = fs.Length;
            res.AddHeader("X-Content-SHA256", sha);
            if (ctx.Request.HttpMethod == "GET") fs.CopyTo(res.OutputStream, 81920);
            res.OutputStream.Close();
            Log.Info($"Patch staging: {sha.Substring(0, 12)}… sent to {ctx.Request.RemoteEndPoint?.Address} (device {asset}).");
        }
        catch (Exception ex)
        {
            try { res.Abort(); } catch (Exception) { }
            Log.Warn("Patch staging: a download ended early: " + ex.Message);
        }
    }

    private static void Text(HttpListenerResponse res, int status, string text)
    {
        var b = Encoding.UTF8.GetBytes(text);
        res.StatusCode = status;
        res.ContentType = "text/plain; charset=utf-8";
        res.ContentLength64 = b.Length;
        res.OutputStream.Write(b, 0, b.Length);
        res.OutputStream.Close();
    }

    /// <summary>The staging server's certificate (Local Computer › Personal, friendly name "Zentriq Patch Staging"):
    /// created once, self-signed RSA 3072 for 5 years, renewed 30 days before it expires.</summary>
    private static X509Certificate2 Certificate()
    {
        using (var store = new X509Store(StoreName.My, StoreLocation.LocalMachine))
        {
            store.Open(OpenFlags.ReadOnly);
            var found = store.Certificates.Cast<X509Certificate2>()
                .Where(c => c.FriendlyName == FriendlyName && c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(30))
                .OrderByDescending(c => c.NotAfter).FirstOrDefault();
            if (found is not null) return found;
        }
        var (host, fqdn) = Names();
        var names = string.Join(",", new[] { host, fqdn }.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => "'" + n.Replace("'", "") + "'"));
        var script = "$ErrorActionPreference='Stop'; $c = New-SelfSignedCertificate -DnsName " + names + " -CertStoreLocation Cert:\\LocalMachine\\My -FriendlyName '" + FriendlyName +
                     "' -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(5); [Console]::Out.Write($c.Thumbprint)";
        var r = PowerShell(script, TimeSpan.FromMinutes(2));
        var thumb = r.Stdout.Trim();
        using (var store = new X509Store(StoreName.My, StoreLocation.LocalMachine))
        {
            store.Open(OpenFlags.ReadOnly);
            var c = store.Certificates.Find(X509FindType.FindByThumbprint, thumb, false).Cast<X509Certificate2>().FirstOrDefault();
            if (c is null) throw new InvalidOperationException("The staging server certificate could not be created: " + Last(r.Stderr.Length > 0 ? r.Stderr : r.Stdout));
            Log.Info($"Patch staging: certificate created for {names} ({thumb}).");
            return c;
        }
    }

    private static (string Host, string Fqdn) Names()
    {
        var p = IPGlobalProperties.GetIPGlobalProperties();
        var host = p.HostName;
        return (host, string.IsNullOrEmpty(p.DomainName) ? host : host + "." + p.DomainName);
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
                var work = JsonSerializer.Deserialize<Work>(json);
                foreach (var item in work?.Items ?? new List<WorkItem>())
                {
                    if (_cfg is null) break;
                    Process(client, item);
                    _lastStatus = DateTime.MinValue;
                }
                if (work?.Keep is { } keep && DateTime.UtcNow - _lastCleanup > TimeSpan.FromHours(12)) { CleanUp(keep); _lastCleanup = DateTime.UtcNow; }
                if ((work?.Items?.Count ?? 0) > 0) { ReportStatus(client); Wake.Set(); }   // more may be waiting
            }
            catch (ServerException ex) when (ex.Status == HttpStatusCode.NotFound) { }   // role removed; the next check-in ends it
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
            free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Store))!).AvailableFreeSpace;
            foreach (var f in new DirectoryInfo(Files).EnumerateFiles()) { used += f.Length; files++; }
        }
        catch (Exception) { }
        var ok = _listener is { IsListening: true } && _cert is not null && _key is not null && _error is null;
        var message = !ok ? _error ?? (_key is null ? "The download ticket key is missing; save the staging server in the console again." : "Not serving updates yet.")
            : free < 10L * 1024 * 1024 * 1024 ? $"Ready, but only {free / (1024 * 1024 * 1024)} GB free on the store's drive." : "Ready.";
        _avEngine ??= AvEngine();
        var body = new Dictionary<string, object?>
        {
            ["state"] = ok ? "ready" : "error", ["message"] = message, ["pin"] = _cert is null ? null : AgentProtocol.SpkiSha256(_cert.RawData),
            ["hostName"] = Names().Fqdn, ["avEngine"] = _avEngine, ["freeBytes"] = free, ["usedBytes"] = used, ["files"] = files,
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

    /// <summary>Download, verify, scan and store one update.</summary>
    private static void Process(ServerClient client, WorkItem item)
    {
        var label = item.Kb is { Length: > 0 } ? "KB" + item.Kb : item.Title ?? item.PatchId;
        var temp = new List<string>();
        try
        {
            Log.Info($"Patch staging: {label}: looking up the files.");
            var urls = new List<string>();
            if (item.UpdateId is { } uid)
                try { urls.AddRange(CatalogFiles(uid)); }
                catch (Exception ex) { Log.Warn($"Patch staging: {label}: the Microsoft Update Catalog did not answer: {ex.Message}"); }
            if (urls.Count == 0) urls.AddRange((item.Urls ?? new List<string>()).Where(u => Uri.TryCreate(u, UriKind.Absolute, out var x) && PatchStaging.IsMicrosoftDownloadHost(x) && PatchStaging.IsUpdateFile(x.AbsolutePath)));
            if (urls.Count == 0)
            {
                Report(client, item.PatchId, "failed", "Microsoft has no downloadable file for this update (the Microsoft Update Catalog has none, and the devices' Windows Update did not name one). It can still be installed directly from Windows Update.");
                return;
            }
            var stored = new List<Dictionary<string, object?>>();
            var scans = new List<string>();
            foreach (var url in urls.Take(10))
            {
                var name = PatchStaging.SafeFileName(url);
                // Keeps the file's own name (.msu / .cab): signature checks and scanners recognise the type by it.
                var tmp = Path.Combine(Incoming, Guid.NewGuid().ToString("N").Substring(0, 12) + "-" + name);
                temp.Add(tmp);
                var (sha256, sha1, size, from) = Download(url, tmp);
                Log.Info($"Patch staging: {label}: {name} downloaded ({size / 1024} KB, SHA-256 {sha256}).");
                // Verify that it comes from Microsoft.
                var signer = MicrosoftSigner(tmp);
                if (signer is null)
                {
                    var expected = PatchStaging.Sha1FromFileName(name);
                    if (expected is not null && expected == sha1 && from.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) signer = "Microsoft (SHA-1 published by the Microsoft Update Catalog matches)";
                    else
                    {
                        Report(client, item.PatchId, "blocked", $"{name} is not signed by Microsoft and its checksum could not be confirmed. Not stored.", av: null);
                        return;
                    }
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
                stored.Add(new Dictionary<string, object?> { ["name"] = name, ["sha256"] = sha256, ["size"] = size, ["signer"] = signer, ["source"] = from });
            }
            Log.Info($"Patch staging: {label}: stored ({stored.Count} file(s)), signature verified, antivirus clean.");
            Report(client, item.PatchId, "ready", $"Stored: {stored.Count} file(s), signed by Microsoft, antivirus scan clean.", stored, string.Join("; ", scans.Distinct()));
        }
        catch (ScanUnavailableException ex) { Report(client, item.PatchId, "failed", ex.Message); }
        catch (Exception ex)
        {
            Log.Warn($"Patch staging: {label}: {ex.Message}");
            Report(client, item.PatchId, "failed", "Download failed: " + ex.Message);
        }
        finally { foreach (var t in temp) try { if (File.Exists(t)) File.Delete(t); } catch (IOException) { } }
    }

    private static HttpClient Internet(TimeSpan timeout)
    {
        var proxy = ServerClient.UsableProxy(AgentState.Load().ProxyUrl, new Uri("https://www.catalog.update.microsoft.com/"));
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseProxy = true,
            Proxy = proxy is null ? WebRequest.DefaultWebProxy : new WebProxy(proxy) { UseDefaultCredentials = true },
        };
        var http = new HttpClient(handler) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZentriqAgent/" + Program.Version + " (patch staging)");
        return http;
    }

    private static List<string> CatalogFiles(string updateId)
    {
        using var http = Internet(TimeSpan.FromMinutes(2));
        using var content = new StringContent(PatchStaging.CatalogDownloadForm(updateId), Encoding.UTF8, "application/x-www-form-urlencoded");
        using var resp = http.PostAsync(PatchStaging.CatalogDownloadDialog, content).GetAwaiter().GetResult();
        resp.EnsureSuccessStatusCode();
        return PatchStaging.ParseCatalogDownloads(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }

    /// <summary>Downloads over HTTPS (plain HTTP only when HTTPS fails; the file must then carry Microsoft's signature).</summary>
    private static (string Sha256, string Sha1, long Size, string From) Download(string url, string file)
    {
        var https = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url.Substring(7) : url;
        try { return Fetch(https, file); }
        catch (Exception ex) when (https != url)
        {
            Log.Info($"Patch staging: {https} failed over HTTPS ({ex.Message}); trying {url}.");
            return Fetch(url, file);
        }
    }

    private static (string, string, long, string) Fetch(string url, string file)
    {
        using var http = Internet(TimeSpan.FromHours(3));
        using var resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        resp.EnsureSuccessStatusCode();
        using var sha256 = SHA256.Create();
        using var sha1 = SHA1.Create();
        long size = 0;
        using (var src = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
        using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
        {
            var buf = new byte[81920];
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                sha256.TransformBlock(buf, 0, n, null, 0);
                sha1.TransformBlock(buf, 0, n, null, 0);
                dst.Write(buf, 0, n);
                size += n;
                if (size > 20L * 1024 * 1024 * 1024) throw new InvalidOperationException("The file is larger than 20 GB.");
            }
        }
        sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        sha1.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        if (size == 0) throw new InvalidOperationException("Microsoft returned an empty file.");
        return (Hex(sha256.Hash), Hex(sha1.Hash), size, url);
    }

    private static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();

    /// <summary>The signer when the file carries a valid Authenticode signature of Microsoft Corporation; otherwise null.</summary>
    private static string? MicrosoftSigner(string file)
    {
        var script = "$s = Get-AuthenticodeSignature -LiteralPath '" + file.Replace("'", "''") + "'; " +
                     "[Console]::Out.Write(([string]$s.Status) + '|' + $(if ($s.SignerCertificate) { $s.SignerCertificate.Subject } else { '' }))";
        var r = PowerShell(script, TimeSpan.FromMinutes(20));
        var parts = r.Stdout.Trim().Split(new[] { '|' }, 2);
        if (parts.Length == 2 && parts[0] == "Valid" && parts[1].IndexOf("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            var cn = parts[1].Split(',').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("CN=", StringComparison.OrdinalIgnoreCase));
            return cn is null ? "Microsoft Corporation" : cn.Substring(3) + " (Microsoft Corporation)";
        }
        if (parts.Length > 0 && parts[0].Length > 0) Log.Info($"Patch staging: Authenticode of {Path.GetFileName(file)}: {parts[0]} {(parts.Length > 1 ? parts[1] : "")}");
        return null;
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
                var r = ScriptRunner.Start(exe, PatchStaging.ExpandArguments(cfg.AvArguments, file), Path.GetDirectoryName(exe)!, TimeSpan.FromMinutes(60), Encoding.UTF8, CancellationToken.None);
                if (r.TimedOut) throw new ScanUnavailableException($"The antivirus scanner did not finish within 60 minutes ({name}).");
                var clean = PatchStaging.ParseExitCodes(cfg.AvCleanCodes).Contains(r.ExitCode);
                return (clean, clean ? $"{Path.GetFileName(exe)}: clean (exit code {r.ExitCode})" : $"{Path.GetFileName(exe)} exit code {r.ExitCode}: {Last(r.Stdout + "\n" + r.Stderr)}");
            }
            case "folder":
            {
                var folder = cfg.AvFolder ?? "";
                Directory.CreateDirectory(folder);
                var copy = Path.Combine(folder, "zentriq-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-" + name);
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
            default:
            {
                var exe = MpCmdRun() ?? throw new ScanUnavailableException("Microsoft Defender (MpCmdRun.exe) was not found on the staging server. Choose your own antivirus in Patch Management › Staging.");
                var r = ScriptRunner.Start(exe, $"-Scan -ScanType 3 -File \"{file}\" -DisableRemediation", Path.GetDirectoryName(exe)!, TimeSpan.FromMinutes(60), Encoding.Default, CancellationToken.None);
                if (r.TimedOut) throw new ScanUnavailableException($"Microsoft Defender did not finish scanning {name} within 60 minutes.");
                if (r.ExitCode == 0) return (true, "Microsoft Defender: no threats" + (_avEngine is { } e ? $" ({e})" : ""));
                if (r.ExitCode == 2)
                {
                    var threat = (r.Stdout + "\n" + r.Stderr).Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("Threat", StringComparison.OrdinalIgnoreCase)) ?? "a threat was found";
                    return (false, "Microsoft Defender: " + threat);
                }
                throw new ScanUnavailableException($"Microsoft Defender could not scan {name} (exit code {r.ExitCode}: {Last(r.Stdout + "\n" + r.Stderr)}). If another antivirus is active on the staging server, choose it in Patch Management › Staging.");
            }
        }
    }

    private static string HashOf(string file)
    {
        using var sha = SHA256.Create();
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
        return Hex(sha.ComputeHash(fs));
    }

    private static string? MpCmdRun()
    {
        try
        {
            var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\Platform");
            if (Directory.Exists(platform))
            {
                var newest = Directory.GetDirectories(platform).Select(d => Path.Combine(d, "MpCmdRun.exe")).Where(File.Exists)
                    .OrderByDescending(f => FileVersionInfo.GetVersionInfo(f).FileVersion ?? "", StringComparer.Ordinal).FirstOrDefault();
                if (newest is not null) return newest;
            }
        }
        catch (Exception) { }
        var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
        return File.Exists(pf) ? pf : null;
    }

    private static string AvEngine()
    {
        var cfg = _cfg;
        try
        {
            switch (cfg?.AvMode)
            {
                case "command":
                    var exe = cfg.AvCommand ?? "";
                    if (!File.Exists(exe)) return $"{exe} (not found)";
                    var v = FileVersionInfo.GetVersionInfo(exe);
                    return $"{(string.IsNullOrEmpty(v.ProductName) ? Path.GetFileName(exe) : v.ProductName)} {v.ProductVersion}".Trim();
                case "folder":
                    return $"Watched folder {cfg.AvFolder} ({cfg.AvWaitSeconds} s)";
                default:
                    var r = PowerShell("$s = Get-MpComputerStatus; [Console]::Out.Write('Microsoft Defender ' + $s.AMProductVersion + ', signatures ' + $s.AntivirusSignatureVersion + $(if (-not $s.AntivirusEnabled) { ' (antivirus off)' } else { '' }))", TimeSpan.FromMinutes(1));
                    return r.Stdout.Trim().Length > 0 ? r.Stdout.Trim() : "Microsoft Defender (status not available: " + Last(r.Stderr) + ")";
            }
        }
        catch (Exception ex) { return "unknown (" + ex.Message + ")"; }
    }

    // ---- housekeeping -------------------------------------------------------------------------------------------------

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

    private static void LockFolder(string folder)
    {
        var sec = new DirectorySecurity();
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.SetAccessRuleProtection(true, false);
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.SetAccessControl(folder, sec);
    }

    private static void Netsh(string args, bool quiet = false)
    {
        var r = ScriptRunner.Start(Path.Combine(Environment.SystemDirectory, "netsh.exe"), args, Environment.SystemDirectory, TimeSpan.FromMinutes(1), Encoding.Default, CancellationToken.None);
        if (r.ExitCode != 0 && !quiet) throw new InvalidOperationException($"netsh {args.Split(' ')[0]} failed: {Last(r.Stdout + "\n" + r.Stderr)}");
    }

    private static ScriptRunner.Result PowerShell(string script, TimeSpan timeout)
    {
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return ScriptRunner.Start(ps, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded, Environment.SystemDirectory, timeout, Encoding.UTF8, CancellationToken.None);
    }

    private static string Last(string text)
    {
        var lines = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var s = lines.Count == 0 ? "no output" : string.Join(" ", lines.Take(3));
        return s.Length > 400 ? s.Substring(0, 400) : s;
    }
}
