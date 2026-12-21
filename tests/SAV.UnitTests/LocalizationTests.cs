using SAV.Localization;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The brief requires complete English AND Arabic. "Complete" is checkable, so
/// these tests check it rather than trusting that it was done.
/// </summary>
// Both classes in this file's collection change the process-wide language.
// xUnit runs test classes in parallel by default, so without a shared
// collection one class switches the language out from under the other and
// the failure looks like a bug in the code rather than in the test setup.
[Collection("language")]
public class LocalizationTests
{
    [Fact]
    public void Every_key_has_both_an_English_and_an_Arabic_value()
    {
        var missing = new List<string>();
        foreach (var key in Strings.Keys)
        {
            var (en, ar) = Strings.Both(key);
            if (string.IsNullOrWhiteSpace(en)) missing.Add($"{key}: English empty");
            if (string.IsNullOrWhiteSpace(ar)) missing.Add($"{key}: Arabic empty");
        }
        Assert.Empty(missing);
    }

    [Fact]
    public void No_Arabic_value_is_just_the_English_one_left_untranslated()
    {
        // Catches a key that was added in English and never translated. Values
        // that are deliberately identical (product names, "SAV") are allowed.
        string[] allowedIdentical = ["App.ShortName", "Settings.Language"];

        var untranslated = Strings.Keys
            .Where(k => !allowedIdentical.Contains(k))
            .Where(k =>
            {
                var (en, ar) = Strings.Both(k);
                return string.Equals(en, ar, StringComparison.Ordinal);
            })
            .ToList();

        Assert.Empty(untranslated);
    }

    [Fact]
    public void Arabic_values_actually_contain_Arabic_script()
    {
        // A value that is pure Latin text in the Arabic column is a translation
        // that never happened. Keys whose value is legitimately a product name
        // or an identifier are exempt.
        string[] exempt = ["App.ShortName", "Settings.Language"];

        var suspicious = new List<string>();
        foreach (var key in Strings.Keys)
        {
            if (exempt.Contains(key)) continue;
            var (_, ar) = Strings.Both(key);
            var hasArabic = ar.Any(c => c >= '؀' && c <= 'ۿ');
            if (!hasArabic) suspicious.Add($"{key} = \"{ar}\"");
        }
        Assert.Empty(suspicious);
    }

    [Fact]
    public void Switching_language_changes_what_Get_returns()
    {
        Strings.SetLanguage(AppLanguage.English);
        var english = Strings.Get("Nav.AllAccounts");
        Strings.SetLanguage(AppLanguage.Arabic);
        var arabic = Strings.Get("Nav.AllAccounts");
        Strings.SetLanguage(AppLanguage.English);

        Assert.NotEqual(english, arabic);
        Assert.True(Strings.Get("Nav.AllAccounts") == english, "language did not reset");
    }

    [Fact]
    public void Arabic_reports_right_to_left_and_English_does_not()
    {
        Strings.SetLanguage(AppLanguage.Arabic);
        Assert.True(Strings.IsRightToLeft);
        Assert.Equal("ar", Strings.Culture.TwoLetterISOLanguageName);

        Strings.SetLanguage(AppLanguage.English);
        Assert.False(Strings.IsRightToLeft);
        Assert.Equal("en", Strings.Culture.TwoLetterISOLanguageName);
    }

    [Fact]
    public void An_unknown_key_returns_the_key_rather_than_throwing()
    {
        // A missing key should show up visibly in the UI, not crash it.
        Assert.Equal("No.Such.Key", Strings.Get("No.Such.Key"));
    }
}
