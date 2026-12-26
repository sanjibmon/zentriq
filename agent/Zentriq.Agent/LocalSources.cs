using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using Zentriq.Inventory;

namespace Zentriq.Agent;

/// <summary>Local WMI (read-only queries).</summary>
internal sealed class LocalWmiSource : IWmiSource
{
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string wmiNamespace, string wql)
    {
        var list = new List<IReadOnlyDictionary<string, object?>>();
        var scope = new ManagementScope(@"\\.\" + wmiNamespace);
        scope.Options.Timeout = TimeSpan.FromSeconds(60);
        var opts = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(120), ReturnImmediately = true, Rewindable = false };
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql), opts);
        using var results = searcher.Get();
        foreach (ManagementBaseObject mo in results)
        {
            using (mo)
            {
                var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in mo.Properties) d[p.Name] = p.Value;
                list.Add(d);
            }
        }
        return list;
    }
}

/// <summary>HKLM, 64-bit view (32-bit software is read through WOW6432Node paths). Paths starting "HKU" read HKEY_USERS (build 176).</summary>
internal sealed class LocalRegistrySource : IRegistrySource, IRegistryValueSource
{
    private readonly RegistryKey _hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    private readonly RegistryKey _hku = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);

    private RegistryKey? Open(string path)
    {
        if (path == "HKU") return RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        if (path.StartsWith(@"HKU\", StringComparison.OrdinalIgnoreCase)) return _hku.OpenSubKey(path.Substring(4), false);
        return _hklm.OpenSubKey(path, false);
    }

    public IReadOnlyList<string> SubKeys(string path)
    {
        using var k = Open(path);
        return k?.GetSubKeyNames() ?? new string[0];
    }

    public string? GetString(string path, string name)
    {
        using var k = Open(path);
        var v = k?.GetValue(name);
        return v switch
        {
            null => null,
            string s => s,
            string[] arr => string.Join(", ", arr),
            _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    public int? GetDword(string path, string name)
    {
        using var k = Open(path);
        return k?.GetValue(name) is int i ? i : (int?)null;
    }

    public bool IsLocal => true;

    public byte[]? GetBinary(string path, string name)
    {
        using var k = Open(path);
        return k?.GetValue(name) as byte[];
    }

    public IReadOnlyList<string> ValueNames(string path)
    {
        using var k = Open(path);
        return k?.GetValueNames() ?? new string[0];
    }
}

/// <summary>
/// Read-only file, process and loopback access for the software-intelligence scan (build 176): folder names, the start
/// of package.json files, "docker ps" and GET requests to 127.0.0.1 only. Nothing is written or sent elsewhere.
/// </summary>
internal sealed class LocalProbe : ILocalProbe
{
    public IReadOnlyList<string> Directories(string path)
    {
        try { return System.IO.Directory.Exists(path) ? System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(System.IO.Directory.GetDirectories(path), d => System.IO.Path.GetFileName(d))) : new List<string>(); }
        catch (Exception) { return new List<string>(); }
    }

    public string? ReadText(string path, int maxChars)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return null;
            using var r = new System.IO.StreamReader(path);
            var buf = new char[maxChars];
            var n = r.ReadBlock(buf, 0, maxChars);
            return new string(buf, 0, n);
        }
        catch (Exception) { return null; }
    }

    public string? LoopbackGet(int port, string path, int timeoutMs, out int status)
    {
        status = 0;
        try
        {
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create($"http://127.0.0.1:{port}{path}");
            req.Method = "GET"; req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs; req.Proxy = null; req.AllowAutoRedirect = false;
            req.UserAgent = "Zentriq-Agent";
            System.Net.HttpWebResponse resp;
            try { resp = (System.Net.HttpWebResponse)req.GetResponse(); }
            catch (System.Net.WebException ex) when (ex.Response is System.Net.HttpWebResponse r) { resp = r; }
            using (resp)
            {
                status = (int)resp.StatusCode;
                using var s = new System.IO.StreamReader(resp.GetResponseStream());
                var buf = new char[8192];
                var n = s.ReadBlock(buf, 0, buf.Length);
                return new string(buf, 0, n);
            }
        }
        catch (Exception) { return null; }
    }

    public string? Run(string file, string arguments, int timeoutMs)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch (Exception) { } return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception) { return null; }   // not installed
    }

    public IReadOnlyList<string> UserProfiles()
    {
        var list = new List<string>();
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList", false);
            foreach (var sid in k?.GetSubKeyNames() ?? new string[0])
            {
                if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal)) continue;
                using var p = k!.OpenSubKey(sid, false);
                if (p?.GetValue("ProfileImagePath") is string path && System.IO.Directory.Exists(path)) list.Add(Environment.ExpandEnvironmentVariables(path));
            }
        }
        catch (Exception) { }
        return list;
    }

    public IReadOnlyList<string> MachineFolders()
    {
        var list = new List<string>();
        foreach (var v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "SystemDrive" })
        {
            var p = Environment.GetEnvironmentVariable(v);
            if (string.IsNullOrEmpty(p)) continue;
            if (v == "SystemDrive") p += "\\";
            if (!list.Contains(p!, StringComparer.OrdinalIgnoreCase)) list.Add(p!.TrimEnd('\\'));
        }
        return list;
    }
}
