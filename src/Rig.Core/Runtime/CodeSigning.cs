using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Rig.Core.Processes;

namespace Rig.Core.Runtime;

/// <summary>How far the local code-signing identity is set up.</summary>
public enum SigningState
{
    /// <summary>No certificate in the keychain: <c>rig runtime install</c>, run from a terminal, creates one.</summary>
    Missing = 0,

    /// <summary>The certificate is in the keychain but not trusted for code signing, so <c>codesign</c> refuses it.</summary>
    Untrusted = 1,

    /// <summary>The identity signs.</summary>
    Ready = 2,
}

/// <summary>
/// The self-signed certificate that signs each runtime copy's <c>rig</c> on macOS. macOS keys an Accessibility grant on a
/// bare executable by its path and its designated requirement; an ad-hoc signature's requirement is the build's hash, so
/// every install looks like a new program. Signed by this one certificate with a fixed identifier, the requirement stays
/// the same across builds and, at a fixed path, the grant survives reinstalls. The certificate is created once and never
/// replaced: its hash is part of the requirement, so a new one means granting again.
/// </summary>
/// <param name="proc">Runs <c>security</c> and <c>codesign</c>.</param>
/// <param name="home">The home folder whose login keychain holds the identity.</param>
/// <param name="clock">Dates the certificate's validity; <see cref="TimeProvider.System"/> when omitted.</param>
public sealed class CodeSigning(IProc proc, string home, TimeProvider? clock = null)
{
    /// <summary>The certificate's common name, which <c>codesign --sign</c> looks the identity up by.</summary>
    public const string Identity = "rig local code signing";

    /// <summary>The code-signing identifier every copy's <c>rig</c> is signed with, in place of the apphost's own.</summary>
    public const string Identifier = "dev.rtkelly.rig";

    private const int ValidYears = 20;
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    // A key-access dialog would otherwise hold an unattended install until the default timeout.
    private static readonly TimeSpan SignTimeout = TimeSpan.FromSeconds(60);

    // Trusting waits for the user to answer macOS's authorisation dialog.
    private static readonly TimeSpan TrustTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The login keychain the certificate and its key are imported into.</summary>
    public string Keychain => Path.Join(home, "Library", "Keychains", "login.keychain-db");

    /// <summary>Whether the identity exists and whether <c>codesign</c> will use it.</summary>
    public SigningState State()
    {
        var quoted = $"\"{Identity}\"";
        if (Query(["security", "find-identity", "-v", "-p", "codesigning"]).Contains(quoted, StringComparison.Ordinal))
        {
            return SigningState.Ready;
        }

        return Query(["security", "find-identity", "-p", "codesigning"]).Contains(quoted, StringComparison.Ordinal)
            ? SigningState.Untrusted
            : SigningState.Missing;
    }

    /// <summary>
    /// Creates the certificate and its key, imports both into the login keychain with <c>codesign</c> allowed to use the key,
    /// and keeps the public certificate at <paramref name="certificatePath"/> for <see cref="Trust"/>. The exported key file
    /// lives only for the import.
    /// </summary>
    /// <param name="certificatePath">Where the PEM certificate is written.</param>
    /// <exception cref="RuntimeInstallException">The import failed.</exception>
    public void Create(string certificatePath)
    {
        ArgumentNullException.ThrowIfNull(certificatePath);
        var folder = Path.GetDirectoryName(Path.GetFullPath(certificatePath))!;
        _ = Directory.CreateDirectory(folder);
        using var key = RSA.Create(3072);
        var request = new CertificateRequest($"CN={Identity}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], critical: true)); // codeSigning
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(ValidYears));
        File.WriteAllText(certificatePath, certificate.ExportCertificatePem() + "\n");

        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var bundle = Path.Join(folder, $".import-{Guid.NewGuid():N}.p12");
        try
        {
            // security import reads the legacy PKCS#12 encryption; the AES default is not accepted on every macOS.
            File.WriteAllBytes(bundle, certificate.ExportPkcs12(Pkcs12ExportPbeParameters.Pkcs12TripleDesSha1, password));
            string[] import = ["security", "import", bundle, "-k", Keychain, "-P", password, "-T", "/usr/bin/codesign"];
            var ran = proc.Run(new ProcRequest(import) { Timeout = TrustTimeout });
            if (!ran.Ok)
            {
                throw new RuntimeInstallException($"security import failed ({ran.Code}): {(ran.Err + ran.Out).Trim()}");
            }
        }
        finally
        {
            File.Delete(bundle);
        }
    }

    /// <summary>Writes the keychain's copy of the certificate to <paramref name="certificatePath"/>, for a PEM file that went missing.</summary>
    /// <param name="certificatePath">Where the PEM certificate is written.</param>
    /// <returns>Whether the keychain had it.</returns>
    public bool Export(string certificatePath)
    {
        var pem = Query(["security", "find-certificate", "-c", Identity, "-p", Keychain]);
        if (!pem.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal))
        {
            return false;
        }

        _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(certificatePath))!);
        File.WriteAllText(certificatePath, pem);
        return true;
    }

    /// <summary>
    /// Trusts the certificate at <paramref name="certificatePath"/> for code signing only, in this user's trust settings.
    /// macOS asks for the user's password in a dialog; nothing else is trusted.
    /// </summary>
    /// <param name="certificatePath">The PEM certificate <see cref="Create"/> wrote.</param>
    /// <returns>An empty string when trusted, else why not.</returns>
    public string Trust(string certificatePath)
    {
        string[] trust = ["security", "add-trusted-cert", "-r", "trustRoot", "-p", "codeSign", certificatePath];
        var ran = proc.Run(new ProcRequest(trust) { Timeout = TrustTimeout });
        return ran.Ok ? "" : $"security add-trusted-cert exited {ran.Code}: {(ran.Err + ran.Out).Trim()}";
    }

    /// <summary>
    /// Signs <paramref name="executable"/> with the identity and <see cref="Identifier"/>, replacing its ad-hoc signature.
    /// Never the hardened runtime: it would stop .NET's JIT and the unsigned native libraries beside rig loading.
    /// </summary>
    /// <param name="executable">The published <c>rig</c>.</param>
    /// <returns>An empty string when signed, else why not.</returns>
    public string Sign(string executable)
    {
        string[] sign = ["codesign", "--force", "--sign", Identity, "--identifier", Identifier, "--timestamp=none", executable];
        var ran = proc.Run(new ProcRequest(sign) { Timeout = SignTimeout });
        if (ran.Ok)
        {
            return "";
        }

        // The key's access dialog, unanswered or answered with "Allow" (once), holds codesign until it is killed.
        return ran.Code == Ran.TimedOut
            ? $"codesign is waiting for keychain approval: click Always Allow, then rerun `rig runtime install` (no answer in {SignTimeout.TotalSeconds:0}s)"
            : $"codesign exited {ran.Code}: {(ran.Err + ran.Out).Trim()}";
    }

    /// <summary>Whether <paramref name="executable"/>'s designated requirement names a certificate rather than a build hash.</summary>
    /// <param name="executable">A signed file.</param>
    public bool Stable(string executable)
    {
        var ran = proc.Run(new ProcRequest(["codesign", "--display", "--requirements", "-", executable]) { Timeout = QueryTimeout });
        var text = ran.Out + ran.Err;
        // A self-signed certificate is its own root, so the requirement may say `certificate root` or `certificate leaf`.
        return ran.Ok && text.Contains($"identifier \"{Identifier}\"", StringComparison.Ordinal)
            && text.Contains("certificate ", StringComparison.Ordinal) && !text.Contains("cdhash", StringComparison.Ordinal);
    }

    private string Query(IReadOnlyList<string> command)
    {
        var ran = proc.Run(new ProcRequest(command) { Timeout = QueryTimeout });
        return ran.Ok ? ran.Out : "";
    }
}
