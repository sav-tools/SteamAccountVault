using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The rule behind <c>GetSteamStartedAt</c>, which had no test of any kind.
///
/// <para>Every offline verification is dated against this value, and the
/// mock reduced the whole thing to one settable field, so the ten lines of
/// doc comment defending "earliest, not latest" were pinned by nothing. An
/// anchor that is too EARLY is the dangerous direction: it lets older login
/// records through, which is exactly how a stale record becomes a false
/// "verified offline session".</para>
/// </summary>
public class SteamProcessAnchorTests
{
    private const string Installed = @"C:\Program Files (x86)\Steam\steam.exe";
    private static readonly DateTimeOffset T = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset? Anchor(params (string? Path, DateTimeOffset Start)[] candidates) =>
        WindowsSteamAdapter.EarliestConfirmedClientStart(candidates, Installed);

    [Fact]
    public void Takes_the_earliest_among_the_real_client_processes()
    {
        // Steam runs more than one process from the same executable, and a
        // login timestamp must be newer than the one that could have written
        // it -- so the earliest of the genuine ones is the anchor.
        Assert.Equal(T, Anchor((Installed, T.AddSeconds(30)), (Installed, T)));
    }

    [Fact]
    public void Ignores_an_unrelated_process_that_merely_shares_the_name()
    {
        // The defect: GetProcessesByName matches on name alone, so a second
        // install or any binary called steam.exe dragged the anchor earlier
        // and let stale records pass. Here the impostor started an hour
        // before the real client.
        var anchor = Anchor(
            (@"D:\Games\steam.exe", T.AddHours(-1)),
            (Installed, T));

        Assert.Equal(T, anchor);
    }

    [Fact]
    public void Ignores_a_process_whose_path_cannot_be_read()
    {
        // Unreadable means unconfirmed, and an unconfirmed process can only
        // drag the anchor earlier. Dropped rather than trusted.
        Assert.Equal(T, Anchor((null, T.AddHours(-2)), (Installed, T)));
    }

    [Fact]
    public void Answers_nothing_when_no_process_can_be_confirmed()
    {
        // Declining is safe: the caller reports "could not tell".
        Assert.Null(Anchor((null, T), (@"D:\Games\steam.exe", T)));
        Assert.Null(Anchor());
    }

    [Fact]
    public void Matches_the_same_executable_written_differently()
    {
        // Case and a redundant path segment must not make the real client
        // look like an impostor, which would decline every verification.
        Assert.Equal(T, Anchor(
            (@"C:\Program Files (x86)\STEAM\steam.exe", T)));
        Assert.Equal(T, Anchor(
            (@"C:\Program Files (x86)\Steam\.\steam.exe", T)));
    }

    [Fact]
    public void Answers_nothing_when_the_install_is_unknown()
    {
        // With no install path there is nothing to confirm against, so every
        // candidate is unconfirmed.
        Assert.Null(WindowsSteamAdapter.EarliestConfirmedClientStart(
            [(Installed, T)], null));
        Assert.Null(WindowsSteamAdapter.EarliestConfirmedClientStart(
            [(Installed, T)], "   "));
    }
}
