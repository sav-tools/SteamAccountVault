using System.Security.Cryptography;
using System.Text;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class ManifestSignatureTests
{
    [Fact]
    public void A_manifest_signed_by_the_pinned_key_verifies()
    {
        using var s = new TestSigner();
        var m = new ManifestSpec().Build();
        Assert.Equal(s.Pinned, ManifestSignature.Verify(m, s.Sign(m), s.Trust()));
    }

    [Fact]
    public void Changing_any_single_byte_of_the_manifest_breaks_the_signature()
    {
        using var s = new TestSigner();
        var m = new ManifestSpec().Build();
        var sig = s.Sign(m);
        foreach (var i in new[] { 0, m.Length / 2, m.Length - 1 })
        {
            var t = (byte[])m.Clone();
            t[i] ^= 0x01;
            var ex = Assert.Throws<UpdateRejectedException>(() => ManifestSignature.Verify(t, sig, s.Trust()));
            Assert.Equal(RejectionReason.SignatureInvalid, ex.Reason);
        }
    }

    [Fact]
    public void A_valid_signature_by_a_key_that_is_not_pinned_is_refused()
    {
        using var pinned = new TestSigner();
        using var stranger = new TestSigner();
        var m = new ManifestSpec().Build();
        var ex = Assert.Throws<UpdateRejectedException>(() => ManifestSignature.Verify(m, stranger.Sign(m), pinned.Trust()));
        Assert.Equal(RejectionReason.UnknownKey, ex.Reason);
    }

    [Fact]
    public void A_pinned_key_id_paired_with_a_different_key_is_refused()
    {
        // The id selects the key; a configuration that mislabels one must not
        // let a signature verify under a key it does not name.
        using var a = new TestSigner();
        using var b = new TestSigner();
        var mislabelled = new UpdateTrust { Owner = "o", Repository = "r", Keys = [new PinnedKey(a.Pinned.KeyId, b.Pinned.SubjectPublicKeyInfo)] };
        var m = new ManifestSpec().Build();
        // b's genuine signature, labelled with the id the pin claims. Without
        // the id re-check this VERIFIES: the pin's bytes are b's key.
        var relabelled = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(b.Sign(m)).Replace(b.Pinned.KeyId, a.Pinned.KeyId, StringComparison.Ordinal));
        Assert.Equal(RejectionReason.UnknownKey,
            Assert.Throws<UpdateRejectedException>(() => ManifestSignature.Verify(m, relabelled, mislabelled)).Reason);
    }

    [Fact]
    public void A_signature_over_the_raw_bytes_without_the_domain_label_does_not_verify()
    {
        using var s = new TestSigner();
        var m = new ManifestSpec().Build();
        var raw = s.Key.SignData(m, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var line = Encoding.ASCII.GetBytes($"sav-sig/1 {s.Pinned.KeyId} ECDSA-P256-SHA256-P1363 {Convert.ToBase64String(raw)}\n");
        Assert.Equal(RejectionReason.SignatureInvalid,
            Assert.Throws<UpdateRejectedException>(() => ManifestSignature.Verify(m, line, s.Trust())).Reason);
    }

    [Theory]
    [InlineData("", RejectionReason.SignatureMissing)]
    [InlineData("garbage", RejectionReason.SignatureMalformed)]
    [InlineData("sav-sig/2 00000000000000000000000000000000 ECDSA-P256-SHA256-P1363 AAAA", RejectionReason.SignatureMalformed)]
    [InlineData("sav-sig/1 00000000000000000000000000000000 RSA-PSS AAAA", RejectionReason.SignatureMalformed)]
    public void Missing_or_malformed_signature_files_are_refused(string file, RejectionReason expected)
    {
        using var s = new TestSigner();
        var ex = Assert.Throws<UpdateRejectedException>(() =>
            ManifestSignature.Verify(new ManifestSpec().Build(), Encoding.ASCII.GetBytes(file), s.Trust()));
        Assert.Equal(expected, ex.Reason);
    }

    [Fact]
    public void A_pinned_key_on_another_curve_is_refused()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var spki = p384.ExportSubjectPublicKeyInfo();
        var trust = new UpdateTrust { Owner = "o", Repository = "r", Keys = [new PinnedKey(ManifestSignature.KeyIdOf(spki), spki)] };
        using var s = new TestSigner();
        var m = new ManifestSpec().Build();
        var forged = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(s.Sign(m)).Replace(s.Pinned.KeyId, trust.Keys[0].KeyId));
        Assert.Equal(RejectionReason.UnknownKey,
            Assert.Throws<UpdateRejectedException>(() => ManifestSignature.Verify(m, forged, trust)).Reason);
    }

    [Fact]
    public void With_no_pinned_keys_nothing_verifies()
    {
        using var s = new TestSigner();
        var m = new ManifestSpec().Build();
        var none = new UpdateTrust { Owner = "o", Repository = "r" };
        Assert.False(none.CanVerify);
        Assert.Equal(RejectionReason.UnknownKey,
            Assert.Throws<UpdateRejectedException>(() => ManifestSignature.Verify(m, s.Sign(m), none)).Reason);
    }

    [Fact]
    public void The_shipped_configuration_is_exactly_what_the_user_approved()
    {
        // Pins the trust the user approved on 2026-12-20: this repository and
        // these two keys, nothing else. Changing any of it must change this
        // test in the same commit, so a pin cannot be swapped unnoticed.
        var t = ShippedTrust.Current;
        Assert.Equal("sav-tools", t.Owner);
        Assert.Equal("SteamAccountVault", t.Repository);
        Assert.True(t.CanVerify);
        Assert.Equal(["08ea01b6ca098fca6ed502b754d901ba", "32c4c41d592db29d2e4eba8610a86bbf"],
            t.Keys.Select(k => k.KeyId).ToArray());
        Assert.Equal(new Uri("https://github.com/sav-tools/SteamAccountVault/releases"), t.ReleasePage());
    }

    [Fact]
    public void Every_shipped_key_is_a_P256_key_whose_id_is_derived_from_it()
    {
        // A mistyped id or a pasted key from the wrong line would make every
        // release fail to verify; catch it here rather than after publishing.
        foreach (var k in ShippedTrust.Current.Keys)
        {
            Assert.Equal(ManifestSignature.KeyIdOf(k.SubjectPublicKeyInfo), k.KeyId);
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(k.SubjectPublicKeyInfo, out var read);
            Assert.Equal(k.SubjectPublicKeyInfo.Length, read);
            Assert.Equal("1.2.840.10045.3.1.7", ec.ExportParameters(false).Curve.Oid.Value);
        }
        Assert.Equal(ShippedTrust.Current.Keys.Count,
            ShippedTrust.Current.Keys.Select(k => k.KeyId).Distinct().Count());
    }
}
