namespace SAV.Core;

/// <summary>
/// What SAV tells the user about one account's availability.
///
/// <para>This lives in <c>SAV.Core</c> rather than beside the view model it
/// serves, for the reason written into this repository's rules: logic in the
/// WPF project has no automated coverage, and a defect was already shipped
/// that way. The decision is a pure function of five facts, so it is tested
/// directly and the view model is left with nothing but a property.</para>
/// </summary>
public enum AccountDisplayStatus
{
    Unknown = 0,

    /// <summary>Signed in and active ONLINE, confirmed from <c>ActiveUser</c>.</summary>
    Active,

    /// <summary>
    /// Signed in and active OFFLINE: Steam logged this account in with no
    /// network, confirmed from Steam's own login record.
    ///
    /// <para>Separate from <see cref="Active"/> because the two differ in what
    /// works, not just in wording -- nothing needing the internet is available
    /// in an offline session -- and separate from <see cref="StartsOffline"/>,
    /// which is a PREFERENCE ("this account starts offline") rather than a
    /// statement about right now.</para>
    /// </summary>
    ActiveOffline,

    Remembered,
    StartsOffline,
    AuthenticationRequired,
    Switching,


    /// <summary>
    /// SAV holds a record for this account but Steam no longer lists it.
    /// Switching is impossible until the user signs in through the official
    /// client; their alias, group, notes and favourite are all still here.
    /// </summary>
    PreviouslyRemembered,

    /// <summary>
    /// Steam was pointed at this account and is running, but SAV cannot
    /// confirm it is the active one -- neither <c>ActiveUser</c> nor Steam's
    /// login record names it.
    ///
    /// <para>This is the honest middle state, and it must stay visible rather
    /// than being rounded up to <see cref="Active"/> or down to
    /// <see cref="AuthenticationRequired"/>. It is not a failure: Steam may be
    /// mid-start, or showing its account picker. Saying "unverified" is the
    /// whole point of this project.</para>
    /// </summary>
    Unverified,

    /// <summary>The user filed this account away. Still stored, still editable.</summary>
    Archived,

    /// <summary>
    /// A record SAV holds that names no Steam account at all -- no AccountID
    /// and no Steam login name. Steam has never been shown to remember it,
    /// so it is not "Previously Remembered"; it is a label waiting to be
    /// linked to an account, merged into one, or deleted.
    ///
    /// <para>Added in 1.0.1, last in the enumeration so no existing value
    /// moves. Before it existed, records imported from the old preview were
    /// shown as Previously Remembered, which read as Steam having evicted
    /// two sessions when it had lost nothing.</para>
    /// </summary>
    Unlinked,
}

/// <summary>The rule that turns what is known about an account into a status.</summary>
public static class AccountStatusRule
{
    /// <summary>
    /// Decides the status.
    ///
    /// <para>Order is the whole of the logic, so it is stated plainly:</para>
    /// <list type="number">
    /// <item>A switch in progress outranks everything; it is about to change.</item>
    /// <item>The active account next — a fact, not an inference.</item>
    /// <item>Then the user's own filing decision. They put this away, so that
    /// is what the list should say, whatever Steam currently reports.</item>
    /// <item>Then whether Steam remembers it at all. No session means SAV
    /// cannot even attempt a switch, which is a different thing from Steam
    /// having one but wanting a password.</item>
    /// <item>Only then Steam's own flags.</item>
    /// </list>
    ///
    /// <para>There is deliberately no "Ready". Whether a remembered session is
    /// still valid is only knowable by trying it: Steam's logs on the
    /// development machine show a token being rejected and cleared with no
    /// warning. So a remembered account is reported as <c>Remembered</c> and
    /// never as ready, which is what the brief's "only when reliably
    /// verifiable" requires.</para>
    /// </summary>
    /// <param name="hasSteamSession">Steam currently lists this account.</param>
    /// <param name="hasRecord">SAV has stored details for it.</param>
    /// <param name="recordIsLinked">
    /// The stored record names a Steam account (<see cref="AccountRecord.IsLinked"/>).
    /// Required, with no default: a default of true would quietly restore the
    /// 1.0.0 behaviour for any caller that forgot it, and a default of false
    /// would call every forgotten account unlinked. Only consulted when Steam
    /// does not list the account.
    /// </param>
    public static AccountDisplayStatus Decide(
        bool isSwitching,
        bool isActive,
        bool isArchived,
        bool hasSteamSession,
        bool hasRecord,
        bool wantsOfflineMode,
        bool rememberPassword,
        bool recordIsLinked,
        bool isActiveOffline = false,
        bool isSelectedButUnconfirmed = false)
    {
        if (isSwitching) return AccountDisplayStatus.Switching;

        // Both active states require a live Steam session. Without this,
        // Decide(hasSteamSession: false, isActiveOffline: true) returned
        // ActiveOffline for an account Steam has forgotten -- which would
        // also have re-enabled its Switch button. It was unreachable only
        // because ApplyLiveSignals checks `row.Steam is not null`, i.e. the
        // guard this rule's own test comment claims is here was living in
        // the WPF layer, where nothing watches it.
        if (hasSteamSession)
        {
            if (isActive) return AccountDisplayStatus.Active;

            // Below Active so a genuine ActiveUser match always wins: if
            // Steam says this account is signed in online, that is the
            // better fact.
            if (isActiveOffline) return AccountDisplayStatus.ActiveOffline;
        }

        if (isArchived) return AccountDisplayStatus.Archived;

        if (!hasSteamSession)
        {
            // Previously Remembered is a claim about Steam's past: that it
            // once listed this account. The only evidence SAV can hold for
            // that is an identity copied from Steam's own files. A record
            // without one was never matched to anything, so saying Steam
            // "forgot" it is a statement with nothing behind it.
            if (!hasRecord) return AccountDisplayStatus.Unknown;
            return recordIsLinked
                ? AccountDisplayStatus.PreviouslyRemembered
                : AccountDisplayStatus.Unlinked;
        }

        // Above the flags below, because those describe a PREFERENCE while
        // this describes the session happening now. An account Steam was
        // pointed at but that nothing confirms is reported as unverified
        // rather than as whatever its flags would otherwise suggest.
        if (isSelectedButUnconfirmed) return AccountDisplayStatus.Unverified;

        if (wantsOfflineMode) return AccountDisplayStatus.StartsOffline;

        return rememberPassword
            ? AccountDisplayStatus.Remembered
            : AccountDisplayStatus.AuthenticationRequired;
    }

    /// <summary>
    /// Whether SAV can attempt a switch. Steam must still remember the
    /// account and it must not already be the active one. A card that offers
    /// a button which cannot work is worse than one that explains why.
    /// </summary>
    public static bool CanSwitch(bool hasSteamSession, bool isActive, bool isActiveOffline = false) =>
        hasSteamSession && !isActive && !isActiveOffline;

    /// <summary>
    /// Whether an account should appear given the current filters.
    ///
    /// <para>Archived accounts are filed away, not deleted, so they are hidden
    /// until asked for — but never hidden from a search. Someone typing a name
    /// is looking for that account, and silently omitting it would read as SAV
    /// having lost it, which is the impression this whole feature exists to
    /// prevent.</para>
    /// </summary>
    /// <param name="statusIgnoringArchive">
    /// The same account's status as <see cref="Decide"/> reports it with
    /// <c>isArchived: false</c> -- what Steam says about the account, with the
    /// user's filing decision taken out.
    /// </param>
    public static bool Matches(
        string displayName,
        string accountName,
        string? group,
        string? notes,
        AccountDisplayStatus statusIgnoringArchive,
        AccountDisplayStatus? statusFilter,
        bool isArchived,
        bool showArchived,
        string? search)
    {
        // Two questions, not one. "Archived" asks about the user's filing
        // decision; every other choice asks what Steam reports about the
        // account. Folding both into one value meant archiving collapsed the
        // status to Archived and the two questions started answering each
        // other: an archived account that was REMEMBERED fell out of the
        // Remembered filter, an archived account Steam had FORGOTTEN could not
        // be reached through Previously Remembered even with the toggle on
        // (while the metric tile beside the filter still counted it), and an
        // archived account the user was SIGNED IN TO had status Active, so the
        // Archived choice missed it too -- no filter in the interface could
        // show that row while the header named it as the active account.
        if (statusFilter is { } wanted)
        {
            var ok = wanted == AccountDisplayStatus.Archived
                ? isArchived
                : statusIgnoringArchive == wanted;
            if (!ok) return false;
        }

        var searching = !string.IsNullOrWhiteSpace(search);

        // Filtering the list down to archived accounts is asking to see them,
        // so it implies the toggle. The status filter and the toggle used to
        // be applied separately, which meant choosing "Archived" and leaving
        // "Show archived" off -- the obvious thing to do -- produced an empty
        // list: the first test passed every archived account and the second
        // then hid every one of them.
        var wantsArchived = showArchived || statusFilter == AccountDisplayStatus.Archived;

        if (isArchived && !wantsArchived && !searching) return false;
        if (!searching) return true;

        var q = search!.Trim();
        return displayName.Contains(q, StringComparison.OrdinalIgnoreCase)
               || accountName.Contains(q, StringComparison.OrdinalIgnoreCase)
               || (group?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
               || (notes?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
