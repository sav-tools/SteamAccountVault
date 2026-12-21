using CommunityToolkit.Mvvm.ComponentModel;
using SAV.Core;
using SAV.Localization;

namespace SAV.Desktop.ViewModels;

/// <summary>One account as the list and card views show it.</summary>
public sealed partial class AccountItemViewModel : ObservableObject
{
    [ObservableProperty] private bool _isActive;

    /// <summary>
    /// Steam signed this account in OFFLINE and SAV has Steam's own evidence
    /// of it. Set by the same poll that sets <see cref="IsActive"/>.
    /// </summary>
    [ObservableProperty] private bool _isActiveOffline;

    /// <summary>
    /// Steam was pointed at this account and is running, but nothing confirms
    /// it is active. Drives <see cref="AccountDisplayStatus.Unverified"/>.
    /// </summary>
    [ObservableProperty] private bool _isSelectedButUnconfirmed;
    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty] private bool _isSwitching;

    /// <summary>
    /// The live session Steam remembers, or <c>null</c> when Steam no longer
    /// remembers this account.
    ///
    /// <para>This was <c>required</c> and non-nullable, which meant the list
    /// could only ever show accounts Steam currently remembers. A record whose
    /// session Steam had dropped — a token rejected or revoked, which Steam's
    /// own logs show happening without warning — simply vanished from the
    /// interface, taking the user's alias, group and notes with it. The data
    /// was never lost, but it was unreachable, and a record you cannot see is
    /// a record you cannot manage.</para>
    ///
    /// <para>At least one of <see cref="Steam"/> and <see cref="Record"/> is
    /// always present. An item with neither would describe nothing.</para>
    /// </summary>
    public SteamAccountInfo? Steam { get; init; }

    /// <summary>
    /// Settable so an edit can be shown the instant it reaches storage,
    /// without rebuilding the whole list and losing the user's scroll
    /// position and selection. Always follow an assignment with
    /// <see cref="RaiseRecordChanged"/>, or the card keeps the old alias.
    /// </summary>
    public AccountRecord? Record { get; set; }

    /// <summary>
    /// Prefers Steam's identity, falls back to the stored one. Default (an
    /// AccountId of zero, which <see cref="SteamIdentity"/> defines as "no
    /// account") when a record was saved before it was ever matched.
    /// </summary>
    public SteamIdentity Identity => Steam?.Identity ?? Record?.Identity ?? default;

    public string AccountName => Steam?.AccountName ?? Record?.AccountName ?? "";

    public string DisplayName =>
        Record?.Alias ?? Steam?.PersonaName ?? Steam?.AccountName ?? AccountName;

    public string? Group => Record?.Group;
    public string? Notes => Record?.Notes;
    public bool IsArchived => Record?.Archived ?? false;

    /// <summary>Steam lists no session for this row, so there is nothing to switch to.</summary>
    public bool HasNoSession => Steam is null;

    /// <summary>
    /// True when a stored record names a Steam account that Steam no longer
    /// lists: "Previously Remembered". Since 1.0.1 this excludes records that
    /// never named an account at all -- see <see cref="IsUnlinked"/>.
    /// </summary>
    public bool IsForgottenBySteam => Steam is null && Record is { IsLinked: true };

    /// <summary>
    /// A stored record that names no Steam account. Offered "Link..." and
    /// "Delete..." rather than "Open Steam to sign in": signing in to Steam
    /// cannot reach a record that does not say which account it is.
    /// </summary>
    public bool IsUnlinked => Steam is null && Record is { IsLinked: false };

    /// <summary>
    /// True when this row's own alias, group and notes could not be
    /// decrypted, so what is shown is a placeholder rather than what the user
    /// typed.
    ///
    /// <para>The row has to say so. Otherwise it looks like an ordinary
    /// account that has simply lost its name and notes, and the obvious
    /// response -- type them in again -- is refused by the store with no
    /// explanation the user can act on. The record itself is intact and
    /// encrypted; only this Windows account cannot open it.</para>
    /// </summary>
    public bool IsLocked => Record?.ProtectedFieldsUnreadable ?? false;

    public string Handle => Identity.Handle;

    /// <summary>
    /// The handle wrapped in Unicode isolates for display. Without them the
    /// leading "..." of "...1234" jumps to the other side inside a right-to-left
    /// paragraph, because bidi resolves neutral punctuation by context. The
    /// plain <see cref="Handle"/> stays clean for logs and diagnostics.
    /// </summary>
    public string HandleDisplay => '⁦' + Identity.Handle + '⁩';

    /// <summary>Full SteamID64. Shown in the user's own UI for their own accounts; never written to logs or exports.</summary>
    public string SteamId64 => Identity.AccountId == 0 ? "" : Identity.SteamId64.ToString();

    /// <summary>
    /// Steam's own last-seen time while it remembers the account; afterwards
    /// the last sign-in SAV itself verified, which is the only date left once
    /// Steam has dropped the session.
    /// </summary>
    public DateTimeOffset? LastSeen => Steam?.LastSeen ?? Record?.LastVerifiedLogin;

    public string LastSeenText => LastSeen is null
        ? Strings.Get("Common.Never")
        : LastSeen.Value.ToLocalTime().ToString("g", Strings.Culture);

    /// <summary>
    /// Deliberately conservative, and the reason there is no "Ready" here.
    ///
    /// The reference design shows a "Ready Accounts" count, but SAV cannot
    /// honestly produce it: whether a remembered account still has a valid
    /// session is only knowable by trying. Steam's own logs on this machine show
    /// a token being rejected and cleared with no warning. So an account Steam
    /// remembers is reported as <i>Remembered</i>, never as <i>Ready</i>, and
    /// the brief's own wording — "Ready, only when reliably verifiable" — is
    /// what this follows.
    /// </summary>
    public AccountDisplayStatus Status => AccountStatusRule.Decide(
        isSwitching: IsSwitching,
        isActive: IsActive,
        isArchived: IsArchived,
        hasSteamSession: Steam is not null,
        hasRecord: Record is not null,
        wantsOfflineMode: Steam?.WantsOfflineMode ?? false,
        rememberPassword: Steam?.RememberPassword ?? false,
        recordIsLinked: Record?.IsLinked ?? false,
        isActiveOffline: IsActiveOffline,
        isSelectedButUnconfirmed: IsSelectedButUnconfirmed);

    /// <summary>
    /// What Steam says about this account, with the user's filing decision
    /// taken out of it. The status filter asks this; the card shows
    /// <see cref="Status"/>.
    ///
    /// <para>They have to be two values. Archiving an account collapsed its
    /// status to Archived, which then answered questions it had no business
    /// answering: an archived remembered account vanished from the Remembered
    /// filter, and one Steam had forgotten could not be reached through
    /// Previously Remembered even with the archived toggle on -- while the
    /// metric tile next to that filter went on counting it.</para>
    /// </summary>
    public AccountDisplayStatus StatusIgnoringArchive => AccountStatusRule.Decide(
        isSwitching: IsSwitching,
        isActive: IsActive,
        isArchived: false,
        hasSteamSession: Steam is not null,
        hasRecord: Record is not null,
        wantsOfflineMode: Steam?.WantsOfflineMode ?? false,
        rememberPassword: Steam?.RememberPassword ?? false,
        recordIsLinked: Record?.IsLinked ?? false,
        isActiveOffline: IsActiveOffline,
        isSelectedButUnconfirmed: IsSelectedButUnconfirmed);

    public string StatusText => Status switch
    {
        AccountDisplayStatus.Active => Strings.Get("Status.Active"),
        AccountDisplayStatus.ActiveOffline => Strings.Get("Status.ActiveOffline"),
        AccountDisplayStatus.Unverified => Strings.Get("Status.Unverified"),
        AccountDisplayStatus.Remembered => Strings.Get("Status.Remembered"),
        AccountDisplayStatus.StartsOffline => Strings.Get("Status.Offline"),
        AccountDisplayStatus.AuthenticationRequired => Strings.Get("Status.AuthRequired"),
        AccountDisplayStatus.Switching => Strings.Get("Status.Switching"),
        AccountDisplayStatus.PreviouslyRemembered => Strings.Get("Status.PreviouslyRemembered"),
        AccountDisplayStatus.Unlinked => Strings.Get("Status.Unlinked"),
        AccountDisplayStatus.Archived => Strings.Get("Status.Archived"),
        _ => Strings.Get("Status.Unknown"),
    };

    /// <summary>
    /// True when SAV can actually attempt a switch. Steam must still remember
    /// the account: with no session there is nothing to switch to, and the
    /// card offers signing in through the official client instead.
    /// </summary>
    public bool CanSwitch =>
        AccountStatusRule.CanSwitch(Steam is not null, IsActive, IsActiveOffline);

    /// <summary>
    /// Active by either route. The card, compact row and table row highlights
    /// all triggered on <see cref="IsActive"/> alone, so during a verified
    /// offline session the status chip said "Active - Offline" while the card
    /// itself got no border and no background -- the one row the user is
    /// looking for was the one that did not stand out.
    /// </summary>
    public bool IsAnyActive => IsActive || IsActiveOffline;

    public string StatusColor => Status switch
    {
        AccountDisplayStatus.Active => "#35C759",
        // Green, because it IS active, but a cooler one: the session is real
        // and confirmed while nothing needing the network works in it.
        AccountDisplayStatus.ActiveOffline => "#4FB38A",
        // Amber, like AuthenticationRequired, because both mean "SAV cannot
        // vouch for this" -- but the WORDS differ, which is what the brief
        // asked for. Nothing is necessarily wrong here.
        AccountDisplayStatus.Unverified => "#D9A441",
        AccountDisplayStatus.Remembered => "#2F8FF0",
        AccountDisplayStatus.StartsOffline => "#8FA6C6",
        AccountDisplayStatus.AuthenticationRequired => "#F0B232",
        AccountDisplayStatus.Switching => "#49B2FF",
        AccountDisplayStatus.PreviouslyRemembered => "#9A7BD0",
        // Neutral grey: nothing is wrong with Steam and nothing is lost. The
        // record is waiting for the user to say which account it belongs to.
        AccountDisplayStatus.Unlinked => "#8A94A6",
        AccountDisplayStatus.Archived => "#7A8699",
        _ => "#61779B",
    };

    /// <summary>Initials for the avatar placeholder until a real avatar is available.</summary>
    public string Initials
    {
        get
        {
            var name = DisplayName.Trim();
            if (name.Length == 0) return "?";
            var parts = name.Split([' ', '_', '-', '.'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2
                ? string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]))
                : char.ToUpperInvariant(name[0]).ToString();
        }
    }

    /// <summary>
    /// The user's chosen colour when they have set one, otherwise a stable
    /// colour derived from the account so cards stay distinguishable.
    /// Falls back to the alias when there is no identity to derive from, so a
    /// record Steam has forgotten does not all share one colour.
    /// </summary>
    public string AvatarColor
    {
        get
        {
            if (Record?.Color is { Length: > 0 } chosen) return chosen;

            string[] palette = ["#2F8FF0", "#7C5CFF", "#18A999", "#E0724A", "#C44D9B", "#3FA7D6", "#D8A23C", "#5B8DEF"];
            var seed = Identity.AccountId != 0 ? Identity.AccountId : Hash(DisplayName);
            return palette[(int)(seed % (uint)palette.Length)];
        }
    }

    /// <summary>
    /// FNV-1a over the name's UTF-16 code units.
    ///
    /// <para>Written out rather than calling <c>string.GetHashCode</c> because
    /// .NET randomises string hashing per process: the colour was documented
    /// as stable and changed on every launch. <c>Math.Abs</c> is gone with it
    /// -- <c>Math.Abs(int.MinValue)</c> throws, and it was inside a property
    /// getter that WPF calls while laying out a card, so one unlucky name
    /// would have taken the window down.</para>
    /// </summary>
    private static uint Hash(string value)
    {
        var hash = 2166136261u;
        foreach (var c in value)
        {
            hash ^= c;
            hash *= 16777619u;
        }
        return hash;
    }

    public void RaiseLanguageChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(LastSeenText));
    }

    /// <summary>
    /// Called after the stored record changes, so an edit shows immediately
    /// instead of waiting for the next full refresh. Every display property
    /// that reads <see cref="Record"/> must be listed here; the alias, group
    /// and colour are all derived, not stored on this object.
    /// </summary>
    public void RaiseRecordChanged()
    {
        OnPropertyChanged(nameof(Record));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Group));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(IsArchived));
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(IsForgottenBySteam));
        OnPropertyChanged(nameof(IsUnlinked));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(AvatarColor));
        OnPropertyChanged(nameof(LastSeen));
        OnPropertyChanged(nameof(LastSeenText));
        RaiseStatus();
    }

    partial void OnIsActiveChanged(bool value) => RaiseStatus();
    partial void OnIsSwitchingChanged(bool value) => RaiseStatus();
    partial void OnIsActiveOfflineChanged(bool value) => RaiseStatus();
    partial void OnIsSelectedButUnconfirmedChanged(bool value) => RaiseStatus();

    private void RaiseStatus()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColor));

        // CanSwitch belongs here because Refresh sets IsActive in place on the
        // existing items rather than rebuilding them. The Switch buttons used
        // to bind to IsActive through a converter, which notified itself; a
        // computed property does not, so without this the card that just
        // became active would keep offering a switch to itself and the one
        // the user switched away from would stay disabled.
        OnPropertyChanged(nameof(CanSwitch));
        OnPropertyChanged(nameof(IsAnyActive));
    }
}
