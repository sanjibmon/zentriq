using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Zentriq.Inventory;

namespace Zentriq.AgentLinux;

internal sealed class EnrollResponse
{
    [JsonPropertyName("agentId")] public string AgentId { get; set; } = "";
    [JsonPropertyName("certificate")] public string Certificate { get; set; } = "";
    [JsonPropertyName("caCertificate")] public string? CaCertificate { get; set; }
    [JsonPropertyName("checkinMinutes")] public int CheckinMinutes { get; set; }
    [JsonPropertyName("inventoryMinutes")] public int InventoryMinutes { get; set; }
    [JsonPropertyName("serverPins")] public List<string>? ServerPins { get; set; }
    [JsonPropertyName("serverUrls")] public List<string>? ServerUrls { get; set; }
    [JsonPropertyName("uninstallProtection")] public bool UninstallProtection { get; set; }
    [JsonPropertyName("uninstallKey")] public string? UninstallKey { get; set; }
}

/// <summary>Answer to /enroll/hello: the server's key pins and its proof that it knows the enrollment code.</summary>
internal sealed class HelloResponse
{
    [JsonPropertyName("pins")] public List<string>? Pins { get; set; }
    [JsonPropertyName("proof")] public string Proof { get; set; } = "";
    [JsonPropertyName("serverUrls")] public List<string>? ServerUrls { get; set; }
}

internal sealed class CheckinResponse
{
    [JsonPropertyName("checkinMinutes")] public int CheckinMinutes { get; set; }
    [JsonPropertyName("inventoryMinutes")] public int InventoryMinutes { get; set; }
    [JsonPropertyName("serverUrls")] public List<string>? ServerUrls { get; set; }
    [JsonPropertyName("uninstallProtection")] public bool UninstallProtection { get; set; }
    [JsonPropertyName("uninstallKey")] public string? UninstallKey { get; set; }
    [JsonPropertyName("inventoryDue")] public bool InventoryDue { get; set; }
    [JsonPropertyName("renewCertificate")] public bool RenewCertificate { get; set; }
    [JsonPropertyName("serverPins")] public List<string>? ServerPins { get; set; }
    [JsonPropertyName("actions")] public List<AgentAction>? Actions { get; set; }
    [JsonPropertyName("uninstallCode")] public UninstallCodeInfo? UninstallCode { get; set; }
    [JsonPropertyName("appControl")] public AppControlInfo? AppControl { get; set; }
    [JsonPropertyName("metering")] public bool? Metering { get; set; }
    /// <summary>Account and key detection rules: the current revision (build 147).</summary>
    [JsonPropertyName("detection")] public DetectionInfo? Detection { get; set; }
    /// <summary>Patch staging: this device is a staging server; its configuration revision (build 160 on Linux).</summary>
    [JsonPropertyName("staging")] public StagingInfo? Staging { get; set; }
    /// <summary>A Linux staging server is set up: scans list the package files of each upgrade (build 160).</summary>
    [JsonPropertyName("stagingScan")] public bool? StagingScan { get; set; }
}

internal sealed class StagingInfo
{
    [JsonPropertyName("revision")] public long Revision { get; set; }
}

internal sealed class AppControlInfo
{
    [JsonPropertyName("revision")] public long Revision { get; set; }
}

/// <summary>The uninstall code for all agents: its hash and expiry (the code itself never reaches the agents).</summary>
internal sealed class UninstallCodeInfo
{
    [JsonPropertyName("hash")] public string Hash { get; set; } = "";
    [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class PresenceResponse
{
    [JsonPropertyName("wake")] public bool Wake { get; set; }
    [JsonPropertyName("uninstallProtection")] public bool? UninstallProtection { get; set; }
    [JsonPropertyName("uninstallCode")] public UninstallCodeInfo? UninstallCode { get; set; }
}

/// <summary>A device action requested by an administrator in the console (service start/stop/restart).</summary>
internal sealed class AgentAction
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("target")] public string Target { get; set; } = "";
    [JsonPropertyName("operation")] public string Operation { get; set; } = "";
    [JsonPropertyName("argument")] public string? Argument { get; set; }
}

internal sealed class RenewResponse
{
    [JsonPropertyName("certificate")] public string Certificate { get; set; } = "";
}

/// <summary>An HTTP error from the server with its problem title (no secrets).</summary>
internal sealed class ServerException : Exception
{
    public HttpStatusCode Status { get; }
    public ServerException(HttpStatusCode status, string message) : base(message) { Status = status; }
}

/// <summary>
/// HTTPS client for the agent port. The server certificate is accepted when it chains to a trusted root with a
/// matching name, or when its public key matches a pin delivered in the enrollment code / check-in.
/// </summary>
internal sealed class ServerClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    /// <summary>The key pin of the certificate the server presented (set by the first TLS handshake).</summary>
    public string? ObservedPin { get; private set; }

    public string BaseUrl => _base.GetLeftPart(UriPartial.Authority);

    /// <param name="trustAnyForHello">Only for <see cref="HelloAsync"/>: accept any certificate and record its pin; the
    /// caller then checks that the server proved the enrollment code for exactly that pin.</param>
    /// <param name="timeout">Request timeout (short for connectivity checks, long for inventory uploads).</param>
    public ServerClient(string serverUrl, IReadOnlyCollection<string> pins, X509Certificate2? clientCertificate, string? proxyUrl,
        bool trustAnyForHello = false, TimeSpan? timeout = null)
    {
        _base = new Uri(serverUrl.TrimEnd('/') + "/");
        proxyUrl = UsableProxy(proxyUrl, _base);
        var handler = new HttpClientHandler
        {
            ClientCertificateOptions = ClientCertificateOption.Manual,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
            AutomaticDecompression = DecompressionMethods.GZip,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            {
                if (cert is not null) try { ObservedPin = AgentProtocol.SpkiSha256(cert.RawData); } catch (FormatException) { }
                return trustAnyForHello ? cert is not null : Validate(cert, errors, pins);
            },
            UseProxy = !string.IsNullOrEmpty(proxyUrl),
            Proxy = string.IsNullOrEmpty(proxyUrl) ? null : new WebProxy(proxyUrl),
        };
        if (clientCertificate is not null) handler.ClientCertificates.Add(clientCertificate);
        _http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ZentriqAgent", AgentVersion.Current));
    }

    /// <summary>A forward proxy http://host:port (the Zentriq server itself entered by mistake is ignored with a warning).</summary>
    internal static string? UsableProxy(string? proxyUrl, Uri server)
    {
        if (string.IsNullOrWhiteSpace(proxyUrl)) return null;
        var p = proxyUrl!.Trim();
        if (!p.Contains("://")) p = "http://" + p;
        if (!Uri.TryCreate(p, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
        {
            Log.Warn($"Ignoring proxy '{proxyUrl}': use http://host:port. Connecting directly.");
            return null;
        }
        if (string.Equals(u.Host, server.Host, StringComparison.OrdinalIgnoreCase))
        {
            Log.Warn($"Ignoring proxy '{proxyUrl}': it is the Zentriq server itself, not a proxy. Connecting directly.");
            return null;
        }
        return u.GetLeftPart(UriPartial.Authority);
    }

    private static bool Validate(X509Certificate2? cert, SslPolicyErrors errors, IReadOnlyCollection<string> pins)
    {
        if (cert is null) return false;
        if (errors == SslPolicyErrors.None) return true;
        try
        {
            var spki = AgentProtocol.SpkiSha256(cert.RawData);
            if (pins.Contains(spki)) return true;
            Log.Warn($"Server certificate rejected ({errors}); its key pin {spki} is not one of the {pins.Count} pinned key(s).");
        }
        catch (FormatException ex) { Log.Warn("Server certificate could not be parsed: " + ex.Message); }
        return false;
    }

    public Task<EnrollResponse> EnrollAsync(string token, string csr, string hostname, string osName, string? smbiosUuid, int? checkinMinutes, int? inventoryMinutes, CancellationToken ct) =>
        PostJsonAsync<EnrollResponse>("api/agent/v1/enroll", new Dictionary<string, object?>
        {
            ["token"] = token, ["csr"] = csr, ["hostname"] = hostname, ["osName"] = osName, ["agentVersion"] = AgentVersion.Current, ["smbiosUuid"] = smbiosUuid, ["platform"] = Platform.Id,
            ["checkinMinutes"] = checkinMinutes, ["inventoryMinutes"] = inventoryMinutes,
        }, ct);

    public Task<HelloResponse> HelloAsync(string codeId, string nonce, CancellationToken ct) =>
        PostJsonAsync<HelloResponse>("api/agent/v1/enroll/hello", new Dictionary<string, object?> { ["codeId"] = codeId, ["nonce"] = nonce }, ct);

    public Task<CheckinResponse> CheckinAsync(string hostname, string osName, string? lastError, DateTime? offlineSince, bool? uninstallProtected, CancellationToken ct,
        List<Dictionary<string, object?>>? events = null) =>
        PostJsonAsync<CheckinResponse>("api/agent/v1/checkin", new Dictionary<string, object?>
        {
            ["agentVersion"] = AgentVersion.Current, ["hostname"] = hostname, ["osName"] = osName, ["lastError"] = lastError, ["platform"] = Platform.Id,
            ["capabilities"] = Os.Mac ? Os.MacCapabilities : LinuxCapabilities(),
            ["offlineSince"] = offlineSince?.ToString("o"), ["uninstallProtected"] = uninstallProtected,
            ["events"] = events is { Count: > 0 } ? events : null,
            ["tamperProtection"] = Protection.Reported(),
            ["appControl"] = Os.Mac ? null : AppControlAgent.Report(),
            ["runningActions"] = LongActions.Running(),
            ["health"] = Zentriq.Inventory.AgentHealthTracker.Report(Paths.QueuedInventory, Paths.Data),
        }, ct);

    private static string[] LinuxCapabilities()
    {
        var caps = new List<string> { "service-control", "software-uninstall", "self-update", "remote-support", "schedule", "uninstall-protection", "presence", "tamper-protection", "linux", "app-control", "software-deploy", "patch-management", "scripts", "health" };
        // Patch staging (build 160): apt and dnf / yum devices (zypper cannot name the files of an upgrade).
        if (StagedLinux.Format is not null) caps.Add("patch-staging");
        return caps.ToArray();
    }

    /// <summary>A JSON request on the agent port (patch staging); returns the response body.</summary>
    public async Task<string> SendJsonAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, new Uri(_base, "api/agent/v1/" + path));
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The account and key detection rules (build 147).</summary>
    public async Task<string> GetDetectionPolicyAsync(CancellationToken ct)
    {
        using var resp = await _http.GetAsync(new Uri(_base, "api/agent/v1/detection-rules"), ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public async Task<string> GetAppControlPolicyAsync(CancellationToken ct)
    {
        using var resp = await _http.GetAsync(new Uri(_base, "api/agent/v1/app-control/policy"), ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public async Task PostAppControlEventsAsync(List<Dictionary<string, object?>> events, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, object?> { ["events"] = events }), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(_base, "api/agent/v1/app-control/events"), content, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
    }

    public async Task PostAppControlRequestAsync(Dictionary<string, object?> request, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(_base, "api/agent/v1/app-control/requests"), content, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
    }

    public async Task DownloadDeploymentAsync(string packageId, string file, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(new Uri(_base, "api/agent/v1/deploy/" + Uri.EscapeDataString(packageId)), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
        using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        await src.CopyToAsync(dst, 81920, ct).ConfigureAwait(false);
    }

    /// <summary>The live connection (held open by the server for about 25 seconds; see <see cref="Presence"/>).</summary>
    public Task<PresenceResponse> PresenceAsync(string? uninstallCodeHash, CancellationToken ct) =>
        PostJsonAsync<PresenceResponse>("api/agent/v1/presence", uninstallCodeHash is null ? new Dictionary<string, object?>() : new Dictionary<string, object?> { ["uninstallCodeHash"] = uninstallCodeHash }, ct);

    /// <summary>The agent is stopping: the server shows it offline at once.</summary>
    public async Task LeaveAsync()
    {
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(_base, "api/agent/v1/presence/leave"), content).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
    }

    /// <summary>The result of a scan for missing updates (and of an installation).</summary>
    public async Task PostPatchesAsync(Dictionary<string, object?> report, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(report), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(_base, "api/agent/v1/patches"), content, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
    }

    /// <summary>The output and exit code of a script this device ran.</summary>
    public async Task PostOutputAsync(string actionId, Dictionary<string, object?> output, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(output), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(_base, "api/agent/v1/actions/" + Uri.EscapeDataString(actionId) + "/output"), content, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
    }

    public async Task ReportActionAsync(string actionId, bool ok, string? state, string message, CancellationToken ct)
    {
        var body = new Dictionary<string, object?> { ["ok"] = ok, ["state"] = state, ["message"] = message };
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(_base, "api/agent/v1/actions/" + Uri.EscapeDataString(actionId) + "/result"), content, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
    }

    /// <summary>Downloads the agent package served by this server (agent port, client certificate).</summary>
    public async Task DownloadPackageAsync(string file, string format, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(new Uri(_base, $"api/agent/v1/package?platform={Platform.Id}&format={format}"), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
        using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var dst = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await src.CopyToAsync(dst, 81920, ct).ConfigureAwait(false);
    }

    /// <summary>Downloads the Zentriq Remote Support agent installer for this server (agent port, client certificate).</summary>
    public async Task DownloadRemoteAgentAsync(string file, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(new Uri(_base, $"api/agent/v1/remote-agent?platform={Platform.Id}"), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
        using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var dst = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await src.CopyToAsync(dst, 81920, ct).ConfigureAwait(false);
    }

    public Task<RenewResponse> RenewAsync(string csr, CancellationToken ct) =>
        PostJsonAsync<RenewResponse>("api/agent/v1/renew", new Dictionary<string, object?> { ["csr"] = csr }, ct);

    public async Task UploadInventoryAsync(byte[] gzipJson, CancellationToken ct)
    {
        using var content = new ByteArrayContent(gzipJson);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        using var resp = await _http.PostAsync(new Uri(_base, "api/agent/v1/inventory"), content, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
    }

    private async Task<T> PostJsonAsync<T>(string path, object body, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(_base, path), content, ct).ConfigureAwait(false);
        await EnsureAsync(resp).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(json) ?? throw new ServerException(resp.StatusCode, "Empty response from server.");
    }

    private static async Task EnsureAsync(HttpResponseMessage resp)
    {
        if (resp.IsSuccessStatusCode) return;
        string title = resp.ReasonPhrase ?? "error";
        try
        {
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String) title = t.GetString() ?? title;
        }
        catch (JsonException) { }
        throw new ServerException(resp.StatusCode, $"Server returned {(int)resp.StatusCode}: {title}");
    }

    public static byte[] Compress(InventoryDocument doc)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            JsonSerializer.Serialize(gz, doc);
        return ms.ToArray();
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>linux-x64 or linux-arm64 (the agent package to use for updates and remote support).</summary>
internal static class Platform
{
    public static string Id => (Os.Mac ? "macos-" : "linux-") + (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64");
}

internal sealed class DetectionInfo
{
    [JsonPropertyName("revision")] public long Revision { get; set; }
}
