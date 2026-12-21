using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The REAL VDF reader against hostile and damaged <c>loginusers.vdf</c>
/// files, driven through <see cref="WindowsSteamAdapter"/>'s install-path
/// override rather than a mock.
///
/// <para>This file exists because the offline verification now rests entirely
/// on the <c>Timestamp</c> field in that file, and the threat model names a
/// corrupted or hand-edited <c>loginusers.vdf</c> explicitly. Every test here
/// drives the shipping parser; a mock cannot see any of these defects.</para>
/// </summary>
public class LoginUsersRobustnessTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), "sav-vdf-" + Guid.NewGuid().ToString("N"));

    private WindowsSteamAdapter AdapterWith(string timestamp)
    {
        Directory.CreateDirectory(Path.Combine(_folder, "config"));
        File.WriteAllText(Path.Combine(_folder, "steam.exe"), "");
        File.WriteAllText(
            Path.Combine(_folder, "config", "loginusers.vdf"),
            $$"""
              "users"
              {
                  "76561197960270172"
                  {
                      "AccountName"       "acct-4444"
                      "PersonaName"       "P4444"
                      "RememberPassword"  "1"
                      "WantsOfflineMode"  "1"
                      "Timestamp"         "{{timestamp}}"
                  }
              }
              """);
        return new WindowsSteamAdapter(_folder);
    }

    [Theory]
    // long.TryParse accepts all of these; FromUnixTimeSeconds throws on them.
    [InlineData("99999999999999")]
    [InlineData("253402300800")]
    [InlineData("-99999999999999")]
    [InlineData("-62135596801")]
    public void An_out_of_range_timestamp_does_not_bring_the_reader_down(string timestamp)
    {
        // The defect: this threw ArgumentOutOfRangeException from inside the
        // account loop, which catches only FormatException, IOException and
        // UnauthorizedAccessException. ShellViewModel.Refresh is called from
        // its own constructor, so ONE corrupted Timestamp stopped SAV
        // starting -- every launch, naming no file.
        var accounts = AdapterWith(timestamp).GetRememberedAccounts();

        // The account still comes back; only its date is unknown.
        var account = Assert.Single(accounts);
        Assert.Equal(4444u, account.Identity.AccountId);
        Assert.Null(account.LastSeen);
        Assert.True(account.WantsOfflineMode);
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("")]
    [InlineData("12.5")]
    public void A_nonsense_timestamp_reads_as_unknown(string timestamp)
    {
        Assert.Null(Assert.Single(AdapterWith(timestamp).GetRememberedAccounts()).LastSeen);
    }

    [Fact]
    public void An_account_with_an_unreadable_date_can_never_be_named_as_active()
    {
        // The security-relevant consequence: a null LastSeen must drop out of
        // the evidence entirely, not sort as DateTimeOffset.MinValue or throw.
        var adapter = AdapterWith("99999999999999");

        Assert.Null(OfflineSessionEvidence.Identify(adapter));
    }

    [Fact]
    public void A_sane_timestamp_still_reads_back_exactly()
    {
        // The control. Without it the tests above would pass just as well
        // against a parser that returned null for everything.
        var when = DateTimeOffset.UtcNow.AddMinutes(-5);
        var adapter = AdapterWith(when.ToUnixTimeSeconds().ToString());

        var account = Assert.Single(adapter.GetRememberedAccounts());
        Assert.Equal(
            DateTimeOffset.FromUnixTimeSeconds(when.ToUnixTimeSeconds()),
            account.LastSeen);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }
}
