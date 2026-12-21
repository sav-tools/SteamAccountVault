using System.Globalization;
using System.IO;
using System.Windows;
using SAV.Infrastructure;
using SAV.Localization;
using SAV.Recovery;

namespace SAV.Desktop.Services;

/// <summary>
/// The dialogs for <see cref="StartupRecoveryPolicy"/>, which runs before the
/// account store is opened.
///
/// <para>The decision itself deliberately lives in SAV.Recovery rather than
/// here. A data-loss defect sat exactly at the junction between that decision
/// and the startup backup, and the junction was the one part no test could
/// reach, because the decision was embedded in this WPF class. What is left
/// here is wording and message boxes -- the part a test would not have caught
/// anything in anyway.</para>
///
/// <para>The engine's own <c>Explanation</c> text is English-only, and it is
/// shown verbatim in more places than this comment used to admit: the Unsafe,
/// Locked and corrupt-primary cases, the restore offer in
/// <see cref="AskRestore"/>, and <see cref="SayRestoreOutcome"/> after EVERY
/// restore, successful ones included. So an Arabic user who needs recovery sees
/// an English sentence at the moment it matters most. A real gap, recorded in
/// KNOWN_LIMITATIONS rather than papered over here -- which is also where a
/// fourth audit found the two documents disagreeing, because that file was
/// corrected and this comment, on the very class that does it, was not.</para>
/// </summary>
internal sealed class StartupRecovery : IRecoveryPrompt
{
    /// <summary>The backup companion for a given database path.</summary>
    public static string BackupPathFor(string databasePath) => databasePath + ".bak";

    /// <summary>
    /// Decides whether SAV should continue starting, and whether the startup
    /// backup may run.
    /// </summary>
    public static RecoveryDecision Proceed(string databasePath) =>
        StartupRecoveryPolicy.Decide(
            databasePath,
            BackupPathFor(databasePath),
            AccountStore.IsIntactDatabase,
            new StartupRecovery());

    public bool AskRestore(RecoveryAssessment assessment)
    {
        var detail = assessment.Explanation;
        if (!string.IsNullOrWhiteSpace(assessment.UserAction))
            detail += "\n\n" + assessment.UserAction;
        if (assessment.BackupTaken is { } taken)
            detail += "\n\n" + Strings.Get("Recovery.BackupTaken") + " " +
                      taken.ToLocalTime().ToString("g", Strings.Culture);

        return MessageBox.Show(
            $"{detail}\n\n{Strings.Get("Recovery.RestoreQuestion")}",
            Strings.Get("Recovery.Title"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.Yes) == MessageBoxResult.Yes;
    }

    public bool AskContinue(RecoveryAssessment assessment)
    {
        var detail = assessment.Explanation;
        if (!string.IsNullOrWhiteSpace(assessment.UserAction))
            detail += "\n\n" + assessment.UserAction;

        return MessageBox.Show(
            $"{detail}\n\n{Strings.Get("Recovery.ContinueQuestion")}",
            Strings.Get("Recovery.Title"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public void SayCheckFailed(Exception error) =>
        Warn($"{Strings.Get("Recovery.CheckFailed")}\n\n{error.GetType().Name}");

    public void SayRestoreFailed(Exception error) =>
        Warn($"{Strings.Get("Recovery.RestoreFailed")}\n\n{error.GetType().Name}");

    public void SayDeclined(RecoveryAssessment assessment, IReadOnlyList<KeptCopy> keptAside)
    {
        // Only the missing-primary case ends with a new empty file, so say so
        // only then. A corrupt primary is still sitting there, and claiming
        // otherwise would be the same comfortable inaccuracy that put a false
        // promise in this dialog to begin with: it used to end "you can restart
        // SAV and restore it at any time", which the code then made untrue.
        var message = assessment.State == RecoveryState.PrimaryMissingBackupPresent
            ? Strings.Get("Recovery.DeclinedMissing")
            : assessment.Explanation;

        // No copy is named when there was none to make. This used to say that
        // happens when "every file beside the database was itself unreadable",
        // which is the inverse of what the code does, and a re-verification
        // caught it. Judge treats a file it cannot OPEN as Unknown and keeps it
        // precisely because SAV cannot tell what is in it; the files it skips
        // are the ones it opened and the validator positively condemned. So an
        // empty list here means every neighbour was readable and worthless --
        // not that they were all unreadable.
        //
        // Worth correcting rather than deleting, because the inverted version
        // describes a policy that would throw away a good database held open by
        // another process, which is the single most expensive mistake available
        // in this file and the one Judge exists to prevent. A comment that
        // misstates it is how it gets reintroduced.
        if (keptAside.Count > 0) message += "\n\n" + KeptSection(keptAside);

        Warn(message);
    }

    /// <summary>
    /// SAV is carrying on past something it could not make sense of -- a
    /// restore that failed, or a check that threw -- and has put a copy of the
    /// backup out of the rotation's reach first. The user is told where it is,
    /// because the next thing they see is an account list that may be empty.
    /// </summary>
    public void SayKeptAside(IReadOnlyList<KeptCopy> keptAside) => Warn(KeptSection(keptAside));

    /// <summary>
    /// The kept-copy part of a message: the files SAV opened and found records
    /// in under one heading, the files it could not read under another.
    ///
    /// <para>One heading was wrong, and wrong in the direction that matters. A
    /// re-verification found "A copy of your accounts has been set aside here"
    /// printed over a file SAV had never managed to open -- on the path taken
    /// when the validator itself threw, where that is the likeliest case of
    /// all. SAV keeps such a file precisely BECAUSE it cannot tell what is in
    /// it, so promising the user their accounts are in it inverts the reason
    /// it was kept. Both headings end with the same hand-restore instruction,
    /// because the work is the same either way.</para>
    /// </summary>
    private static string KeptSection(IReadOnlyList<KeptCopy> kept)
    {
        var vouched = kept.Where(c => c.HoldsRecords).Select(c => c.Path).ToList();
        var unread = kept.Where(c => !c.HoldsRecords).Select(c => c.Path).ToList();

        var parts = new List<string>(3);
        if (vouched.Count > 0)
            parts.Add($"{Strings.Get("Recovery.KeptAside")}\n{Listed(vouched)}");
        if (unread.Count > 0)
            parts.Add($"{Strings.Get("Recovery.KeptAsideUnread")}\n{Listed(unread)}");

        parts.Add(Strings.Get("Recovery.RestoreByHand"));
        return string.Join("\n\n", parts);
    }

    public void SayRestoreOutcome(RestoreResult result)
    {
        var message = result.Explanation;

        // On a successful restore there is one file to name and it is the
        // damaged original. On a failed one there may be several, and an audit
        // found this line printing a quarantine path the primary had already
        // been moved back out of -- a file that was not there, on the screen
        // whose job is telling the user where their data is. Naming every file
        // actually left out of place covers both, and FilesLeftBehind is empty
        // whenever the restore succeeded or the undo was complete.
        // Two lists, two headings. FilesLeftBehind means the undo was
        // incomplete, so these are files SAV could not put back; the damaged
        // original, when there is one, is named under the heading that says so.
        if (result.FilesLeftBehind.Count > 0)
            message += "\n\n" + Strings.Get("Recovery.LeftBehind")
                + "\n" + Listed([.. result.FilesLeftBehind]);
        else if (result.QuarantinedOriginal is { } kept)
            message += "\n\n" + Strings.Get("Recovery.KeptAt") + "\n" + kept;

        MessageBox.Show(message, Strings.Get("Recovery.Title"), MessageBoxButton.OK,
            result.Restored ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    public void SayCopiesPresent(IReadOnlyList<string> copies) =>
        Warn($"{Strings.Get("Recovery.CopiesExist")}\n\n{Listed(copies)}" +
             $"\n\n{Strings.Get("Recovery.RestoreByHand")}");

    /// <summary>
    /// Paths for a message box, newest first and never more than a screenful.
    ///
    /// <para>An audit put twenty kept copies in front of this and got twenty
    /// full paths in one dialog. Making fewer of them is the real fix and is
    /// done in <c>KeptCopies</c>; this is so that a folder which has
    /// accumulated them some other way -- copied in by hand, restored from a
    /// file-history snapshot -- still produces a dialog a person can read.</para>
    /// </summary>
    private static DateTime LastWritten(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sorts last, which is where a file SAV cannot even stat belongs:
            // the eight it shows should be the eight it knows most about.
            return DateTime.MinValue;
        }
    }

    private static string Listed(IReadOnlyList<string> paths)
    {
        const int most = 8;
        if (paths.Count <= most) return string.Join("\n", paths);

        // Newest first, by what the file system says rather than by name. This
        // sorted the strings descending and called that newest first, which it
        // is not: KeptCopies stamps its names yyyyMMdd-HHmmss, so a descending
        // string sort is in time order only while every path shares one prefix
        // and one stamp format -- and the paths that reach here include a
        // rotated generation, a staging file, and whatever a user has copied
        // into the folder by hand. A re-verification named it. The consequence
        // was quiet and real: the eight shown would not have been the eight
        // most recent.
        var shown = paths
            .OrderByDescending(LastWritten)
            .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            .Take(most);

        return string.Join("\n", shown)
             + "\n"
             + string.Format(
                 CultureInfo.CurrentCulture,
                 Strings.Get("Recovery.AndMoreCopies"),
                 paths.Count - most);
    }

    /// <summary>
    /// Copies of the user's accounts are sitting in the namespace the backup
    /// rotation writes to and SAV could not move them out of it. SAV stops
    /// rather than start, because starting puts them one or two startups from
    /// being overwritten -- which is exactly the defect this whole path exists
    /// to close. Being unusable for one start costs the user minutes; the
    /// alternative costs them everything.
    /// </summary>
    public void SayCannotProtect(IReadOnlyList<KeptCopy> copies) =>
        MessageBox.Show(
            $"{Strings.Get("Recovery.CannotProtect")}\n\n{Listed([.. copies.Select(c => c.Path)])}",
            Strings.Get("Recovery.Title"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);

    /// <summary>
    /// A warning rather than an error, and that is the whole difference from
    /// <see cref="SayCannotProtect"/>: SAV is carrying on, the records are
    /// already restored, and the only consequence is that backups are paused
    /// until the file can be moved.
    /// </summary>
    public void SayProtectionDeferred(KeptCopy file) =>
        Warn($"{Strings.Get("Recovery.ProtectionDeferred")}\n\n{Listed([file.Path])}");

    /// <summary>
    /// SAV cannot delete its own note, so it cannot prove the obligation
    /// discharged and has paused backups until the note goes. One action by
    /// the user clears it, which is why this names the file.
    ///
    /// <para>This said "The copy was made" and a fifth audit falsified it:
    /// <c>Settle</c>'s corrupt-backup branch discharges the obligation without
    /// protecting anything, because there was nothing worth protecting. The
    /// user is not at risk on that path, but telling them a copy of their
    /// accounts exists somewhere sends them looking for a file that was never
    /// written. Do not reintroduce the claim here or in the string.</para>
    /// </summary>
    public void SayNoteStuck(string notePath) =>
        Warn($"{Strings.Get("Recovery.NoteStuck")}\n\n{Listed([notePath])}");

    private static void Warn(string message) =>
        MessageBox.Show(message, Strings.Get("Recovery.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
}
