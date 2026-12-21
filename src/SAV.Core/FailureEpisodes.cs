namespace SAV.Core;

/// <summary>
/// Decides whether SAV should restart its background poll after a handled
/// failure, or give up on it for the rest of the session.
///
/// <para>This lived as four fields and six lines inside <c>App.xaml.cs</c>, and
/// the reason it is a class now is the same reason
/// <c>StartupRecoveryPolicy</c> is one. That file's own comment records the
/// lesson: the recovery defect lived at a junction no test could reach, because
/// the decision was embedded in a WPF class the unit tests cannot reference.
/// This decision has three interacting pieces of state, a latch, and a time
/// window -- and it was in exactly the same position. Splitting it out is the
/// structural fix, not a tidying exercise.</para>
///
/// <para>The clock is a parameter rather than a call to
/// <see cref="DateTime.UtcNow"/>, because the two-minute window is the part
/// most easily got wrong and the part that cannot be tested at all if the type
/// reads the clock itself.</para>
/// </summary>
public sealed class FailureEpisodes
{
    /// <summary>
    /// How many handled failures before SAV stops restarting the background
    /// poll. Low on purpose: three dialogs is already more than enough to tell
    /// the user something is persistently wrong.
    /// </summary>
    public const int MaxBeforeGivingUp = 3;

    /// <summary>
    /// How long SAV waits before treating a failure as a new episode rather
    /// than a continuation of the last one.
    ///
    /// <para>The give-up limit exists to stop SAV dialoguing the user every
    /// five seconds over a repeating fault. It should not accumulate across
    /// three unrelated faults an hour apart and then quietly stop checking
    /// which account is signed in for the rest of the session. The poll runs
    /// every five seconds, so a quiet window of this length is around two dozen
    /// clean polls.</para>
    /// </summary>
    public static readonly TimeSpan EpisodeWindow = TimeSpan.FromMinutes(2);

    private int _failures;
    private DateTime _lastUtc = DateTime.MinValue;
    private bool _gaveUp;

    /// <summary>
    /// True once SAV has stopped restarting the background poll. It never goes
    /// back to false: the dialog the user read says to restart SAV, and this is
    /// what keeps that true.
    /// </summary>
    public bool GaveUp => _gaveUp;

    /// <summary>How many failures count toward the current episode.</summary>
    public int FailuresInEpisode => _failures;

    /// <summary>
    /// Records one handled failure and answers whether the poll should resume.
    ///
    /// <para>The quiet-window reset must not undo the give-up, which is why the
    /// whole body is behind the latch. Once the poll is stopped there are no
    /// clean polls left to earn a reset with, so a fault arriving two minutes
    /// later would restart the poll and clear the banner -- contradicting the
    /// "Restart SAV to resume checking" the user was just told, and walking
    /// straight back into the fault that stopped it, for two more dialogs.
    /// Given up means given up until SAV is restarted, which is what the
    /// message says.</para>
    /// </summary>
    /// <param name="nowUtc">The current time, passed in so it can be tested.</param>
    public bool ShouldResume(DateTime nowUtc)
    {
        if (_gaveUp) return false;

        if (nowUtc - _lastUtc > EpisodeWindow) _failures = 0;
        _lastUtc = nowUtc;

        _failures++;
        _gaveUp = _failures >= MaxBeforeGivingUp;

        return !_gaveUp;
    }
}
