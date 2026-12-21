using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class ReleaseVersionTests
{
    [Fact]
    public void Versions_compare_as_numbers_not_strings()
    {
        // As strings "1.0.10" < "1.0.9": a downgrade offered as an update.
        Assert.True(ReleaseVersion.Parse("1.0.10") > ReleaseVersion.Parse("1.0.9"));
        Assert.True(ReleaseVersion.Parse("2.0.0") > ReleaseVersion.Parse("1.99.99"));
        Assert.True(ReleaseVersion.Parse("1.10.0") > ReleaseVersion.Parse("1.9.9"));
        Assert.Equal(ReleaseVersion.Parse("1.0.3"), ReleaseVersion.Parse("1.0.3"));
    }

    [Theory]
    [InlineData("1.0.2+621be950a980c1abc583a0297f3b9522b0cf713f", "1.0.2")]   // the running exe's ProductVersion
    [InlineData("1.0.2.0", "1.0.2")]                                          // a Windows FileVersion
    [InlineData(" 1.0.3 ", "1.0.3")]
    public void Build_metadata_and_a_zero_fourth_part_are_ignored(string text, string expected) =>
        Assert.Equal(expected, ReleaseVersion.Parse(text).ToString());

    [Theory]
    [InlineData("1.0.3-beta")]      // pre-release: never on the stable channel
    [InlineData("1.0.3-rc.1")]
    [InlineData("1.0")]
    [InlineData("1.0.3.1")]         // a non-zero fourth part is not silently dropped
    [InlineData("01.0.3")]          // leading zero
    [InlineData("1.0.x")]
    [InlineData("1.0.\u0663")]      // Arabic-Indic digit three
    [InlineData("-1.0.3")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("1.0.9999999999")]
    public void Anything_but_a_plain_stable_version_is_refused(string? text) =>
        Assert.False(ReleaseVersion.TryParse(text, out _));
}
