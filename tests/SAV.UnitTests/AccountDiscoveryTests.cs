using SAV.Core;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// When the five-second poll must rebuild the list rather than re-colour it.
/// Round 13 on the real machine: an account added in Steam's own sign-in
/// window stayed missing for three minutes and SAV showed nobody active.
/// </summary>
public class AccountDiscoveryTests
{
    // Synthetic AccountIDs only.
    private static SteamAccountInfo Session(uint accountId) => new()
    {
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = "acct-" + accountId,
        RememberPassword = true,
    };

    private static HashSet<uint> Listed(params uint[] ids) => [.. ids];

    [Fact]
    public void An_account_Steam_remembers_that_the_list_was_not_built_from_is_new()
    {
        Assert.True(AccountDiscovery.HasUnlistedAccount(
            Listed(1111, 2222), [Session(1111), Session(2222), Session(3333)], readError: null));
    }

    [Fact]
    public void The_same_accounts_in_a_different_order_are_not_new()
    {
        // Steam rewrites loginusers.vdf in a different order around each
        // logon -- measured in round 4 -- so order must not matter.
        Assert.False(AccountDiscovery.HasUnlistedAccount(
            Listed(1111, 2222, 3333), [Session(3333), Session(1111), Session(2222)], readError: null));
    }

    [Fact]
    public void An_account_Steam_has_dropped_does_not_trigger_a_rebuild()
    {
        // Removals are deliberately ignored: a torn read can drop identifiers
        // but never invent one, and a rebuild on a torn read would show the
        // missing accounts as forgotten.
        Assert.False(AccountDiscovery.HasUnlistedAccount(
            Listed(1111, 2222, 3333), [Session(1111)], readError: null));
    }

    [Fact]
    public void A_read_that_failed_is_not_evidence_of_anything()
    {
        Assert.False(AccountDiscovery.HasUnlistedAccount(
            Listed(1111), [Session(1111), Session(2222)], readError: "could not read"));
    }

    [Fact]
    public void An_invalid_identity_is_ignored()
    {
        // AccountID 0 is "nobody"; it must not rebuild the list every poll.
        Assert.False(AccountDiscovery.HasUnlistedAccount(
            Listed(1111), [Session(1111), Session(0)], readError: null));
    }

    [Fact]
    public void A_list_built_from_nothing_finds_every_account_new()
    {
        // The first refresh could not read Steam; once it can, the poll must
        // recover rather than wait for the user to press Refresh.
        Assert.True(AccountDiscovery.HasUnlistedAccount(
            Listed(), [Session(1111)], readError: null));
    }
}
