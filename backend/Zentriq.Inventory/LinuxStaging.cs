using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory;

/// <summary>A package file a Linux device's package manager would download for an upgrade (build 158).</summary>
public sealed class LinuxPackageFile
{
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    public long? Size { get; set; }
    /// <summary>The checksum from the repository's signed index: "sha256:…" or "sha512:…" (apt); null for rpm, which is signed itself.</summary>
    public string? Hash { get; set; }
}

/// <summary>
/// Patch staging for Linux (build 158), shared by the server, the Linux staging server and the Linux agents that install
/// from it: what apt and dnf say about the files of an upgrade, what the devices check before installing a stored file
/// (apt: the checksum in their own signed index; rpm: the vendor's GPG signature) and what the antivirus says.
/// </summary>
public static class LinuxStaging
{
    private static readonly Regex PrintUri = new(@"^'([^']+)'\s+(\S+)\s+(\d+)(?:\s+(\S+))?\s*$", RegexOptions.Compiled);
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
    private static readonly Regex Hex128 = new("^[0-9a-f]{128}$", RegexOptions.Compiled);

    /// <summary>
    /// <c>apt-get install --only-upgrade --print-uris -qq …</c>:
    /// <c>'http://archive.ubuntu.com/ubuntu/pool/main/o/openssl/libssl3_3.0.2-0ubuntu1.15_amd64.deb' libssl3_3.0.2-0ubuntu1.15_amd64.deb 1905736 SHA256:…</c>
    /// (the checksum apt took from the signed index; MD5-only lines are left out). apt leaves the checksum out for a
    /// repository without a signed Release file ([trusted=yes]); <paramref name="indexHash"/> (file name → checksum from
    /// the device's apt index, as "sha256:…") fills it then, and lines it cannot fill are left out too.
    /// </summary>
    public static List<LinuxPackageFile> ParseAptPrintUris(string output, Func<string, string?>? indexHash = null)
    {
        var list = new List<LinuxPackageFile>();
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var m = PrintUri.Match(raw.Trim());
            if (!m.Success) continue;
            var url = m.Groups[1].Value;
            var name = m.Groups[2].Value;
            if (!IsPackageUrl(url) || !name.EndsWith(".deb", StringComparison.Ordinal)) continue;
            var hash = m.Groups[4].Success ? NormalizeHash(m.Groups[4].Value)
                     : indexHash is null ? null : NormalizeHash(indexHash(name));
            if (hash is null) continue;
            if (list.Any(f => f.Url == url)) continue;
            list.Add(new LinuxPackageFile { Url = url, Name = SafeName(name), Size = long.TryParse(m.Groups[3].Value, out var n) ? n : (long?)null, Hash = hash });
        }
        return list;
    }

    /// <summary><c>dnf repoquery --location …</c> / <c>repoquery --location …</c>: one address per line (.rpm only).</summary>
    public static List<LinuxPackageFile> ParseRpmLocations(string output)
    {
        var list = new List<LinuxPackageFile>();
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var url = raw.Trim();
            if (!IsPackageUrl(url) || !url.EndsWith(".rpm", StringComparison.Ordinal) || list.Any(f => f.Url == url)) continue;
            list.Add(new LinuxPackageFile { Url = url, Name = SafeName(LastSegment(url)) });
        }
        return list;
    }

    /// <summary>"SHA256:ABC…" / "sha512:…" → "sha256:abc…" (null: not a SHA-256 or SHA-512 checksum).</summary>
    public static string? NormalizeHash(string? text)
    {
        var t = (text ?? "").Trim();
        var colon = t.IndexOf(':');
        if (colon <= 0) return null;
        var algo = t.Substring(0, colon).ToLowerInvariant();
        var hex = t.Substring(colon + 1).ToLowerInvariant();
        return algo == "sha256" && Hex64.IsMatch(hex) ? "sha256:" + hex
             : algo == "sha512" && Hex128.IsMatch(hex) ? "sha512:" + hex : null;
    }

    /// <summary>An http(s) address of a .deb or .rpm file (repositories are often plain HTTP: the checksum or signature protects the file).</summary>
    public static bool IsPackageUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || url!.Length > 1000) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || !string.IsNullOrEmpty(u.UserInfo)) return false;
        var p = u.AbsolutePath;
        return p.EndsWith(".deb", StringComparison.Ordinal) || p.EndsWith(".rpm", StringComparison.Ordinal);
    }

    private static string LastSegment(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? Uri.UnescapeDataString(u.Segments.LastOrDefault() ?? "package") : "package";

    /// <summary>A file name that is safe to create (letters, digits, . _ - + ~ and the %3a apt uses for epochs).</summary>
    public static string SafeName(string name)
    {
        var clean = new string((name ?? "").Where(c => (c < 128 && char.IsLetterOrDigit(c)) || c == '.' || c == '-' || c == '_' || c == '+' || c == '~' || c == '%').ToArray()).Trim('.');
        if (clean.Length == 0) clean = "package";
        return clean.Length > 200 ? clean.Substring(clean.Length - 200) : clean;
    }

    /// <summary>deb or rpm (null: neither).</summary>
    public static string? FormatOf(string name) =>
        name.EndsWith(".deb", StringComparison.Ordinal) ? "deb" : name.EndsWith(".rpm", StringComparison.Ordinal) ? "rpm" : null;

    /// <summary>The architecture in a package file name: <c>libssl3_3.0.2-0ubuntu1.15_amd64.deb</c> → amd64, <c>openssl-3.0.7-27.el9.x86_64.rpm</c> → x86_64.</summary>
    public static string? ArchOf(string name)
    {
        if (name.EndsWith(".deb", StringComparison.Ordinal))
        {
            var s = name.Substring(0, name.Length - 4);
            var i = s.LastIndexOf('_');
            return i > 0 ? s.Substring(i + 1) : null;
        }
        if (name.EndsWith(".rpm", StringComparison.Ordinal))
        {
            var s = name.Substring(0, name.Length - 4);
            var i = s.LastIndexOf('.');
            return i > 0 ? s.Substring(i + 1) : null;
        }
        return null;
    }

    /// <summary>The package name and version in a .deb file name (<c>name_version_arch.deb</c>; %3a is the epoch's colon).</summary>
    public static (string Name, string Version)? DebNameVersion(string fileName)
    {
        if (!fileName.EndsWith(".deb", StringComparison.Ordinal)) return null;
        var parts = fileName.Substring(0, fileName.Length - 4).Split('_');
        return parts.Length == 3 && parts[0].Length > 0 && parts[1].Length > 0 ? (parts[0], Uri.UnescapeDataString(parts[1])) : null;
    }

    /// <summary>Whether a package file is for this device: its format and an architecture the device runs (or all / noarch).</summary>
    public static bool Fits(string name, string format, IEnumerable<string> arches)
    {
        if (FormatOf(name) != format) return false;
        var arch = ArchOf(name);
        return arch is not null && (arch == "all" || arch == "noarch" || arches.Contains(arch));
    }

    /// <summary>The SHA256 field of the first stanza of <c>apt-cache show --no-all-versions name=version</c> (lower case), or null.</summary>
    public static string? AptCacheSha256(string output)
    {
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) break;   // end of the first stanza
            if (line.StartsWith("SHA256:", StringComparison.Ordinal))
            {
                var hex = line.Substring(7).Trim().ToLowerInvariant();
                return Hex64.IsMatch(hex) ? hex : null;
            }
        }
        return null;
    }

    /// <summary><c>rpm -K file</c>: true when the digests and a signature from an imported key are OK ("… digests signatures OK").</summary>
    public static bool RpmSignatureOk(string output)
    {
        var o = output ?? "";
        if (o.IndexOf("NOT OK", StringComparison.OrdinalIgnoreCase) >= 0 || o.IndexOf("MISSING KEY", StringComparison.OrdinalIgnoreCase) >= 0
            || o.IndexOf("NOKEY", StringComparison.OrdinalIgnoreCase) >= 0) return false;
        return Regex.IsMatch(o, @"\bsignatures\s+OK\b", RegexOptions.IgnoreCase) || Regex.IsMatch(o, @"\bpgp\b.*\bOK\b", RegexOptions.IgnoreCase);
    }

    private static readonly Regex MdatpThreats = new(@"(\d+)\s+threat\(s\)\s+detected", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary><c>mdatp scan custom --path …</c>: the number of threats it reports, or null when the output has none.</summary>
    public static int? MdatpThreatCount(string output)
    {
        var m = MdatpThreats.Match(output ?? "");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : (int?)null;
    }

    /// <summary><c>clamscan --no-summary file</c> (exit code 1): the signature name in "file: Name FOUND".</summary>
    public static string? ClamAvFinding(string output)
    {
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.EndsWith(" FOUND", StringComparison.Ordinal)) continue;
            var colon = line.LastIndexOf(": ", StringComparison.Ordinal);
            return colon >= 0 ? line.Substring(colon + 2, line.Length - colon - 8).Trim() : line;
        }
        return null;
    }

    /// <summary>The architectures a device runs for a package format (dpkg --print-architecture plus foreign ones; uname -m for rpm).</summary>
    public static List<string> Arches(string format, string primary, IEnumerable<string>? foreign = null)
    {
        var list = new List<string>();
        void Add(string? a) { a = (a ?? "").Trim(); if (a.Length > 0 && !list.Contains(a)) list.Add(a); }
        Add(primary);
        foreach (var f in foreign ?? Enumerable.Empty<string>()) Add(f);
        if (format == "rpm" && list.Contains("x86_64")) Add("i686");
        return list;
    }
}
