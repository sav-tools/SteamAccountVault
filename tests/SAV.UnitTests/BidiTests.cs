using SAV.Localization;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// 1.0.2: account names take their direction from their own characters. An
/// English name inside the Arabic interface was laid out right-to-left, so its
/// ellipsis landed on the wrong end ("...Old preview la").
/// </summary>
public class BidiTests
{
    [Theory]
    [InlineData("Crusader Kings III", false)]
    [InlineData("Mount and Blade II: Bannerlord", false)]
    [InlineData("Kingdom Come: Deliverance II", false)]
    [InlineData("\u062D\u0633\u0627\u0628 \u0627\u0644\u0639\u0627\u0626\u0644\u0629", true)]   // Arabic
    [InlineData("\u05D7\u05E9\u05D1\u05D5\u05DF", true)]                                     // Hebrew
    [InlineData("2024 \u062D\u0633\u0627\u0628", true)]       // digits are not strong; the Arabic decides
    [InlineData("(Main) \u062D\u0633\u0627\u0628", false)]    // the first STRONG character decides
    [InlineData("\uFEB3\uFEE0\uFE8E\uFEE1", true)]             // Arabic presentation forms
    public void The_first_strong_character_decides(string text, bool rightToLeft) =>
        Assert.Equal(rightToLeft, Bidi.IsRightToLeft(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2024")]
    [InlineData("--- !! ---")]
    public void Text_with_no_strong_character_has_no_direction_of_its_own(string? text) =>
        Assert.Null(Bidi.IsRightToLeft(text));

    [Theory]
    // English name: lines up with the interface's start edge in both languages.
    [InlineData("Final Fantasy XVI", false, false)]
    [InlineData("Final Fantasy XVI", true, true)]
    // Arabic name: the mirror image.
    [InlineData("\u062D\u0633\u0627\u0628", true, false)]
    [InlineData("\u062D\u0633\u0627\u0628", false, true)]
    // No strong character: follows the interface, never flips.
    [InlineData("2024", true, false)]
    [InlineData("2024", false, false)]
    public void Text_aligns_to_its_own_end_only_when_it_runs_against_the_interface(
        string text, bool interfaceIsRtl, bool alignsToOwnEnd) =>
        Assert.Equal(alignsToOwnEnd, Bidi.AlignsToOwnEnd(text, interfaceIsRtl));
}
