using System;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Zentriq.Inventory;

/// <summary>
/// Signed agent updates (build 177). The server signs every update order — version, package SHA-256 and platform —
/// with its agent CA key (ECDSA, as the agent CA is created, or RSA; SHA-256). The agent accepts the CA certificate only if it issued the agent's
/// own client certificate, then checks the signature before it installs anything. A console or database that was
/// taken over cannot make agents install a package the server's CA did not sign; together with Authenticode (when the
/// agent is code-signed) and the checksum of the downloaded file.
/// </summary>
public static class UpdateSignature
{
    public static byte[] Message(string version, string sha256, string platform) =>
        Encoding.UTF8.GetBytes($"zentriq-agent-update\n{version.Trim()}\n{sha256.Trim().ToLowerInvariant()}\n{platform.Trim().ToLowerInvariant()}");

    /// <summary>Signs with the CA's private key (ECDSA or RSA); null when the certificate has no usable private key.</summary>
    public static string? Sign(X509Certificate2 ca, string version, string sha256, string platform)
    {
        var msg = Message(version, sha256, platform);
        using (var ec = ca.GetECDsaPrivateKey())
            if (ec is not null) return Convert.ToBase64String(ec.SignData(msg, HashAlgorithmName.SHA256));
        using (var rsa = ca.GetRSAPrivateKey())
            if (rsa is not null) return Convert.ToBase64String(rsa.SignData(msg, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return null;
    }

    /// <summary>
    /// null when the order is signed by the CA that issued <paramref name="clientCert"/>; otherwise why it is refused.
    /// </summary>
    public static string? Verify(byte[] caCertDer, X509Certificate2 clientCert, string version, string sha256, string platform, string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature)) return "The update order is not signed by the server; update refused.";
        X509Certificate2 ca;
        try { ca = new X509Certificate2(caCertDer); }
        catch (CryptographicException) { return "The server's CA certificate is not valid; update refused."; }
        if (!IssuedBy(clientCert, ca)) return "The server's CA certificate did not issue this agent's certificate; update refused.";
        byte[] sig;
        try { sig = Convert.FromBase64String(signature!.Trim()); }
        catch (FormatException) { return "The update signature is not valid; update refused."; }
        var msg = Message(version, sha256, platform);
        bool ok;
        try
        {
            using var ec = ca.GetECDsaPublicKey();
            if (ec is not null) ok = ec.VerifyData(msg, sig, HashAlgorithmName.SHA256);
            else
            {
                using var rsa = ca.GetRSAPublicKey();
                if (rsa is null) return "The server's CA certificate has no supported key; update refused.";
                ok = rsa.VerifyData(msg, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }
        catch (CryptographicException) { ok = false; }
        return ok ? null : "The update signature does not match the package; update refused.";
    }

    /// <summary>True when <paramref name="ca"/> issued <paramref name="leaf"/> (signature checked by building the chain to it).</summary>
    public static bool IssuedBy(X509Certificate2 leaf, X509Certificate2 ca)
    {
        if (!string.Equals(leaf.Issuer, ca.Subject, StringComparison.Ordinal)) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority | X509VerificationFlags.IgnoreNotTimeValid;
        chain.ChainPolicy.ExtraStore.Add(ca);
        chain.Build(leaf);
        if (chain.ChainElements.Count < 2) return false;
        var root = chain.ChainElements[chain.ChainElements.Count - 1].Certificate;
        if (!string.Equals(root.Thumbprint, ca.Thumbprint, StringComparison.OrdinalIgnoreCase)) return false;
        // Every element must be valid apart from the (expected) untrusted root and time.
        return chain.ChainStatus.All(s => s.Status is X509ChainStatusFlags.NoError or X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.NotTimeValid);
    }
}
