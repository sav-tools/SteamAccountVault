using SAV.Localization;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// Counting accounts in a sentence, in a form the language actually uses.
///
/// <para>These tests change the process-wide language, which is global static
/// state. They share the "language" collection with <c>LocalizationTests</c>
/// so xUnit does not run the two in parallel — it did, and the language one
/// switched out from under the other.</para>
/// </summary>
[Collection("language")]
public class PluralTests : IDisposable
{
    private readonly AppLanguage _was = Strings.Current;

    public void Dispose() => Strings.SetLanguage(_was);

    private static string Count(AppLanguage language, int n)
    {
        Strings.SetLanguage(language);
        return Strings.AccountCount(n);
    }

    [Fact]
    public void English_does_not_say_one_accounts()
    {
        Assert.Equal("1 account", Count(AppLanguage.English, 1));
        Assert.Equal("2 accounts", Count(AppLanguage.English, 2));
        Assert.Equal("7 accounts", Count(AppLanguage.English, 7));
        Assert.Equal("30 accounts", Count(AppLanguage.English, 30));
    }

    [Fact]
    public void English_has_a_word_for_none()
    {
        Assert.Equal("No accounts", Count(AppLanguage.English, 0));
    }

    [Fact]
    public void Arabic_uses_its_singular_dual_few_and_many_forms()
    {
        // Arabic counts in four forms. Formatting one string with a number
        // would be wrong for most numbers, which is why this method exists.
        Assert.Equal("حساب واحد", Count(AppLanguage.Arabic, 1));
        Assert.Equal("حسابان", Count(AppLanguage.Arabic, 2));

        // 3 to 10 take the plural noun.
        Assert.Contains("حسابات", Count(AppLanguage.Arabic, 3));
        Assert.Contains("حسابات", Count(AppLanguage.Arabic, 10));

        // 11 and up take the singular noun in the accusative, which is a
        // different word from the one 3 to 10 take -- so this is not just
        // the same string again.
        Assert.Contains("حسابًا", Count(AppLanguage.Arabic, 11));
        Assert.Contains("حسابًا", Count(AppLanguage.Arabic, 25));
        Assert.DoesNotContain("حسابات", Count(AppLanguage.Arabic, 11));
    }

    [Fact]
    public void Arabic_counts_past_a_hundred_by_the_last_two_digits()
    {
        // 103 behaves like 3, not like 100.
        Assert.Contains("حسابات", Count(AppLanguage.Arabic, 103));
        Assert.Contains("حسابًا", Count(AppLanguage.Arabic, 115));
    }

    [Fact]
    public void Every_count_says_something()
    {
        foreach (var language in new[] { AppLanguage.English, AppLanguage.Arabic })
        {
            for (var n = 0; n <= 120; n++)
            {
                var text = Count(language, n);
                Assert.False(string.IsNullOrWhiteSpace(text), $"{language} {n} produced nothing");
                Assert.DoesNotContain("{0}", text);
            }
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    [InlineData(102)]
    [InlineData(200)]
    [InlineData(1000)]
    [InlineData(1001)]
    public void Arabic_uses_the_sixth_form_when_the_last_two_digits_are_under_three(int count)
    {
        // CLDR puts these in "other", not in "many". The rule reached four of
        // Arabic's six forms and used "many" -- the 11-to-99 accusative -- as
        // the catch-all, so a hundred accounts read as "100 حسابًا".
        Strings.SetLanguage(AppLanguage.Arabic);

        var said = Strings.AccountCount(count);

        Assert.Contains(count.ToString(Strings.Culture), said, StringComparison.Ordinal);
        Assert.DoesNotContain("حسابًا", said, StringComparison.Ordinal);
        Assert.DoesNotContain("حسابات", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(99)]
    [InlineData(111)]
    [InlineData(199)]
    public void Arabic_still_uses_the_accusative_form_from_eleven_to_ninety_nine(int count)
    {
        // The counter-test. Without it, adding the sixth form could have
        // swallowed the fifth and every one of these would still have passed.
        Strings.SetLanguage(AppLanguage.Arabic);
        Assert.Contains("حسابًا", Strings.AccountCount(count), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(10)]
    [InlineData(103)]
    [InlineData(110)]
    public void Arabic_uses_the_plural_form_from_three_to_ten(int count)
    {
        Strings.SetLanguage(AppLanguage.Arabic);
        Assert.Contains("حسابات", Strings.AccountCount(count), StringComparison.Ordinal);
    }
}
