using System.Text;
using System.Text.RegularExpressions;
using SAV.Core;

namespace SAV.Diagnostics;

/// <summary>
/// Builds the sanitised diagnostic report shown in the Diagnostics dashboard and
/// offered for export.
///
/// <para>Two rules govern this type, and both are enforced by tests:</para>
/// <list type="number">
///   <item>It never contains an authentication secret. It has no access to one:
///   nothing here reads <c>ssfn*</c>, token stores or process memory.</item>
///   <item>It never contains a full account identifier. In-memory types such as
///   <see cref="VerificationObservation"/> legitimately hold a raw 32-bit
///   AccountID, because the verifier needs to compare it — but the moment that
///   data crosses the export boundary it is reduced to a last-four handle. A
///   redaction pass then runs over the finished text as a backstop, so a future
///   field added carelessly still cannot leak.</item>
/// </list>
/// </summary>
public static partial class DiagnosticReport
{
    public sealed record Input
    {
        public required SteamInstallInfo Install { get; init; }
        public required SteamActiveState ActiveState { get; init; }
        public required int SteamProcessCount { get; init; }
        public required int HelperProcessCount { get; init; }
        public required uint RunningAppId { get; init; }
        public required IReadOnlyList<SteamAccountInfo> Accounts { get; init; }
        public SwitchReport? LastSwitch { get; init; }
        public IReadOnlyList<string> RecentErrors { get; init; } = [];
        public string? DatabaseHealth { get; init; }
    }

    public static string Build(Input input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sb = new StringBuilder();

        sb.AppendLine("Steam Account Vault — diagnostic report");
        sb.AppendLine($"generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("Account identifiers are reduced to the last four digits. This report");
        sb.AppendLine("contains no password, token, cookie or other authentication material.");
        sb.AppendLine();

        sb.AppendLine("[steam]");
        sb.AppendLine($"  installed        : {input.Install.Found}");
        sb.AppendLine($"  executable found : {input.Install.ExecutableExists}");
        sb.AppendLine($"  bootstrapper     : {input.Install.BootstrapperVersion ?? "unknown"}");
        sb.AppendLine($"  client build     : {input.Install.ClientBuild ?? "unknown"}");
        sb.AppendLine($"  processes        : steam={input.SteamProcessCount} helpers={input.HelperProcessCount}");
        sb.AppendLine($"  running app id   : {input.RunningAppId}");
        sb.AppendLine();

        sb.AppendLine("[active account]");
        sb.AppendLine($"  state   : {input.ActiveState.Kind}");
        sb.AppendLine($"  account : {input.ActiveState.Identity?.Handle ?? "none"}");
        sb.AppendLine();

        sb.AppendLine($"[accounts] count={input.Accounts.Count}");
        foreach (var a in input.Accounts)
        {
            sb.AppendLine($"  {a.Identity.Handle}  autoLogin={(a.AutoLogin ? 1 : 0)}"
                          + $"  remember={(a.RememberPassword ? 1 : 0)}"
                          + $"  offlineMode={(a.WantsOfflineMode ? 1 : 0)}"
                          + $"  lastSeen={a.LastSeen?.ToString("yyyy-MM-dd HH:mm") ?? "unknown"}");
        }
        sb.AppendLine();

        sb.AppendLine("[last switch]");
        if (input.LastSwitch is null)
        {
            sb.AppendLine("  none in this session");
        }
        else
        {
            var s = input.LastSwitch;
            sb.AppendLine($"  outcome        : {s.Outcome}");
            // A dry run touched nothing. Reporting one without saying so would
            // have a reader interpreting an inert rehearsal as a real attempt.
            sb.AppendLine($"  dry run        : {s.DryRun}");
            // VerifiedActive means "signed in and active ONLINE". Printed
            // alone it reads as False beside outcome OfflineSessionVerified,
            // which looks like a contradiction. Print both senses.
            sb.AppendLine($"  verified online: {s.VerifiedActive}");
            sb.AppendLine($"  verified offline: {s.VerifiedOfflineSession}");

            // What an offline verdict actually rests on. Without this the
            // report asserted a verified offline session and showed nothing
            // behind it, while the [active account] section above printed
            // "NotSignedIn / none" -- which reads as a contradiction unless
            // you already know ActiveUser cannot speak for an offline session.
            if (s.OfflineSignInAt is { } at)
            {
                sb.AppendLine(
                    $"  offline sign-in: Steam recorded a login at {at.ToUniversalTime():u} "
                    + "(ActiveUser stays 0 for an offline session, so this is the evidence)");
            }
            sb.AppendLine($"  target         : {s.Target?.Handle ?? "none"}");
            sb.AppendLine($"  target offline : {s.TargetWantsOfflineMode}");
            sb.AppendLine($"  stages         : {string.Join(" -> ", s.Stages)}");
            if (s.Observations.Count > 0)
            {
                sb.AppendLine("  verification trail (t, account, pid, running, trusted):");
                foreach (var o in s.Observations)
                {
                    // The raw AccountID never reaches the export: only a handle.
                    var handle = o.ActiveAccountId == 0
                        ? "none"
                        : SteamIdentity.FromAccountId(o.ActiveAccountId).Handle;
                    sb.AppendLine($"    t={o.Elapsed.TotalSeconds,6:F1}  {handle,-8}"
                                  + $"  pid={o.ProcessId,-7}  running={o.SteamRunning,-5}  trusted={o.TrustedReading}");
                }
            }
        }
        sb.AppendLine();

        sb.AppendLine($"[database] {input.DatabaseHealth ?? "not checked"}");
        sb.AppendLine();
        sb.AppendLine($"[recent errors] count={input.RecentErrors.Count}");
        foreach (var e in input.RecentErrors) sb.AppendLine($"  {e}");

        // Backstop: redact unambiguous identifier shapes, plus the specific
        // AccountIDs this report knows about, so a field added later without
        // thought still cannot leak them.
        var known = input.Accounts.Select(a => a.Identity.AccountId).ToList();
        if (input.ActiveState.Identity is { } active) known.Add(active.AccountId);
        if (input.LastSwitch?.Target is { } target) known.Add(target.AccountId);
        foreach (var o in input.LastSwitch?.Observations ?? []) known.Add(o.ActiveAccountId);
        return Redact(sb.ToString(), known);
    }

    /// <summary>
    /// Defence in depth over finished report text. Masking at the source is the
    /// primary control; this catches a field added later without thought.
    ///
    /// <para>Deliberately precise rather than blunt. It replaces:</para>
    /// <list type="bullet">
    ///   <item>full SteamID64s, which are unambiguous (<c>7656119</c> + 10 digits);</item>
    ///   <item>only the specific AccountIDs the caller names.</item>
    /// </list>
    ///
    /// <para>An earlier version redacted <i>any</i> 9-10 digit run as a possible
    /// AccountID. That destroyed legitimate data — it ate the Steam client build
    /// number, which is exactly the field a diagnostic report exists to show, and
    /// would have eaten Unix timestamps too. A redaction rule that silently
    /// corrupts the report is worse than no backstop, because it hides the very
    /// information someone is reading the report to find.</para>
    /// </summary>
    public static string Redact(string text, IEnumerable<uint>? knownAccountIds = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        text = SteamId64Regex().Replace(text, m =>
            m.Value == SteamIdentity.SteamId64Base.ToString() ? m.Value : "..." + m.Value[^4..]);

        foreach (var accountId in (knownAccountIds ?? []).Distinct().Where(id => id != 0))
        {
            text = Regex.Replace(text, $@"(?<!\d){accountId}(?!\d)",
                SteamIdentity.FromAccountId(accountId).Handle);
        }
        return text;
    }

    [GeneratedRegex(@"(?<!\d)7656119\d{10}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex SteamId64Regex();
}
