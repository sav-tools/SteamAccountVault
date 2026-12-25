using Microsoft.Data.Sqlite;
using SAV.Infrastructure;
using SAV.Localization;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// The banner over the account list names whose data is at fault. It used to
/// say Steam's list could not be read when a row of SAV's own database was
/// damaged and Steam's file was fine.
/// </summary>
[Collection("alone")]
public class ListWarningTests
{
    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, "Accounts.ListUnavailableTitle")]
    [InlineData(false, true, "Accounts.OwnRecordsUnreadableTitle")]
    [InlineData(true, true, "Accounts.BothUnreadableTitle")]
    public void The_headline_names_whose_data_could_not_be_read(bool steamFails, bool ownRowDamaged, string? headline) =>
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                if (steamFails) steam.AccountListError = "Steam's file could not be parsed.";
            },
            c =>
            {
                Assert.Equal(headline is not null, c.Shell.HasAccountListError);
                if (headline is null) return;

                Assert.Equal(Strings.Get(headline), c.Shell.AccountListErrorTitle);
                Assert.Equal(steamFails, c.Shell.AccountListError.Contains("Steam's file", StringComparison.Ordinal));
                Assert.Equal(ownRowDamaged, c.Shell.AccountListError.Contains('1'));

                // The banner is stored text, so changing language must rebuild it.
                var was = Strings.Current;
                Alone.SetLanguageQuietly(AppLanguage.Arabic);
                try
                {
                    c.Shell.RefreshLanguage();
                    Assert.Equal(Strings.Get(headline), c.Shell.AccountListErrorTitle);
                    Assert.Contains(c.Shell.AccountListErrorTitle, ch => ch is >= '\u0600' and <= '\u06FF');
                    if (ownRowDamaged)
                        Assert.Contains(string.Format(Strings.Culture, Strings.Get("Accounts.UnreadableRows"), 1),
                            c.Shell.AccountListError, StringComparison.Ordinal);
                }
                finally { Alone.SetLanguageQuietly(was); }
            },
            seedUnder: s =>
            {
                s.Save(ShellHarness.Record(1111, "acct-1111", "Fine"));
                s.Save(ShellHarness.Record(2222, "acct-2222", "Damaged"));
            },
            tamperWith: !ownRowDamaged ? null : path =>
            {
                using var raw = new SqliteConnection($"Data Source={path}");
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "UPDATE accounts SET created = 'not a date' WHERE account_name = 'acct-2222'";
                Assert.Equal(1, cmd.ExecuteNonQuery());
            });
}
