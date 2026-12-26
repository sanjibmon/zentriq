using System.Net;
using Zentriq.Inventory.Ai;

namespace Zentriq.Worker.Agentless;

/// <summary>
/// Identifies AI services that answer on the network (build 176): for the open ports of a device, the identification
/// endpoints of the signature catalogue ("network": true — version or health paths, never model lists) are asked with
/// one read-only GET each. A service is reported only when its answer matches the signature; an open port alone is not.
/// </summary>
public static class AiNetworkProber
{
    public static async Task<(List<AiDetection> Found, bool Probed)> ProbeAsync(IPAddress ip, IReadOnlyCollection<int> openPorts, AiCatalog catalog, TimeSpan timeout, CancellationToken ct)
    {
        var probes = AiDetector.NetworkProbes(catalog, openPorts);
        var found = new List<AiDetection>();
        if (probes.Count == 0) return (found, false);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = timeout, UseCookies = false, UseProxy = false };
        using var http = new HttpClient(handler) { Timeout = timeout + timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Zentriq-Discovery/1.0");
        var host = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
        foreach (var (port, path) in probes.Take(24))
        {
            ct.ThrowIfCancellationRequested();
            string body;
            int status;
            try
            {
                using var resp = await http.GetAsync($"http://{host}:{port}{path}", HttpCompletionOption.ResponseHeadersRead, ct);
                status = (int)resp.StatusCode;
                await using var s = await resp.Content.ReadAsStreamAsync(ct);
                var buf = new byte[8192];
                var n = 0;
                int read;
                while (n < buf.Length && (read = await s.ReadAsync(buf.AsMemory(n), ct)) > 0) n += read;
                body = System.Text.Encoding.UTF8.GetString(buf, 0, n);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException) { continue; }
            foreach (var sig in catalog.Signatures)
                if (AiDetector.FromNetwork(sig, ip.ToString(), port, path, status, body) is { } d)
                {
                    var same = found.FirstOrDefault(f => f.Key == d.Key);
                    if (same is null) found.Add(d);
                    else
                    {
                        same.Evidence.AddRange(d.Evidence.Where(e => same.Evidence.All(x => x.Detail != e.Detail)));
                        same.Version ??= d.Version;
                        foreach (var ep in d.Endpoints) if (!same.Endpoints.Contains(ep)) same.Endpoints.Add(ep);
                    }
                }
        }
        return (found, true);
    }
}
