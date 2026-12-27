using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;

namespace Zentriq.Agent;

/// <summary>
/// Agent update requested in the console. The package is downloaded from this agent's own Zentriq server over the
/// mutually authenticated agent connection, checked against the SHA-256 the server sent with the request, and
/// installed with Windows Installer (major upgrade): the service stops, files are replaced, the service starts again
/// and keeps its enrollment and certificate. The new version is confirmed by the next check-in.
/// </summary>
internal static class AgentUpdater
{
    public static string Folder => Path.Combine(AgentPaths.Root, "Updates");

    /// <returns>(ok, state, message). State "started" means msiexec is running; the server waits for the new version.</returns>
    public static (bool Ok, string? State, string Message) Start(ServerClient client, string actionId, string targetVersion, string? sha256, CancellationToken ct,
        string? signature = null, string? caCertificate = null, string? clientThumbprint = null)
    {
        if (string.IsNullOrWhiteSpace(sha256) || sha256!.Length != 64)
            return (false, null, "The server did not send a package checksum; update refused.");
        // Build 177: the order must be signed by the agent CA that issued this agent's certificate.
        var refusal = SignatureRefusal(targetVersion, sha256, signature, caCertificate, clientThumbprint);
        if (refusal is not null) { Health.UpdateRefused(refusal); return (false, null, refusal); }
        if (string.Equals(targetVersion, Program.Version, StringComparison.OrdinalIgnoreCase))
            return (true, "current", $"The agent is already version {Program.Version}.");
        if (Version.TryParse(targetVersion, out var target) && Version.TryParse(Program.Version, out var mine) && target < mine)
            return (false, null, $"The server offers {targetVersion}, older than this agent ({Program.Version}); update refused.");

        PrepareFolder();
        var file = Path.Combine(Folder, "ZentriqAgent-" + Safe(targetVersion) + ".msi");
        try { File.Delete(file); } catch (IOException) { }
        client.DownloadPackageAsync(file, ct).GetAwaiter().GetResult();

        string actual;
        using (var s = File.OpenRead(file))
        using (var h = SHA256.Create())
            actual = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        if (!string.Equals(actual, sha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(file); } catch (IOException) { }
            return (false, null, "The downloaded package does not match the checksum from the server; update refused.");
        }

        var publisher = PublisherMismatch(file);
        if (publisher is not null)
        {
            try { File.Delete(file); } catch (IOException) { }
            return (false, null, publisher);
        }

        var log = Path.Combine(Log.Directory, "update-" + Safe(targetVersion) + ".log");
        var started = $"Installing version {targetVersion}; the agent restarts and reports the new version at its next check-in.";
        // Reported before msiexec runs: Windows Installer stops this service soon after it starts.
        client.ReportActionAsync(actionId, true, "started", started, ct).GetAwaiter().GetResult();
        var msiexec = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\msiexec.exe");
        // A separate process: Windows Installer stops this service during the upgrade and msiexec carries on without it.
        // Windows Installer stops the service while it replaces the files (also covered while its mutex is held).
        StopGate.AuthorizeInternal("agent update", TimeSpan.FromMinutes(15));
        var psi = new ProcessStartInfo(msiexec, $"/i \"{file}\" /qn /norestart REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable /l*v \"{log}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Folder,
        };
        using (var p = Process.Start(psi))
        {
            if (p is null) return (false, null, "Windows Installer could not be started.");
            // An immediate exit means msiexec refused to start (e.g. another installation is running): report it.
            if (p.WaitForExit(5000) && p.ExitCode != 0 && p.ExitCode != 3010)
                return (false, null, p.ExitCode == 1618
                    ? "Another installation is in progress on the device; try the update again later."
                    : $"Windows Installer failed with exit code {p.ExitCode}; see {log} on the device.");
        }
        Log.Info($"Updating the agent {Program.Version} -> {targetVersion} (Windows Installer log: {log}).");
        return (true, "started", started);
    }

    /// <summary>null when the update order is signed by this agent's own CA (version, checksum, platform); otherwise why not.</summary>
    internal static string? SignatureRefusal(string version, string sha256, string? signature, string? caCertificate, string? clientThumbprint)
    {
        if (string.IsNullOrEmpty(caCertificate)) return "The server did not send its CA certificate; unsigned update refused.";
        using var mine = CertificateStore.Find(clientThumbprint);
        if (mine is null) return "This agent's certificate was not found; update refused.";
        byte[] ca;
        try { ca = Convert.FromBase64String(caCertificate!); } catch (FormatException) { return "The server's CA certificate is not valid; update refused."; }
        return Zentriq.Inventory.UpdateSignature.Verify(ca, mine, version, sha256, "windows-x64", signature);
    }

    /// <summary>
    /// When this agent is Authenticode-signed, an update package must carry a valid signature of the same publisher
    /// (certificate subject name), in addition to the checksum: a console that was taken over cannot push a package of
    /// someone else. Unsigned agents (builds without a code-signing certificate) rely on the checksum alone.
    /// </summary>
    /// <returns>null when the package may be installed, otherwise why not.</returns>
    internal static string? PublisherMismatch(string package)
    {
        var self = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        var mine = string.IsNullOrEmpty(self) ? null : Publisher(self!);
        if (mine is null) return null;
        var theirs = Publisher(package);
        if (theirs is null) return $"The update package is not signed by {mine}, the publisher of this agent; update refused.";
        return string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"The update package is signed by {theirs}, not by {mine}, the publisher of this agent; update refused.";
    }

    /// <summary>Subject name of a valid Authenticode signature, or null when the file is unsigned or the signature is not valid.</summary>
    private static string? Publisher(string path)
    {
        try
        {
            if (!Authenticode.Valid(path)) return null;
            using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path));
            var name = cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    /// <summary>Removes downloaded packages of earlier updates (called once the agent runs the new version).</summary>
    public static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.GetFiles(Folder, "ZentriqAgent-*.msi"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddMinutes(-30)) File.Delete(f);
        }
        catch (Exception ex) { Log.Warn("Could not remove old update packages: " + ex.Message); }
    }

    internal static void PrepareFolder() => PrepareFolder(Folder);

    internal static void PrepareFolder(string folder)
    {
        // SYSTEM and Administrators only, so nobody else can swap the package between the check and the install.
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (Directory.Exists(folder)) Directory.SetAccessControl(folder, sec);
        else Directory.CreateDirectory(folder, sec);
    }

    private static string Safe(string v)
    {
        var chars = v.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (!(char.IsLetterOrDigit(chars[i]) || chars[i] == '.')) chars[i] = '_';
        return new string(chars);
    }
}
