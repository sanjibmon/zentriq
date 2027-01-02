using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory;

/// <summary>
/// Patch staging (build 152), shared by the server, the Zentriq Agent on the staging server and the agents that install
/// from it: download tickets, the Microsoft Update Catalog, antivirus commands and DISM results.
/// </summary>
public static class PatchStaging
{
    /// <summary>The port the staging server serves patches on (HTTPS).</summary>
    public const int DefaultPort = 8445;

    // ---- download tickets -------------------------------------------------------------------------------------------
    // Devices may download from the staging server only with a ticket the Zentriq server issued for them: the device id
    // and an expiry, signed with a key the server shares with the staging server (HMAC-SHA256). The files themselves are
    // checked by their SHA-256, which the device receives from the Zentriq server over its own authenticated channel.

    private static readonly byte[] TicketLabel = Encoding.ASCII.GetBytes("zentriq-staging-ticket|");

    public static string CreateTicket(byte[] key, Guid assetId, DateTimeOffset expires)
    {
        var payload = new byte[24];
        Array.Copy(assetId.ToByteArray(), payload, 16);
        var t = expires.ToUnixTimeSeconds();
        for (var i = 0; i < 8; i++) payload[16 + i] = (byte)(t >> (56 - 8 * i));
        return B64(payload) + "." + B64(Mac(key, payload));
    }

    /// <summary>True when the ticket was signed with <paramref name="key"/> and has not expired.</summary>
    public static bool VerifyTicket(byte[] key, string? ticket, DateTimeOffset now, out Guid assetId)
    {
        assetId = Guid.Empty;
        if (string.IsNullOrEmpty(ticket) || ticket!.Length > 200) return false;
        var dot = ticket.IndexOf('.');
        if (dot <= 0) return false;
        byte[] payload, mac;
        try { payload = UnB64(ticket.Substring(0, dot)); mac = UnB64(ticket.Substring(dot + 1)); }
        catch (FormatException) { return false; }
        if (payload.Length != 24 || !SameBytes(mac, Mac(key, payload))) return false;
        long t = 0;
        for (var i = 0; i < 8; i++) t = (t << 8) | payload[16 + i];
        if (DateTimeOffset.FromUnixTimeSeconds(t) < now) return false;
        var g = new byte[16];
        Array.Copy(payload, g, 16);
        assetId = new Guid(g);
        return true;
    }

    private static byte[] Mac(byte[] key, byte[] payload)
    {
        using var h = new HMACSHA256(key);
        var data = new byte[TicketLabel.Length + payload.Length];
        Array.Copy(TicketLabel, data, TicketLabel.Length);
        Array.Copy(payload, 0, data, TicketLabel.Length, payload.Length);
        return h.ComputeHash(data);
    }

    public static bool SameBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] UnB64(string s)
    {
        var t = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(t + new string('=', (4 - t.Length % 4) % 4));
    }

    // ---- Microsoft Update Catalog -----------------------------------------------------------------------------------

    public const string CatalogDownloadDialog = "https://www.catalog.update.microsoft.com/DownloadDialog.aspx";

    /// <summary>The form the catalog's download dialog expects for one update id.</summary>
    public static string CatalogDownloadForm(string updateId)
    {
        var id = updateId.Trim().ToLowerInvariant();
        var json = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + id + "\",\"updateID\":\"" + id + "\"}]";
        return "updateIDs=" + Uri.EscapeDataString(json) + "&updateIDsBlockedForImport=&wsusApiPresent=&contentImport=&sku=&serverName=&ssl=&portNumber=&version=";
    }

    private static readonly Regex CatalogFile = new(@"downloadInformation\[\d+\]\.files\[\d+\]\.url\s*=\s*'([^']+)'", RegexOptions.Compiled);

    /// <summary>The download addresses in the catalog's answer (https, Microsoft hosts only).</summary>
    public static List<string> ParseCatalogDownloads(string html)
    {
        var list = new List<string>();
        foreach (Match m in CatalogFile.Matches(html ?? ""))
        {
            var url = m.Groups[1].Value.Trim();
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url.Substring(7);
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && IsMicrosoftDownloadHost(u) && IsUpdateFile(u.AbsolutePath) && !list.Contains(u.AbsoluteUri, StringComparer.OrdinalIgnoreCase))
                list.Add(u.AbsoluteUri);
        }
        return list;
    }

    /// <summary>Microsoft's update download hosts (Windows Update, the catalog, the Microsoft download centre).</summary>
    public static bool IsMicrosoftDownloadHost(Uri u)
    {
        var h = u.Host.ToLowerInvariant();
        return h == "windowsupdate.com" || h.EndsWith(".windowsupdate.com", StringComparison.Ordinal)
            || h.EndsWith(".delivery.mp.microsoft.com", StringComparison.Ordinal) || h == "download.microsoft.com"
            || h.EndsWith(".download.microsoft.com", StringComparison.Ordinal) || h == "catalog.update.microsoft.com"
            || h.EndsWith(".catalog.update.microsoft.com", StringComparison.Ordinal);
    }

    /// <summary>The update package types staging handles: .msu and .cab (installed with DISM).</summary>
    public static bool IsUpdateFile(string path)
    {
        var p = path.ToLowerInvariant();
        return p.EndsWith(".msu", StringComparison.Ordinal) || p.EndsWith(".cab", StringComparison.Ordinal);
    }

    private static readonly Regex Sha1Name = new(@"_([0-9a-fA-F]{40})\.(msu|cab)$", RegexOptions.Compiled);

    /// <summary>The SHA-1 the catalog puts in a file's name (…-x64_0123…cdef.msu), or null.</summary>
    public static string? Sha1FromFileName(string name)
    {
        var m = Sha1Name.Match(name ?? "");
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>A file name that is safe to create (the last segment of the address).</summary>
    public static string SafeFileName(string url)
    {
        var name = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Segments.LastOrDefault() ?? "update" : "update";
        name = Uri.UnescapeDataString(name);
        var clean = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray()).Trim('.');
        if (clean.Length == 0) clean = "update";
        return clean.Length > 120 ? clean.Substring(clean.Length - 120) : clean;
    }

    /// <summary>A Windows update id (GUID) in lower case, or null.</summary>
    public static string? UpdateGuid(string? id) =>
        Guid.TryParse((id ?? "").Trim(), out var g) ? g.ToString("D") : null;

    // ---- antivirus ------------------------------------------------------------------------------------------------

    /// <summary>The scanner's arguments for one file: {file} is replaced by the quoted path (appended when missing).</summary>
    public static string ExpandArguments(string? template, string file)
    {
        var quoted = "\"" + file.Replace("\"", "") + "\"";
        var t = (template ?? "").Trim();
        return t.IndexOf("{file}", StringComparison.OrdinalIgnoreCase) >= 0
            ? Regex.Replace(t, @"\{file\}", quoted.Replace("$", "$$"), RegexOptions.IgnoreCase)
            : (t.Length == 0 ? quoted : t + " " + quoted);
    }

    /// <summary>Exit codes that mean "clean" ("0", "0,1"); invalid entries are ignored, default 0.</summary>
    public static HashSet<int> ParseExitCodes(string? text)
    {
        var set = new HashSet<int>();
        foreach (var part in (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(part.Trim(), out var n)) set.Add(n);
        if (set.Count == 0) set.Add(0);
        return set;
    }

    // ---- DISM -----------------------------------------------------------------------------------------------------

    /// <summary>What a DISM /Add-Package exit code means.</summary>
    public static (bool Ok, bool Reboot, bool NotApplicable, string Message) DismOutcome(int exitCode) => unchecked((uint)exitCode) switch
    {
        0 => (true, false, false, "Installed."),
        3010 => (true, true, false, "Installed; the device needs a restart to finish."),
        1641 => (true, true, false, "Installed; a restart was started."),
        0x800F081E => (false, false, true, "Not applicable to this device (0x800F081E)."),
        0x800F0823 => (false, false, false, "A newer servicing stack update must be installed first (0x800F0823)."),
        0x800F0922 => (false, false, false, "The installation failed while Windows applied it (0x800F0922)."),
        0x800F0831 => (false, false, false, "A prerequisite update is missing (0x800F0831)."),
        0x80070002 => (false, false, false, "The update file was not found (0x80070002)."),
        0x80070005 => (false, false, false, "Access denied (0x80070005)."),
        _ => (false, false, false, $"DISM failed (0x{unchecked((uint)exitCode):X8})."),
    };

    // ---- .msu files -----------------------------------------------------------------------------------------------
    // Measured on Windows Server 2022 and 2025, 2027-01-02 (tests/patch-staging): DISM of 2022 refuses every .msu file on a
    // running system; DISM of 2025 answers 0 for an .msu file that does not fit. wusa.exe tells the cases apart on both.

    /// <summary>Whether DISM can install this file on a running Windows: .cab always, .msu from build 26100.</summary>
    public static bool DismInstalls(int build, string file) => !IsMsu(file) || build >= 26100;

    public static bool IsMsu(string file) => file.EndsWith(".msu", StringComparison.OrdinalIgnoreCase);

    /// <summary>What an exit code of the Windows Update Standalone Installer (wusa.exe) means.</summary>
    public static (bool Ok, bool Reboot, bool NotApplicable, string Message) WusaOutcome(int exitCode) => unchecked((uint)exitCode) switch
    {
        0 => (true, false, false, "Installed."),
        3010 or 0x00240005 => (true, true, false, "Installed; the device needs a restart to finish."),
        1641 => (true, true, false, "Installed; a restart was started."),
        0x00240006 => (true, false, false, "Already installed."),
        0x80240017 => (false, false, true, "Not applicable to this device (0x80240017); nothing was installed."),
        0x80070422 => (false, false, false, "The Windows Update service is disabled on this device (0x80070422)."),
        _ => (false, false, false, $"The Windows Update Standalone Installer failed (0x{unchecked((uint)exitCode):X8})."),
    };

    private static readonly Regex KbInName = new(@"kb(\d{6,8})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static int Kb(string file)
    {
        var m = KbInName.Match(file ?? "");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    /// <summary>Older KB first: a checkpoint comes before the cumulative update that needs it.</summary>
    public static List<string> InstallOrder(IEnumerable<string> files) => files.OrderBy(f => Kb(System.IO.Path.GetFileName(f))).ToList();

    /// <summary>
    /// The result of an update from the results of its files. An error fails it. Files for different .NET Framework versions
    /// ("-ndp48", "-ndp481"): one that fits is enough. Otherwise a sequence of checkpoints and the update itself: the newest decides.
    /// </summary>
    public static (bool Ok, bool Reboot, bool NotApplicable, string Message) Decide(IReadOnlyList<(string File, (bool Ok, bool Reboot, bool NotApplicable, string Message) Outcome)> files)
    {
        var reboot = files.Any(f => f.Outcome.Reboot);
        foreach (var f in files)
            if (!f.Outcome.Ok && !f.Outcome.NotApplicable) return (false, reboot, false, files.Count == 1 ? f.Outcome.Message : f.File + ": " + f.Outcome.Message);
        var variants = files.Any(f => f.File.IndexOf("-ndp", StringComparison.OrdinalIgnoreCase) >= 0);
        var decides = variants && files.Any(f => f.Outcome.Ok)
            ? files.Where(f => f.Outcome.Ok).OrderByDescending(f => f.Outcome.Reboot).ThenBy(f => f.Outcome.Message == "Already installed.").First()
            : files.OrderBy(f => Kb(f.File)).Last();
        var o = decides.Outcome;
        return (o.Ok, reboot, o.NotApplicable, o.Ok && reboot && !o.Reboot ? "Installed; the device needs a restart to finish." : o.Message);
    }
}
