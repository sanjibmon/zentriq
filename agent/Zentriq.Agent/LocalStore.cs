using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Zentriq.Agent;

/// <summary>
/// Protects what the agent keeps on the device (build 151).
/// <list type="bullet">
/// <item><b>Data folder</b> (%ProgramData%\Zentriq\Agent: queued inventory, logs, policies, scripts and packages waiting
/// to run): SYSTEM and Administrators only. Inherited from ProgramData, ordinary users could read it and create files
/// in it; the service locks it at start, resets the permissions of everything inside, and checks it every minute.</item>
/// <item><b>Policies</b> saved for offline use (application control, Security Pack, detection rules) are sealed with an
/// HMAC-SHA256 whose key is kept in a registry key only SYSTEM can open. A policy changed on the device is not used: the
/// agent fetches it again from the server and reports the change to the console.</item>
/// </list>
/// </summary>
internal static class LocalStore
{
    public const string KeyPath = AgentState.KeyPath + @"\Store";
    private static readonly object Gate = new();
    private static byte[]? _key;
    private static bool _keyIsNew;
    private static string? _rootSddl;

    private static SecurityIdentifier Sid(WellKnownSidType t) => new(t, null);

    // ---- the data folder ----------------------------------------------------------------------------------------

    /// <summary>Locks the data folder when its permissions are not (or no longer) SYSTEM and Administrators only.</summary>
    public static void SecureFolder()
    {
        if (!UninstallProtection.CanManage) return;
        var root = AgentPaths.Root;
        Directory.CreateDirectory(root);
        lock (Gate)
        {
            var now = RootSddl();
            if (_rootSddl is not null && now == _rootSddl) return;
            var first = _rootSddl is null;
            var sec = new DirectorySecurity();
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(Sid(WellKnownSidType.LocalSystemSid), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Sid(WellKnownSidType.BuiltinAdministratorsSid), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            var expected = sec.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            if (!first || now != expected)
            {
                try { Directory.SetAccessControl(root, sec); }
                catch (Exception ex) { Log.Warn("Could not lock the agent data folder: " + ex.Message); return; }
                // Everything inside takes the folder's permissions (files created by a user before are fixed too).
                Reset(root);
                if (!first) TamperGuard.Record("tamper", "Someone changed the permissions of the agent data folder. Restored.");
                else Log.Info("Agent data folder: SYSTEM and Administrators only.");
            }
            _rootSddl = RootSddl();
        }
    }

    private static string? RootSddl()
    {
        try { return Directory.GetAccessControl(AgentPaths.Root, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access); }
        catch (Exception) { return null; }
    }

    private static void Reset(string root)
    {
        try
        {
            var icacls = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "icacls.exe");
            using var p = Process.Start(new ProcessStartInfo(icacls, $"\"{root}\\*\" /reset /T /C /Q") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p is null) return;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(120_000)) { try { p.Kill(); } catch (Exception) { } }
        }
        catch (Exception ex) { Log.Warn("Could not reset the permissions inside the agent data folder: " + ex.Message); }
    }

    // ---- sealed files --------------------------------------------------------------------------------------------

    /// <summary>The sealed files this service wrote or read, with their text: checked every minute and whenever the folder changes.</summary>
    private static readonly System.Collections.Generic.Dictionary<string, (string Text, string What)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Writes <paramref name="text"/> and its seal (file.seal).</summary>
    public static void WriteSealed(string file, string text, string what)
    {
        var key = Key();
        lock (Known)   // CheckSealed must not see a half-written file
        {
            var dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
            if (key is null) return;
            File.WriteAllText(file + ".seal", Seal(key, file, text));
            Known[file] = (text, what);
        }
    }

    /// <summary>The text of a sealed file; null when it is missing or was changed outside the agent (then reported).</summary>
    public static string? ReadSealed(string file, string what)
    {
        if (!File.Exists(file)) return null;
        var text = File.ReadAllText(file, Encoding.UTF8);
        var key = Key();
        if (key is null) return text;   // not running as SYSTEM (diagnostics in an administrator window): read only
        var sealFile = file + ".seal";
        if (_keyIsNew)
        {
            // A new sealing key: first start after the upgrade that introduced seals, or a reinstall (removing the agent
            // removes its registry key, the data folder stays). What was saved cannot be checked: seal it now; the
            // server's current policy replaces it at the next check-in anyway.
            try { File.WriteAllText(sealFile, Seal(key, file, text)); } catch (Exception) { }
            lock (Known) Known[file] = (text, what);
            return text;
        }
        if (File.Exists(sealFile) && FixedTimeEquals(File.ReadAllText(sealFile).Trim(), Seal(key, file, text)))
        {
            lock (Known) Known[file] = (text, what);
            return text;
        }
        TamperGuard.Record("tamper", $"The saved {what} was changed on the device. It is not used; the agent fetches it again from the server.");
        try { File.Delete(file); File.Delete(sealFile); } catch (Exception) { }
        return null;
    }

    /// <summary>Every minute and when the data folder changes: a sealed file changed or deleted behind the agent's back is put back as the agent
    /// saved it (the policy in use stays the one from the server) and the change is reported.</summary>
    public static void CheckSealed()
    {
        if (Key() is not { } key) return;
        lock (Known)
        {
        _passes++;
        if (Known.Count != _checkedCount || _passes % 30 == 1)
        {
            _checkedCount = Known.Count;
            Log.Info($"Saved policies checked: {Known.Count} file(s), all as the agent saved them unless reported.");
        }
        foreach (var f in new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, (string Text, string What)>>(Known))
        {
            try
            {
                var sealFile = f.Key + ".seal";
                string why;
                if (!File.Exists(f.Key)) why = "file missing";
                else if (!File.Exists(sealFile)) why = "seal missing";
                else if (File.ReadAllText(f.Key, Encoding.UTF8) is var now && now != f.Value.Text) why = $"content changed ({now.Length} instead of {f.Value.Text.Length} characters)";
                else if (!FixedTimeEquals(File.ReadAllText(sealFile).Trim(), Seal(key, f.Key, f.Value.Text))) why = "seal changed";
                else continue;
                Log.Info($"Saved {f.Value.What} ({Path.GetFileName(f.Key)}): {why}; putting it back.");
                WriteSealed(f.Key, f.Value.Text, f.Value.What);
                TamperGuard.Record("tamper", $"The saved {f.Value.What} was changed or deleted on the device. Restored.");
            }
            catch (Exception ex) { Log.Warn($"Could not check the saved {f.Value.What}: " + ex.Message); }
        }
        }
    }

    private static int _checkedCount;
    private static long _passes;

    private static string Seal(byte[] key, string file, string text)
    {
        using var h = new HMACSHA256(key);
        var data = Encoding.UTF8.GetBytes(Path.GetFileName(file).ToLowerInvariant() + "\n" + text);
        return Convert.ToBase64String(h.ComputeHash(data));
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    /// <summary>The store key (SYSTEM only), for protection events when uninstall protection is off; null when not SYSTEM.</summary>
    public static RegistryKey? OpenKey()
    {
        if (Key() is null) return null;
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return hklm.OpenSubKey(KeyPath, true);
    }

    /// <summary>The sealing key, created on first use in a registry key only SYSTEM can open; null when not SYSTEM.</summary>
    private static byte[]? Key()
    {
        if (_key is not null) return _key;
        if (!UninstallProtection.CanManage) return null;
        lock (Gate)
        {
            if (_key is not null) return _key;
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var k = hklm.CreateSubKey(KeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree);
                var sec = new RegistrySecurity();
                sec.SetAccessRuleProtection(true, false);
                sec.AddAccessRule(new RegistryAccessRule(Sid(WellKnownSidType.LocalSystemSid), RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                k.SetAccessControl(sec);
                if (k.GetValue("Seal") is byte[] { Length: 32 } existing) _key = existing;
                else
                {
                    var key = new byte[32];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
                    k.SetValue("Seal", key, RegistryValueKind.Binary);
                    _key = key;
                    _keyIsNew = true;
                }
            }
            catch (Exception ex) { Log.Warn("Could not open the agent's sealing key: " + ex.Message); }
            return _key;
        }
    }
}
