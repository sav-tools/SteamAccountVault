using System.Text;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class ReleaseManifestTests
{
    private static RejectionReason Rejected(ManifestSpec spec) =>
        Assert.Throws<UpdateRejectedException>(() => ReleaseManifest.Parse(spec.Build())).Reason;

    [Fact]
    public void A_valid_manifest_parses_with_both_packages()
    {
        var spec = new ManifestSpec();
        var m = ReleaseManifest.Parse(spec.Build());
        Assert.Equal("1.0.3", m.Version.ToString());
        Assert.Equal("v1.0.3", m.ReleaseId);
        var inst = m.Package(PackageType.Installer)!;
        Assert.Equal("SAV_v1.0.3_Setup.exe", inst.FileName);
        Assert.Equal(spec.Installer.Length, inst.Length);
        Assert.Equal(ManifestSpec.Sha(spec.Installer), inst.Sha256);
        Assert.NotNull(m.Package(PackageType.Portable));
        Assert.Contains("تجريبية", m.NotesArabic, StringComparison.Ordinal);
    }

    [Fact] public void Wrong_product_is_refused() => Assert.Equal(RejectionReason.WrongProduct, Rejected(new() { ProductId = "OtherApp" }));
    [Fact] public void Wrong_channel_is_refused() => Assert.Equal(RejectionReason.WrongChannel, Rejected(new() { Channel = "beta" }));
    [Fact] public void Wrong_architecture_is_refused() => Assert.Equal(RejectionReason.WrongArchitecture, Rejected(new() { Architecture = "win-arm64" }));
    [Fact] public void A_prerelease_version_is_refused() => Assert.Equal(RejectionReason.VersionInvalid, Rejected(new() { Version = "1.0.3-beta" }));
    [Fact] public void A_release_id_that_does_not_match_the_version_is_refused() => Assert.Equal(RejectionReason.ReleaseMismatch, Rejected(new() { ReleaseId = "v1.0.4" }));
    [Fact] public void An_unknown_format_is_refused() => Assert.Equal(RejectionReason.ManifestMalformed, Rejected(new() { Format = "sav-release/2" }));
    [Fact] public void An_unknown_field_is_refused_not_ignored() => Assert.Equal(RejectionReason.ManifestMalformed, Rejected(new() { ExtraTopLevel = ",\"installerArguments\":\"/D=C:\\\\\"" }));
    [Fact] public void A_duplicate_field_is_refused() => Assert.Equal(RejectionReason.ManifestMalformed, Rejected(new() { ExtraTopLevel = ",\"channel\":\"stable\"" }));
    [Fact] public void A_bad_timestamp_is_refused() => Assert.Equal(RejectionReason.ManifestMalformed, Rejected(new() { Published = "yesterday" }));

    [Theory]
    [InlineData("..\\SAV_v1.0.3_Setup.exe")]
    [InlineData("../SAV_v1.0.3_Setup.exe")]
    [InlineData("C:SAV_v1.0.3_Setup.exe")]
    [InlineData("SAV_v1.0.3_Setup.exe:stream")]
    [InlineData("SAV_v1.0.4_Setup.exe")]          // another version's name
    [InlineData("setup.exe")]
    [InlineData("SAV_v1.0.3_Setup.exe.")]
    [InlineData("CON.exe")]
    public void A_package_file_name_other_than_the_exact_expected_one_is_refused(string name) =>
        Assert.Equal(RejectionReason.UnsafeFileName, Rejected(new() { InstallerName = name }));

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(ReleaseManifest.MaxPackageBytes + 1)]
    public void A_package_length_outside_the_limits_is_refused(long length) =>
        Assert.Equal(RejectionReason.PackageTooLarge, Rejected(new() { InstallerLength = length }));

    [Theory]
    [InlineData("ABCDEF0000000000000000000000000000000000000000000000000000000000")]   // upper case
    [InlineData("abc")]
    [InlineData("zzzzzz0000000000000000000000000000000000000000000000000000000000")]
    public void A_malformed_hash_is_refused(string sha) =>
        Assert.Equal(RejectionReason.HashMalformed, Rejected(new() { InstallerSha = sha }));

    [Fact]
    public void Two_packages_of_one_type_are_refused()
    {
        var json = Encoding.UTF8.GetString(new ManifestSpec { IncludePortable = false }.Build());
        var dup = json.Replace("]}", "," + json[(json.IndexOf("{\"type\"", StringComparison.Ordinal))..json.LastIndexOf(']')] + "]}", StringComparison.Ordinal);
        Assert.Equal(RejectionReason.UnexpectedPackage,
            Assert.Throws<UpdateRejectedException>(() => ReleaseManifest.Parse(Encoding.UTF8.GetBytes(dup))).Reason);
    }

    [Fact]
    public void An_oversized_manifest_is_refused_before_parsing() =>
        Assert.Equal(RejectionReason.ManifestTooLarge,
            Assert.Throws<UpdateRejectedException>(() => ReleaseManifest.Parse(new byte[ReleaseManifest.MaxBytes + 1])).Reason);
}
