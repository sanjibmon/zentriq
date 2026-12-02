using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Zentriq.Inventory;

namespace Zentriq.Agent;

/// <summary>
/// Installs Windows updates from the patch staging server (build 152): each file is downloaded from the staging server
/// (HTTPS, its key pin from the Zentriq server, a download ticket for this device), its SHA-256 must be the one of the
/// file that was scanned and tested, and the update is installed with DISM (several files of one update, such as
/// checkpoint cumulative updates, from one folder so DISM applies them in order).
/// </summary>
internal static class Staged
{
    private static string Root => Path.Combine(AgentPaths.Root, "Patches", "staged");

    public static (List<Dictionary<string, object?>> Results, bool Reboot) Install(JsonElement staging, JsonElement files, List<string> ids, string actionId, CancellationToken ct)
    {
        var results = new List<Dictionary<string, object?>>();
        var reboot = false;
        var url = staging.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()!.TrimEnd('/') : null;
        var pin = staging.TryGetProperty("pin", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        var ticket = staging.TryGetProperty("ticket", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        if (url is null || pin is null || ticket is null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var id in ids) results.Add(Result(id, false, false, "The staging server's address is missing from the deployment."));
            return (results, false);
        }
        var folder = Path.Combine(Root, Safe(actionId));
        AgentUpdater.PrepareFolder(Path.Combine(AgentPaths.Root, "Patches"));
        Directory.CreateDirectory(folder);
        try
        {
            using var http = Client(pin);
            foreach (var id in ids)
            {
                if (ct.IsCancellationRequested) break;
                var dir = Path.Combine(folder, Safe(id));
                Directory.CreateDirectory(dir);
                var list = files.GetProperty(id).EnumerateArray().ToList();
                string? problem = null;
                var paths = new List<string>();
                foreach (var f in list)
                {
                    var name = f.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? PatchStaging.SafeFileName("https://x/" + n.GetString()) : "update.msu";
                    var sha = f.TryGetProperty("sha256", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()!.ToLowerInvariant() : "";
                    if (sha.Length != 64) { problem = "The deployment names no SHA-256 for " + name + "."; break; }
                    var file = Path.Combine(dir, name);
                    try
                    {
                        var got = Download(http, $"{url}/files/{sha}", ticket, file, ct);
                        if (got != sha)
                        {
                            problem = $"{name} from the staging server does not match the file that was scanned and tested (SHA-256 {got.Substring(0, 12)}… instead of {sha.Substring(0, 12)}…); not installed.";
                            Log.Warn("Patch management: " + problem);
                            break;
                        }
                        Log.Info($"Patch management: {name} downloaded from the staging server, SHA-256 verified.");
                        paths.Add(file);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        problem = $"Could not download {name} from the staging server ({url}): {Inner(ex)}";
                        Log.Warn("Patch management: " + problem);
                        break;
                    }
                }
                if (problem is not null) { results.Add(Result(id, false, false, problem)); continue; }
                var target = paths.Count == 1 ? paths[0] : dir;
                var dism = Path.Combine(Environment.SystemDirectory, "dism.exe");
                Log.Info($"Patch management: installing {Path.GetFileName(target)} with DISM.");
                var r = ScriptRunner.Start(dism, $"/Online /Add-Package /PackagePath:\"{target}\" /Quiet /NoRestart", dir, TimeSpan.FromHours(3), Encoding.Default, ct);
                if (r.TimedOut) { results.Add(Result(id, false, false, "DISM did not finish within 3 hours.")); continue; }
                var (ok, rb, notApplicable, message) = PatchStaging.DismOutcome(r.ExitCode);
                if (!ok && !notApplicable) message += " " + Detail(r.Stdout);
                Log.Info($"Patch management: DISM exit code {r.ExitCode}: {message}");
                reboot |= rb;
                results.Add(Result(id, ok, rb, (ok ? "From the staging server: " : "") + message));
            }
        }
        finally { try { Directory.Delete(folder, true); } catch (Exception) { } }
        return (results, reboot);
    }

    private static Dictionary<string, object?> Result(string id, bool ok, bool reboot, string message) =>
        new() { ["id"] = id, ["ok"] = ok, ["reboot"] = reboot, ["message"] = message };

    /// <summary>HTTPS to the staging server: its certificate is accepted when its key pin is the one the Zentriq server sent.</summary>
    private static HttpClient Client(string pin)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null) return false;
                try { return AgentProtocol.SpkiSha256(cert.RawData) == pin; }
                catch (FormatException) { return false; }
            },
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromHours(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZentriqAgent/" + Program.Version);
        return http;
    }

    private static string Download(HttpClient http, string url, string ticket, string file, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Authorization", "Zentriq " + ticket);
        using var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult();
        if (!resp.IsSuccessStatusCode)
        {
            var text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}: {(text.Length > 200 ? text.Substring(0, 200) : text)}");
        }
        using var sha = SHA256.Create();
        using (var src = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
        using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
        {
            var buf = new byte[81920];
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.TransformBlock(buf, 0, n, null, 0);
                dst.Write(buf, 0, n);
            }
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
    }

    private static string Inner(Exception ex)
    {
        var e = ex;
        while (e.InnerException is not null) e = e.InnerException;
        return e == ex ? ex.Message : ex.Message + " (" + e.Message + ")";
    }

    private static string Detail(string output)
    {
        var line = (output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("Error", StringComparison.OrdinalIgnoreCase) || l.IndexOf("0x8", StringComparison.OrdinalIgnoreCase) >= 0) ?? "";
        return line.Length > 300 ? line.Substring(0, 300) : line;
    }

    private static string Safe(string s) => new string(s.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(80).ToArray());
}
