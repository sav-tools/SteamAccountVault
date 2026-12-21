using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SAV.Updates;

/// <summary>
/// The detached signature over a release manifest.
///
/// <para><b>Algorithm</b>, stated in full: ECDSA over NIST P-256 with SHA-256,
/// signature encoded as IEEE P1363 fixed-field r||s (64 bytes). Implemented by
/// .NET's own <see cref="ECDsa"/>, which on Windows is CNG -- no third-party
/// cryptography.</para>
///
/// <para><b>Signed bytes</b>: the ASCII domain label
/// <c>"SAV-RELEASE-MANIFEST/1\n"</c> followed by the manifest file's bytes
/// EXACTLY as downloaded. Nothing is parsed, normalised or re-serialised
/// before verification, so there is no canonical form for two
/// implementations to disagree about. The label keeps a signature made for
/// anything else from ever verifying as a manifest.</para>
///
/// <para><b>Signature file</b>: one ASCII line,
/// <c>sav-sig/1 &lt;keyId&gt; ECDSA-P256-SHA256-P1363 &lt;base64&gt;</c>.</para>
/// </summary>
public static partial class ManifestSignature
{
    public const string Algorithm = "ECDSA-P256-SHA256-P1363";
    public const int MaxSignatureFileBytes = 512;
    private static readonly byte[] Domain = Encoding.ASCII.GetBytes("SAV-RELEASE-MANIFEST/1\n");

    [GeneratedRegex(@"\Asav-sig/1 ([0-9a-f]{32}) ECDSA-P256-SHA256-P1363 ([A-Za-z0-9+/]{86}==)\r?\n?\z")]
    private static partial Regex Line();

    /// <summary>Key id: first 16 bytes of SHA-256 over the DER
    /// SubjectPublicKeyInfo, lower-case hex.</summary>
    public static string KeyIdOf(byte[] subjectPublicKeyInfo) =>
        Convert.ToHexStringLower(SHA256.HashData(subjectPublicKeyInfo)[..16]);

    /// <summary>
    /// Verifies <paramref name="manifest"/> against <paramref name="signatureFile"/>
    /// using only the keys in <paramref name="trust"/>. Throws
    /// <see cref="UpdateRejectedException"/> on anything short of a valid
    /// signature by a pinned key. Call this BEFORE parsing the manifest.
    /// </summary>
    public static PinnedKey Verify(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signatureFile, UpdateTrust trust)
    {
        if (signatureFile.IsEmpty) throw new UpdateRejectedException(RejectionReason.SignatureMissing);
        if (signatureFile.Length > MaxSignatureFileBytes)
            throw new UpdateRejectedException(RejectionReason.SignatureMalformed);

        foreach (var b in signatureFile)
            if (b > 0x7F) throw new UpdateRejectedException(RejectionReason.SignatureMalformed);

        var m = Line().Match(Encoding.ASCII.GetString(signatureFile));
        if (!m.Success) throw new UpdateRejectedException(RejectionReason.SignatureMalformed);

        var keyId = m.Groups[1].Value;
        var key = trust.Keys.FirstOrDefault(k => k.KeyId == keyId)
                  ?? throw new UpdateRejectedException(RejectionReason.UnknownKey);

        // The pinned entry's id must really be its key's id. A configuration
        // typo that paired an id with a different key would otherwise let the
        // id select one key while another verified.
        if (KeyIdOf(key.SubjectPublicKeyInfo) != key.KeyId)
            throw new UpdateRejectedException(RejectionReason.UnknownKey);

        var signature = Convert.FromBase64String(m.Groups[2].Value);
        if (signature.Length != 64) throw new UpdateRejectedException(RejectionReason.SignatureMalformed);

        using var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportSubjectPublicKeyInfo(key.SubjectPublicKeyInfo, out _);
        }
        catch (CryptographicException)
        {
            throw new UpdateRejectedException(RejectionReason.UnknownKey);
        }

        if (ecdsa.KeySize != 256 || ecdsa.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new UpdateRejectedException(RejectionReason.UnknownKey);

        if (!ecdsa.VerifyData(Signed(manifest), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new UpdateRejectedException(RejectionReason.SignatureInvalid);

        return key;
    }

    /// <summary>
    /// Signs a manifest. Used by the release tool and by tests with throwaway
    /// keys; SAV itself never holds a private key.
    /// </summary>
    public static string Sign(ReadOnlySpan<byte> manifest, ECDsa privateKey)
    {
        if (privateKey.KeySize != 256) throw new ArgumentException("P-256 key required", nameof(privateKey));
        var spki = privateKey.ExportSubjectPublicKeyInfo();
        var sig = privateKey.SignData(Signed(manifest), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"sav-sig/1 {KeyIdOf(spki)} {Algorithm} {Convert.ToBase64String(sig)}\n";
    }

    private static byte[] Signed(ReadOnlySpan<byte> manifest)
    {
        var all = new byte[Domain.Length + manifest.Length];
        Domain.CopyTo(all, 0);
        manifest.CopyTo(all.AsSpan(Domain.Length));
        return all;
    }
}
