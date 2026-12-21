namespace SAV.Recovery;

/// <summary>What startup recovery concluded.</summary>
/// <param name="Continue">False if SAV should not carry on starting.</param>
/// <param name="BackupIsSafeToRefresh">
/// False when the startup backup must be skipped for this run, because the
/// database SAV is about to open is not known to hold the user's real data.
///
/// <para>This exists because of a data-loss defect. The application took a
/// backup on every healthy start, which is right, and recovery let the user
/// decline a restore, which is also right. Together they destroyed data:
/// decline the restore of a missing database, the store creates an empty one,
/// that empty database reports healthy, and its backup overwrites the only good
/// copy -- irreversibly, within the same startup, and in direct contradiction
/// of the dialog just dismissed, which said the backup would be left untouched.
/// Neither half was wrong alone.</para>
/// </param>
/// <param name="CouldNotAsk">
/// True when SAV had a question for the user and the dialog itself failed, so
/// the answer is not the user's and <c>Continue</c> is SAV's own refusal rather
/// than anything they chose.
///
/// <para>This exists because the flag was missing and a fourth audit found what
/// that cost. Swallowing a failed question and answering "no" silently looked
/// conservative and was not: on the commonest restore trigger a declined
/// <c>AskRestore</c> returns <c>Continue: true</c>, the caller then opens the
/// store, SQLite CREATES an empty database, and every later start reads
/// <c>Healthy</c> -- so the restore is never offered again, and the only
/// message that names the kept copy is the same dialog that just failed. The
/// user saw nothing at all and their records were in a file SAV never
/// mentioned. A failed question is a third outcome, and the caller has to be
/// able to tell it apart from an answer.</para>
/// </param>
public readonly record struct RecoveryDecision(
    bool Continue,
    bool BackupIsSafeToRefresh,
    bool CouldNotAsk = false,
    IReadOnlyList<string>? Undelivered = null)
{
    /// <summary>
    /// True when SAV refused to start and something it tried to say to the
    /// user did not reach them. This is the LOG predicate: it says there is
    /// something to write to <c>errors.log</c>, not that a dialog is owed.
    ///
    /// <para><b>Do not branch on this to decide whether to show a dialog.</b>
    /// Use <see cref="NeedsExplaining"/>. The two were briefly conflated and
    /// that put a second dialog in front of users who had just read the real
    /// refusal: a failed <c>SayKeptAside</c> makes this true even when
    /// <c>SayCannotProtect</c> was delivered. Reversing the conflation then
    /// reintroduced the silent exit. Logging and telling are separate
    /// questions and have separate properties; a reader who branches on this
    /// one for the dialog walks back into round six.</para>
    ///
    /// <para>This exists because the opposite was assumed. The caller said so
    /// in a comment -- "every other refusal has already been explained by a
    /// dialog from the recovery prompt" -- and a fifth audit falsified it: the
    /// wrapper swallows every <c>Say*</c> call, so a display stack that cannot
    /// show anything turns the <c>CannotProtect</c> refusal into an exit with
    /// no dialog, no log line and no crash note. That is the SAME defect as
    /// the silent exit <c>CouldNotAsk</c> was added for, on the sibling exit,
    /// and the exit it hits is the one taken specifically to tell the user
    /// about records they must move by hand.</para>
    ///
    /// <para>Note what this is NOT keyed on: which method was called, or
    /// whether it was an <c>Ask</c> or a <c>Say</c>. It is keyed on whether
    /// the words reached the user. The previous design classified by method
    /// kind, which cannot see that the same <c>SayKeptAside</c> is decoration
    /// at one call site and the only record of a moved file at another.</para>
    /// </summary>
    public bool Unexplained => !Continue && Undelivered is { Count: > 0 };

    /// <summary>
    /// True when the REFUSAL ITSELF was explained to the user -- either the
    /// message naming the files they must move by hand was displayed, or they
    /// themselves answered "no" to "start anyway". Meaningless when
    /// <see cref="Continue"/> is true.
    ///
    /// <para>The predicate that preceded this asked whether ANYTHING had
    /// reached the user, and a seventh audit measured what that cost: on 114
    /// of 126 refusals in the grid's own muted pass, a question answered
    /// earlier in the same startup satisfied it, so the caller suppressed the
    /// one dialog it had and SAV exited in silence. In the worst shape the
    /// user answered YES to "start anyway" and the app vanished. That is the
    /// silent exit this component has now been fixed for three times, and my
    /// own fix for a duplicate dialog reintroduced it.</para>
    ///
    /// <para>It lives HERE, not in the caller, because the caller is WPF and
    /// has no automated coverage at all -- which is the structural reason the
    /// regression could not be caught. The property is now pinned by
    /// <c>A_refusal_the_user_could_not_read_is_still_reported_as_unexplained</c>
    /// and asserted on every refusing row of the grid.</para>
    /// </summary>
    public bool RefusalExplained { get; init; }

    /// <summary>
    /// SAV refused to start and the user cannot have learnt why from the
    /// recovery prompt, so the caller must say something itself.
    /// </summary>
    public bool NeedsExplaining => !Continue && !RefusalExplained;
}

/// <summary>
/// Thrown when a question for the user could not be put to them at all --
/// <see cref="IRecoveryPrompt"/>'s dialog failed, rather than the user
/// answering. Never escapes <see cref="StartupRecoveryPolicy.Decide"/>.
/// </summary>
internal sealed class PromptUnavailableException(Exception inner)
    : Exception("SAV could not put a question to the user.", inner);

/// <summary>
/// A file SAV put out of the backup rotation's reach, and how much SAV can
/// honestly say about what is in it.
/// </summary>
/// <param name="Path">Where the copy is now.</param>
/// <param name="HoldsRecords">
/// True only when SAV opened the file and the validator found the user's
/// records in it. False when SAV could not tell: a file something else is
/// holding open, or a validator that threw.
///
/// <para>This distinction is here because the message was wrong without it. A
/// re-verification found SAV naming a file it had never managed to open as "a
/// copy of your accounts" -- on the one path where that is most likely, the
/// one taken when the check itself failed. Keeping such a file is right, and
/// not knowing what is in it is precisely why; describing it as the user's
/// accounts is the comfortable inaccuracy this whole area exists to stamp
/// out. Carrying the judgement out with the path costs no extra file open,
/// because the judgement was already made to decide whether to keep it.</para>
/// </param>
public readonly record struct KeptCopy(string Path, bool HoldsRecords);

/// <summary>
/// Everything the policy needs to ask or tell the user. Implemented by the UI,
/// which owns the wording and the translations.
/// </summary>
public interface IRecoveryPrompt
{
    /// <summary>Offer the backup. True to restore it.</summary>
    bool AskRestore(RecoveryAssessment assessment);

    /// <summary>Ask whether to start anyway, with nothing SAV can fix. True to start.</summary>
    bool AskContinue(RecoveryAssessment assessment);

    /// <summary>Recovery could not run at all.</summary>
    void SayCheckFailed(Exception error);

    /// <summary>
    /// The restore was declined. <paramref name="keptAside"/> holds the durable
    /// copies that were made, which may be empty -- and the reason it may be
    /// empty is the opposite of what this comment used to say. It said "when
    /// every file beside the database is itself unreadable there is nothing
    /// worth keeping". <see cref="Judge"/> does the reverse: a file it cannot
    /// open is <c>Unknown</c> and IS kept, because SAV cannot tell what is in
    /// it and guessing costs the user their records; the files it skips are the
    /// ones it opened and the validator condemned. So an empty list means every
    /// neighbour was readable and worthless.
    ///
    /// <para>The inverted reading is not a harmless slip: it describes a policy
    /// that discards a perfectly good database another process happens to be
    /// holding open, which is exactly the mistake <see cref="Judge"/>'s
    /// readability check was added to prevent.</para>
    ///
    /// <para>A startup that could not protect a file it judged intact does not
    /// reach here; it stops through <see cref="SayCannotProtect"/>.</para>
    /// </summary>
    void SayDeclined(RecoveryAssessment assessment, IReadOnlyList<KeptCopy> keptAside);

    /// <summary>The restore threw.</summary>
    void SayRestoreFailed(Exception error);

    /// <summary>The restore ran; report what it did.</summary>
    void SayRestoreOutcome(RestoreResult result);

    /// <summary>
    /// SAV is carrying on past something it could not make sense of, and has
    /// put copies of what it found out of the rotation's reach first. Names
    /// them, so the user can find them without SAV's help. Never called with an
    /// empty list.
    /// </summary>
    void SayKeptAside(IReadOnlyList<KeptCopy> keptAside);

    /// <summary>
    /// No database and no live backup, but kept copies are sitting there, so
    /// this is not the fresh installation it resembles.
    /// </summary>
    void SayCopiesPresent(IReadOnlyList<string> copies);

    /// <summary>
    /// Copies of the user's data are sitting in the namespace SAV's backup
    /// rotation writes to, and SAV could not move them out of it. Starting
    /// would leave them one or two startups from being overwritten, so SAV
    /// stops and names them.
    /// </summary>
    void SayCannotProtect(IReadOnlyList<KeptCopy> copies);

    /// <summary>
    /// Same situation as <see cref="SayCannotProtect"/> -- a file SAV wanted to
    /// move out of the rotation's way, and could not -- but SAV is carrying on,
    /// because the user's records themselves are fine and stopping would cost
    /// them the application for no gain.
    ///
    /// <para>What makes carrying on safe here is that the obligation is now
    /// written down on disk (<see cref="OwedProtection"/>) and no backup will
    /// be refreshed until it is met, so the file cannot be aged out in the
    /// meantime. Name it anyway: the user can copy it themselves and be done,
    /// and the honest thing is to say that SAV is holding its backups back
    /// rather than let them wonder why nothing is being written.</para>
    /// </summary>
    void SayProtectionDeferred(KeptCopy file);

    /// <summary>
    /// SAV finished protecting a generation but cannot delete its own note, so
    /// it cannot prove the obligation is discharged and has paused its backups
    /// until the note is gone. Names the note.
    /// </summary>
    void SayNoteStuck(string notePath);
}

/// <summary>
/// Decides what to do about SAV's own data at startup, before the account store
/// is opened.
///
/// <para>This is deliberately separate from the dialogs that carry it out. The
/// defect above lived exactly at the junction between the recovery decision and
/// the startup backup, and that junction was the one part of the system no test
/// could reach, because the decision was embedded in a WPF class the unit tests
/// cannot reference. Two pieces each covered by its own tests, wrong only in
/// combination, with the combination untestable. Splitting the policy from the
/// presentation is the structural fix for that, not a tidying exercise.</para>
///
/// <para>SAV decides nothing destructive on its own here. It explains what it
/// found and asks, because restoring is the user's call and a wrong guess costs
/// them their labels and groups.</para>
/// </summary>
public static class StartupRecoveryPolicy
{
    /// <summary>
    /// Never throws at runtime: a fault in recovery must not be the thing that
    /// stops the application from running.
    ///
    /// <para>The argument checks below are the one exception, and the
    /// qualification is here because a fourth audit was right that an
    /// unqualified "Never throws." is false where <c>Decide("")</c> throws
    /// <see cref="ArgumentException"/>. They guard programmer error at a fixed
    /// call site, not anything a user or their filesystem can cause, and a
    /// caller passing an empty database path should fail loudly in testing
    /// rather than be handed a decision.</para>
    /// </summary>
    public static RecoveryDecision Decide(
        string databasePath,
        string backupPath,
        Func<string, bool> isValid,
        IRecoveryPrompt prompt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ArgumentNullException.ThrowIfNull(isValid);
        ArgumentNullException.ThrowIfNull(prompt);

        // "Never throws" is the contract above, and an audit showed it was only
        // true of the part that reads files. Every call into IRecoveryPrompt is
        // a MessageBox in the shipping implementation, and not one of them
        // was guarded: the try below covers Assess alone. A prompt that throws
        // escaped into OnStartup before _startupComplete was set, which the
        // crash handler reads as "SAV could not finish starting and will
        // close" -- the application refusing to start because a dialog failed.
        // Exactly the class a7c4003 hardened on the App.xaml.cs side of this
        // boundary while leaving the side that documents the stronger promise.
        //
        // Wrapping the prompt rather than putting a try around the whole body,
        // and the difference matters. A single outer catch has to invent a
        // decision without knowing where the throw came from, and the first
        // version of this fix returned Continue: true -- which would have
        // overturned CannotProtect's deliberate Continue: false, the exit whose
        // own comment reads "carrying on costs them everything". A dialog
        // failing is not consent to carry on. Swallowed at the boundary, every
        // decision below stands exactly as it was reasoned, and the guard
        // covers call sites added later as well as today's.
        //
        // The wrapper is also the only thing that knows what actually reached
        // the user, so it is held in a local that outlives the try block.
        var quiet = new NeverThrows(prompt);
        prompt = quiet;

        try
        {
            var decision = Assess(databasePath, backupPath, isValid, prompt);

            // One invariant, enforced in one place: the refresh is never
            // allowed while a protection is owed. Putting it here rather than
            // at each exit is the point -- the defect this closes was a single
            // exit that withheld the refresh for its own startup and had no way
            // to make the NEXT startup care.
            return Delivered(
                quiet,
                decision.BackupIsSafeToRefresh
                    ? Settle(databasePath, backupPath, isValid, prompt, decision)
                    : decision);
        }
        catch (PromptUnavailableException)
        {
            // Do not start, do not touch the backup, and tell the caller WHY
            // so it can say something instead of exiting in silence.
            //
            // Not starting is the load-bearing half. The caller opens the
            // account store immediately after a Continue, and SQLite creates
            // the database file if it is not there -- so carrying on here
            // would manufacture an empty accounts.db over a missing one, after
            // which every later start reads Healthy and the restore is never
            // offered again. A dialog failure would have destroyed the user's
            // only route back to their records.
            return Delivered(
                quiet,
                new RecoveryDecision(
                    Continue: false, BackupIsSafeToRefresh: false, CouldNotAsk: true));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Start, and do not touch the backup. Those are the two halves of
            // this project's standing answer to "recovery itself faulted" --
            // refusing to start is a worse outcome than starting without the
            // check, and a fault is never permission to overwrite a copy of
            // the user's records.
            //
            // With the prompt wrapped, this is now a last resort for a fault
            // in the policy's OWN logic rather than in a dialog -- so it can
            // no longer overturn a decision reasoned below, which is the
            // defect the first version of that fix had. Nothing here invents a
            // "stop": an unhandled bug in recovery would otherwise have
            // crashed startup outright, so refusing to start forever is the
            // worse of the two, while withholding the refresh costs nothing.
            //
            // Deliberately NOT ProtectThenContinue, which is what the
            // Assess-threw branch does. That branch knows the fault was the
            // validator's and that the files are therefore worth copying
            // aside; here the fault is unidentified, and acting on an
            // unidentified fault by moving the user's backups around is not an
            // improvement on leaving them alone.
            return Delivered(
                quiet, new RecoveryDecision(Continue: true, BackupIsSafeToRefresh: false));
        }
    }

    /// <summary>
    /// The one exit. Attaches what SAV tried to say and could not, so a
    /// refusal nobody heard is visible to the caller as a fact rather than
    /// assumed away in a comment.
    ///
    /// <para>Every <c>return</c> in <see cref="Decide"/> goes through here.
    /// That matters more than what it computes: the previous attempt at a
    /// single gatekeeper re-asserted two invariants that no path actually
    /// violated, so emptying it changed no test -- a guard that cannot go red
    /// is a comment with semicolons. This one is pinned by
    /// <c>A_refusal_nobody_heard_is_reported_as_unexplained</c>, which fails
    /// if the attachment is dropped.</para>
    /// </summary>
    private static RecoveryDecision Delivered(NeverThrows quiet, RecoveryDecision decision) =>
        quiet.Undelivered.Count == 0
            ? decision with { RefusalExplained = quiet.RefusalExplained }
            : decision with
            {
                Undelivered = quiet.Undelivered,
                RefusalExplained = quiet.RefusalExplained,
            };

    /// <summary>
    /// Meets an outstanding protection before letting the rotation run again,
    /// or withholds the refresh for another startup. Never throws, and never
    /// refuses to start: by the time this runs the user's database is healthy,
    /// and the only thing at stake is whether the backup is refreshed now or
    /// on some later start.
    /// </summary>
    private static RecoveryDecision Settle(
        string databasePath,
        string backupPath,
        Func<string, bool> isValid,
        IRecoveryPrompt prompt,
        RecoveryDecision decision)
    {
        if (!OwedProtection.Exists(databasePath)) return decision;

        var rotated = backupPath + KeptCopies.RotatedSuffix;

        // Gone, or not a database SAV could use: either way there is nothing
        // left to protect and the obligation is discharged. Not an error -- the
        // user may well have copied it somewhere and deleted it, which is
        // exactly what the note asks them to consider.
        var judgement = File.Exists(rotated) ? Judge(rotated, isValid) : Judgement.Corrupt;
        if (judgement == Judgement.Corrupt)
        {
            return Discharge(databasePath, prompt, decision);
        }

        var kept = KeptCopies.MoveAside(rotated);
        if (kept is null)
        {
            prompt.SayProtectionDeferred(new KeptCopy(rotated, judgement == Judgement.Intact));
            return decision with { BackupIsSafeToRefresh = false };
        }

        prompt.SayKeptAside([new KeptCopy(kept, judgement == Judgement.Intact)]);
        return Discharge(databasePath, prompt, decision);
    }

    /// <summary>
    /// The obligation is met; remove the note, and withhold the refresh if the
    /// note will not go.
    ///
    /// <para>This replaced two sites that called <c>OwedProtection.Clear</c>
    /// and ignored what it returned, on the strength of a comment reading: "a
    /// note that will not delete costs one redundant pass next start, by which
    /// point the file it names is gone and the branch above clears it." A
    /// fourth audit showed both halves were false and measured the result.
    /// Returning the decision unchanged leaves the refresh ALLOWED, so the
    /// rotation immediately creates a new <c>.bak.1</c> -- the file the note
    /// names is therefore NOT gone next start, and the pass repeats for the
    /// life of the installation. With a read-only note (a state this same
    /// commit series added a test for) four startups produced four "a copy of
    /// your accounts has been set aside here" dialogs, four full copies of the
    /// database, two of them byte-identical, and no retained generation at all,
    /// because <c>.bak.1</c> was moved away on every start.</para>
    ///
    /// <para>So: pause instead, and say which file to remove. That keeps the
    /// invariant <c>Decide</c> states -- the refresh is never allowed while a
    /// protection is owed -- actually true, which the grid's own
    /// <c>REFRESH-WHILE-OWED</c> fault asserts and could never reach. Paused
    /// backups over a stuck text file are recoverable in one action the user
    /// can take; a dialog and a full database copy on every launch, forever,
    /// are not.</para>
    /// </summary>
    private static RecoveryDecision Discharge(
        string databasePath, IRecoveryPrompt prompt, RecoveryDecision decision)
    {
        if (OwedProtection.Clear(databasePath)) return decision;

        prompt.SayNoteStuck(OwedProtection.PathFor(databasePath));
        return decision with { BackupIsSafeToRefresh = false };
    }

    private static RecoveryDecision Assess(
        string databasePath,
        string backupPath,
        Func<string, bool> isValid,
        IRecoveryPrompt prompt)
    {
        RecoveryAssessment assessment;
        try
        {
            assessment = new RecoveryEngine(databasePath, backupPath, isValid).Assess();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Carry on: refusing to start would be a worse outcome than
            // starting without the check. But do not touch the backup -- the
            // one thing just established is that SAV cannot currently tell a
            // healthy database from a damaged one -- and put a copy out of the
            // rotation's reach before going any further.
            //
            // That last part was missing, and a second audit proved what it
            // cost. A validator that threw once, transiently, with the database
            // already gone, left the user four startups from losing their
            // records: this start carries on, the next sees a healthy-looking
            // empty database and offers nothing, the user adds an account, and
            // two rotations finish the job. This branch knows the assessment
            // was never obtained, which is the strongest possible reason to
            // protect what is on disk before continuing.
            prompt.SayCheckFailed(ex);
            return ProtectThenContinue(backupPath, isValid, prompt);
        }

        switch (assessment.State)
        {
            case RecoveryState.Healthy:
                return new RecoveryDecision(true, true);

            case RecoveryState.Fresh:
                // "Fresh" means neither file was found at the paths given. That
                // is not the same as a new installation: a rotated generation or
                // a copy set aside after a declined restore can be sitting right
                // there holding the user's accounts, and starting empty over the
                // top of them without a word is how this defect began.
                var copies = KeptCopies.Beside(databasePath);
                if (copies.Count == 0) return new RecoveryDecision(true, true);

                // Set them aside BEFORE promising they will survive. Skipping
                // this startup's backup is not enough, and a re-audit proved
                // it: the empty database SAV is about to create writes a new
                // .bak on the next start, and the start after that rotates that
                // empty .bak straight onto the .bak.1 holding the user's only
                // remaining records. Two startups after the dialog said "SAV
                // will not overwrite those copies", SAV overwrote them.
                //
                // Same shape as the original defect and the same shape as its
                // first incomplete fix: a per-startup guard against a loss that
                // takes several startups. A dialog is not a guard.
                var kept = KeptCopies.SetAsideAll(copies, out var couldNotKeep);

                // Only ever name the files that really were set aside, and only
                // the ones that really hold records.
                //
                // The first half of that was a fix: this used to fall back to
                // naming the originals when every move failed, so the "SAV has
                // set those copies aside" message listed, by name, the exact
                // files it had not set aside.
                //
                // The grid then found a corrupt .bak.1 being moved aside and
                // announced as a copy of the user's accounts, which SAV had not
                // opened and could not know. The first attempt at that was to
                // validate each file here -- and it was wrong twice over.
                // IsIntactDatabase opens the database, so a WAL sidecar
                // appeared beside every kept copy, which is the stale-replay
                // hazard this code guards against in three other places; and
                // two existing tests went red for exactly that reason.
                //
                // Beside() works by name and opens nothing, deliberately. The
                // honest fix is therefore in what SAV SAYS, not in reading the
                // files: the message no longer claims these hold the user's
                // accounts, only that they may, which is all SAV knows. Moving
                // every one of them aside is right either way -- a file SAV
                // cannot vouch for is exactly the file it must not overwrite.
                if (kept.Count > 0) prompt.SayCopiesPresent(kept);

                if (couldNotKeep.Count > 0)
                {
                    // Some copy is still sitting in the namespace the backup
                    // rotation writes to, and SAV cannot move it. Starting
                    // would put it one or two startups from being overwritten.
                    // Every one of these is HoldsRecords: false, and that is
                    // not a shortcut. This branch finds files by NAME through
                    // Beside() and opens none of them, deliberately -- the
                    // validator opens the database, which would leave a WAL
                    // sidecar beside every archived copy, the stale-replay
                    // hazard guarded against in three other places here. So
                    // SAV genuinely does not know what is in them, and says so.
                    prompt.SayCannotProtect([.. couldNotKeep.Select(path => new KeptCopy(path, false))]);
                    return new RecoveryDecision(Continue: false, BackupIsSafeToRefresh: false);
                }

                return new RecoveryDecision(Continue: true, BackupIsSafeToRefresh: false);

            case RecoveryState.PrimaryMissingBackupPresent:
            case RecoveryState.PrimaryCorruptBackupPresent:
                return OfferRestore(databasePath, backupPath, isValid, prompt, assessment);

            case RecoveryState.Unsafe:
                // The one uncertain exit that deliberately protects nothing.
                // Making the copy would mean writing through the very reparse
                // point this state exists to refuse, which is the single thing
                // it is for. SAV is not left exposed by that: Assess() tests
                // the path on every start, so while the link is there the
                // refresh is refused every time and the rotation that destroys
                // a generation can never run at all.
                //
                // Refusing to start would be worse than either. A user whose
                // AppData is relocated through a junction -- which people do --
                // would find SAV permanently unusable and no message able to
                // help them.
                return new RecoveryDecision(prompt.AskContinue(assessment), false);

            default:
                // Locked and PrimaryCorruptNoBackup. Nothing can be done
                // automatically, so report it in full and let the user decide;
                // and whatever they choose, the backup is not refreshed from a
                // database in this condition.
                //
                // The protection was missing here, and an audit proved the cost
                // with a state no hand-picked probe had tried: a ZERO-BYTE
                // accounts.db, which is what a full disk or an unclean exit
                // actually leaves. IsIntactDatabase rejects it, so this branch
                // is reached -- but SQLite opens a zero-byte file and builds a
                // schema in it without complaint, so unlike a file full of
                // garbage the store does not throw, the next start reads
                // Healthy, and the four-startup loss runs in full over a
                // .bak.1 holding every record the user had.
                //
                // The dialog meanwhile said "there is no usable backup". It had
                // not looked.
                if (!prompt.AskContinue(assessment))
                    return new RecoveryDecision(Continue: false, BackupIsSafeToRefresh: false);

                return ProtectThenContinue(backupPath, isValid, prompt);
        }
    }

    /// <summary>
    /// What a validator was able to say about one file.
    /// </summary>
    private enum Judgement
    {
        /// <summary>Readable, and holding the user's records.</summary>
        Intact,
        /// <summary>Definitely not a usable database. Not worth a copy.</summary>
        Corrupt,
        /// <summary>The validator could not say. Treated as worth a copy.</summary>
        Unknown,
    }

    private static Judgement Judge(string path, Func<string, bool> isValid)
    {
        // A file SAV cannot even open is not a file SAV knows is worthless, and
        // the validator cannot tell those two apart: AccountStore.IsIntactDatabase
        // answers "no" for a malformed database and "no" for a perfectly good
        // one another process is holding, because it swallows the sharing
        // violation. Reading that "no" as "corrupt, not worth a copy" would
        // throw the user's records away over a transient lock -- which is the
        // exact class of mistake this whole area exists to close, and which the
        // full suite caught the moment the judgement was introduced.
        // The handle is HELD across the validator call, and that is the fix for
        // a race a re-verification found rather than a stylistic preference.
        // The check used to open the file, close it, and then call the
        // validator -- so anything that took an exclusive lock in the gap
        // between the two got the validator's swallowed "no", which this method
        // then read as Corrupt and the caller read as "not worth a copy". The
        // readability check existed to stop exactly that, and a window of a few
        // microseconds was enough to walk straight back through it. On the
        // startup path that gap is wide open: a file-sync or antivirus tool
        // scanning SAV's folder is the likeliest other process in the world to
        // be touching these files, and it is what put this check here.
        //
        // FileShare.ReadWrite is what makes holding it workable. Our own handle
        // does not stop the validator opening the file -- SQLite asks for
        // read/write sharing and gets it -- but it does stop anyone opening it
        // with FileShare.None while the judgement is being made. Which is the
        // whole requirement: not that nothing touches the file, but that
        // nothing can make it unreadable between the two questions.
        FileStream pin;
        try
        {
            pin = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Judgement.Unknown;
        }

        using (pin)
        {
            try
            {
                return isValid(path) ? Judgement.Intact : Judgement.Corrupt;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                // A validator that throws is the reason half this file exists.
                // It tells SAV nothing, which is the strongest possible
                // argument for keeping the file rather than discarding it as
                // worthless.
                return Judgement.Unknown;
            }
        }
    }

    /// <summary>
    /// Every file in the backup rotation that is worth getting out of it: the
    /// live backup and the rotated generation behind it, minus any the
    /// validator positively condemns.
    ///
    /// <para>Both generations, not just the live one. The earlier version of
    /// this looked only at <c>.bak</c>, reasoning that the rotation always puts
    /// the older copy into <c>.1</c> so the live one must be the better copy.
    /// That reasoning holds only while both are readable. A probe proved what
    /// it costs when they are not: database gone, <c>.bak</c> corrupt,
    /// <c>.bak.1</c> holding three real accounts. The restore is offered,
    /// fails on the corrupt backup, and the protection then copied aside the
    /// one file with nothing in it while leaving the one with everything in it
    /// sitting in the rotation's path -- where it died two startups later, and
    /// the only "copy of your accounts" SAV had kept was of the corrupt file.
    /// Judging each file on its own contents is the fix.</para>
    /// </summary>
    private static IReadOnlyList<(string Path, Judgement Judgement)> Protectable(
        string backupPath, Func<string, bool> isValid)
    {
        var worth = new List<(string, Judgement)>(2);

        foreach (var candidate in new[] { backupPath, backupPath + KeptCopies.RotatedSuffix })
        {
            if (!File.Exists(candidate)) continue;

            // The judgement goes out with the path rather than being thrown
            // away here. It is what tells the user's message whether SAV is
            // naming a copy of their accounts or a file it could not read, and
            // re-deriving it later would mean opening the file a second time.
            var judgement = Judge(candidate, isValid);
            if (judgement == Judgement.Corrupt) continue;
            worth.Add((candidate, judgement));
        }

        return worth;
    }

    /// <summary>
    /// Gets every file worth keeping out of the rotation's reach. True when
    /// nothing was left exposed -- including when there was nothing to protect
    /// at all, which is not a failure: a validator that throws on a genuinely
    /// fresh installation must not stop SAV from starting.
    /// </summary>
    private static bool Protect(
        string backupPath,
        Func<string, bool> isValid,
        out IReadOnlyList<KeptCopy> kept,
        out IReadOnlyList<KeptCopy> couldNotProtect)
    {
        var made = new List<KeptCopy>(2);
        var failed = new List<KeptCopy>(2);

        foreach (var (candidate, judgement) in Protectable(backupPath, isValid))
        {
            // The live backup has to stay at the path the next start looks for,
            // so it is copied. The rotated generation has no such duty, and
            // leaving the rotation's namespace is the entire point for it, so
            // it is moved.
            var target = string.Equals(candidate, backupPath, StringComparison.Ordinal)
                ? KeptCopies.SetAside(candidate)
                : KeptCopies.MoveAside(candidate);

            var vouched = judgement == Judgement.Intact;
            if (target is null) failed.Add(new KeptCopy(candidate, vouched));
            else made.Add(new KeptCopy(target, vouched));
        }

        kept = made;
        couldNotProtect = failed;
        return failed.Count == 0;
    }

    /// <summary>
    /// Puts copies of what is in the backup rotation where nothing in SAV
    /// writes to them, and says whether SAV may carry on starting.
    ///
    /// <para>Called from every exit that leaves SAV about to open a database it
    /// cannot vouch for <i>and go on to write a backup from it</i>. That
    /// phrasing is the fix. The copy used to be made in
    /// one place only -- the branch where the user DECLINED a restore -- which
    /// tied the protection to their answer rather than to the state of the
    /// files. A second audit proved what that costs: answer YES to the restore
    /// and have it fail, which a locked <c>-wal</c> beside the primary is
    /// enough to cause, and the original four-startup loss runs in full. All
    /// the user is told is "the restore could not be completed, nothing was
    /// changed" -- true at that instant, and fatally incomplete three startups
    /// later. The helpful answer was the dangerous one.</para>
    ///
    /// <para><see cref="RecoveryState.Unsafe"/> is the only exception, and it
    /// is one on purpose: see the branch itself. Everything else that carries
    /// on without a database SAV can vouch for comes through here.</para>
    /// </summary>
    private static RecoveryDecision ProtectThenContinue(
        string backupPath, Func<string, bool> isValid, IRecoveryPrompt prompt)
    {
        var protectedEverything = Protect(backupPath, isValid, out var kept, out var couldNot);

        // Name what really was kept first, whatever happens next. A user whose
        // second file could not be moved still needs to know where the first
        // one went.
        if (kept.Count > 0) prompt.SayKeptAside(kept);

        return protectedEverything
            ? new RecoveryDecision(Continue: true, BackupIsSafeToRefresh: false)
            : CannotProtect(couldNot, prompt);
    }

    /// <summary>
    /// A file holding the user's records is still sitting where the rotation
    /// will overwrite it, so SAV stops. Unusable for one start costs the user
    /// minutes; carrying on costs them everything.
    /// </summary>
    private static RecoveryDecision CannotProtect(IReadOnlyList<KeptCopy> paths, IRecoveryPrompt prompt)
    {
        prompt.SayCannotProtect(paths);
        return new RecoveryDecision(Continue: false, BackupIsSafeToRefresh: false);
    }

    private static RecoveryDecision OfferRestore(
        string databasePath,
        string backupPath,
        Func<string, bool> isValid,
        IRecoveryPrompt prompt,
        RecoveryAssessment assessment)
    {
        if (!prompt.AskRestore(assessment))
        {
            // Declining gets its own message because it is the one exit where
            // SAV knows exactly what happens next and can say so. The copies
            // themselves are the same copies every other uncertain exit makes.
            if (!Protect(backupPath, isValid, out var keptAside, out var couldNot))
            {
                if (keptAside.Count > 0) prompt.SayKeptAside(keptAside);
                return CannotProtect(couldNot, prompt);
            }

            prompt.SayDeclined(assessment, keptAside);
            return new RecoveryDecision(Continue: true, BackupIsSafeToRefresh: false);
        }

        RestoreResult result;
        try
        {
            result = new RecoveryEngine(databasePath, backupPath, isValid).Restore();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            prompt.SayRestoreFailed(ex);
            return ProtectThenContinue(backupPath, isValid, prompt);
        }

        prompt.SayRestoreOutcome(result);

        // A restore that failed leaves exactly the unknown database a declined
        // one does -- so it gets exactly the same protection, which it did not
        // before. Only a restore that actually succeeded makes the primary
        // trustworthy enough to copy over the backup.
        if (!result.Restored) return ProtectThenContinue(backupPath, isValid, prompt);

        // And a restore that SUCCEEDED still has one thing to protect, which is
        // the most surprising finding in any of this and came from the grid
        // rather than from anyone's intuition. A restore means the primary was
        // lost, so the generation behind the live backup is now the only copy
        // of anything the live backup does not itself hold -- and this startup
        // is about to age it out, because the restore makes the primary healthy
        // and the refresh is then allowed immediately.
        //
        //   .bak = {A1, A2}      .bak.1 = {A1, A2, B3}      primary gone
        //   restore succeeds -> "Your accounts were restored from the backup."
        //   refresh runs      -> .bak.1 := .bak
        //   B3 now exists in no file at all
        //
        // That state is ordinary: it is what a user who deletes a record by
        // mistake and restarts leaves behind, and keeping one generation so
        // they can go back is the stated reason .bak.1 exists. The success
        // dialog went up in the same startup the only copy died in.
        //
        // The live backup needs no copy here -- the primary was just written
        // from it, so they are the same file twice. Only the generation behind
        // it is at risk.
        var rotated = backupPath + KeptCopies.RotatedSuffix;
        var rotatedJudgement = File.Exists(rotated) ? Judge(rotated, isValid) : Judgement.Corrupt;
        if (rotatedJudgement == Judgement.Corrupt)
            return new RecoveryDecision(Continue: true, BackupIsSafeToRefresh: true);

        var keptRotated = KeptCopies.MoveAside(rotated);
        if (keptRotated is null)
        {
            // This used to withhold the refresh and carry on in silence, on
            // the reasoning that "it will be offered again on a later start
            // once whatever holds the file has let go". A re-verification
            // showed that reasoning was wrong, and it is the most expensive
            // kind of wrong: the restore has just made the primary healthy, so
            // every later start takes the Healthy path, which never looks at
            // the rotated generation and allows the refresh straight away.
            // Withholding the refresh protected this startup and no other, and
            // the user was told nothing at all.
            //
            // So the obligation goes on disk, where a later start will find
            // it. If even that cannot be written there is nothing durable to
            // carry it and this is genuinely the CannotProtect case: SAV knows
            // a file holding the user's only copy of something is in the
            // rotation's way, cannot move it, and cannot arrange to try again.
            if (!OwedProtection.Record(databasePath, rotated))
            {
                // Name the thing that is actually blocking it as well as the
                // file at risk. An audit found SAV reporting that it could not
                // protect accounts.db.bak.1, on every launch, without ever
                // mentioning that something was sitting where its own note
                // goes -- so the user had no way to act on the message.
                List<KeptCopy> stuck = [new(rotated, rotatedJudgement == Judgement.Intact)];
                if (OwedProtection.IsBlocked(databasePath))
                    stuck.Add(new KeptCopy(OwedProtection.PathFor(databasePath), false));

                // Known limit, named here rather than left to be rediscovered:
                // this protects THIS startup only. Both the move and the note
                // have failed, so there is nothing durable to carry the
                // obligation, and the restore has just made the primary
                // healthy -- so if the user simply starts SAV again after
                // freeing only the backup file, the Healthy path never looks
                // at the generation and the refresh ages it out. A fourth
                // audit raised it and could not reproduce it, because the
                // realistic triggers (unwritable data folder, symlinked note)
                // also break the restore that precedes this.
                //
                // It cannot be closed from in here: durability is exactly what
                // is missing. What closes it is the user's own action, which is
                // why Recovery.CannotProtect now tells them to copy these
                // files somewhere safe AND DELETE them before restarting --
                // after which the generation is in their hands and the Corrupt
                // branch discharges cleanly. That wording was a separate
                // finding in the same audit; the two fixes meet here.
                return CannotProtect(stuck, prompt);
            }

            prompt.SayProtectionDeferred(new KeptCopy(rotated, rotatedJudgement == Judgement.Intact));
            return new RecoveryDecision(Continue: true, BackupIsSafeToRefresh: false);
        }

        prompt.SayKeptAside([new KeptCopy(keptRotated, rotatedJudgement == Judgement.Intact)]);
        return new RecoveryDecision(Continue: true, BackupIsSafeToRefresh: true);
    }
}

/// <summary>
/// An <see cref="IRecoveryPrompt"/> that cannot throw at the policy.
///
/// <para>This exists because <see cref="StartupRecoveryPolicy.Decide"/> and
/// <c>Settle</c> both document "never throws" and both did, which an audit
/// found. Every one of the interface's call sites is a
/// <c>MessageBox.Show</c> in the shipping implementation, and an escaped
/// dialog failure reached <c>OnStartup</c> before <c>_startupComplete</c> was
/// set -- read by the crash handler as "SAV could not finish starting and will
/// close". An application that refuses to start because a dialog failed.</para>
///
/// <para><strong>Questions are NOT swallowed here, and the reason is worth
/// keeping.</strong> The first version of this class answered NO to a question
/// whose dialog failed, and this paragraph used to call that "the conservative
/// direction in both cases: <c>AskRestore</c> declining leaves the user's
/// database untouched". A fourth audit reproduced the opposite. Declining
/// returns <c>Continue: true</c>; the caller then opens the account store,
/// SQLite CREATES an empty database over the missing one, and every later start
/// reads <c>Healthy</c> -- so the restore is never offered again, while the one
/// message naming the kept copy is the same dialog that just failed. The user
/// saw nothing and their records were in a file SAV never mentioned. Questions
/// now raise <see cref="PromptUnavailableException"/>, which
/// <see cref="StartupRecoveryPolicy.Decide"/> turns into
/// <c>CouldNotAsk</c>.</para>
///
/// <para>Only the informational <c>Say*</c> calls are swallowed, and that is
/// safe for a different reason: none of them can change a decision. The policy
/// has already decided by the time it speaks. The policy's own words, at the
/// exit that weighs the alternative: unusable
/// for one start costs the user minutes; carrying on costs them everything.
/// Silence is not consent.</para>
///
/// <para>Deliberately not swallowing <see cref="OutOfMemoryException"/> or
/// <see cref="StackOverflowException"/> -- a dialog is not where those get
/// handled, and pretending to carry on through them would make everything
/// after this point untrustworthy.</para>
/// </summary>
internal sealed class NeverThrows(IRecoveryPrompt inner) : IRecoveryPrompt
{
    public bool AskRestore(RecoveryAssessment assessment) =>
        Asked(() => inner.AskRestore(assessment));

    public bool AskContinue(RecoveryAssessment assessment) =>
        Asked(() => inner.AskContinue(assessment), continuing: true);

    public void SayCheckFailed(Exception error) =>
        Quietly(() => inner.SayCheckFailed(error), "CheckFailed", error.GetType().Name);

    public void SayDeclined(RecoveryAssessment assessment, IReadOnlyList<KeptCopy> keptAside) =>
        Quietly(() => inner.SayDeclined(assessment, keptAside), "Declined", Names(keptAside));

    public void SayRestoreFailed(Exception error) =>
        Quietly(() => inner.SayRestoreFailed(error), "RestoreFailed", error.GetType().Name);

    public void SayRestoreOutcome(RestoreResult result) =>
        Quietly(
            () => inner.SayRestoreOutcome(result),
            "RestoreOutcome",
            // BOTH, because the shipping dialog shows QuarantinedOriginal in an
            // "else if" -- exactly when FilesLeftBehind is empty. Recording
            // only the list lost the quarantine path on a SUCCESSFUL restore of
            // a corrupt primary, where it is the one file name the user is ever
            // given: their original records, under a .damaged- name nothing
            // else lists. That is the same loss this recording exists to stop.
            string.Join(
                ", ",
                result.FilesLeftBehind.Concat(
                    result.QuarantinedOriginal is { } kept ? [kept] : Array.Empty<string>())));

    public void SayKeptAside(IReadOnlyList<KeptCopy> keptAside) =>
        Quietly(() => inner.SayKeptAside(keptAside), "KeptAside", Names(keptAside));

    public void SayCopiesPresent(IReadOnlyList<string> copies) =>
        Quietly(
            () => inner.SayCopiesPresent(copies), "CopiesPresent", string.Join(", ", copies));

    public void SayCannotProtect(IReadOnlyList<KeptCopy> copies) =>
        Quietly(() => inner.SayCannotProtect(copies), "CannotProtect", Names(copies));

    public void SayProtectionDeferred(KeptCopy file) =>
        Quietly(() => inner.SayProtectionDeferred(file), "ProtectionDeferred", file.Path);

    public void SayNoteStuck(string notePath) =>
        Quietly(() => inner.SayNoteStuck(notePath), "NoteStuck", notePath);

    /// <summary>
    /// What SAV tried to say and could not. Names only what FAILED, so an
    /// empty list means every word SAV meant for the user reached them.
    /// </summary>
    public IReadOnlyList<string> Undelivered => _undelivered;

    /// <summary>
    /// True once the message that explains a REFUSAL has been displayed, or
    /// the user has themselves declined to start. Only these two things
    /// explain a refusal; no other delivered message does, which is exactly
    /// what the previous "did anything get through" test could not tell.
    /// </summary>
    public bool RefusalExplained { get; private set; }

    private readonly List<string> _undelivered = [];

    private static string Names(IReadOnlyList<KeptCopy> copies) =>
        copies.Count == 0 ? "" : string.Join(", ", copies.Select(c => c.Path));

    /// <summary>
    /// Still swallows, deliberately: an informational message that fails must
    /// not change what SAV decides, or a failed <c>SayKeptAside</c> on a
    /// healthy start would become a refusal to start. It now RECORDS the
    /// failure, which is the part that was missing -- the decision is
    /// unchanged and the caller can still see that the user heard nothing.
    /// </summary>
    private void Quietly(Action say, string what, string detail = "")
    {
        try
        {
            say();
            if (what == "CannotProtect") RefusalExplained = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _undelivered.Add(
                detail.Length == 0
                    ? $"{what} ({ex.GetType().Name})"
                    : $"{what} ({ex.GetType().Name}): {detail}");
        }
    }

    /// <summary>
    /// A question SAV could not put to the user is NOT an answer, and does not
    /// become one here.
    ///
    /// <para>This returned <c>false</c> -- "a question that cannot be asked
    /// answers no" -- which read as conservative and was the opposite. A
    /// fourth audit reproduced it: on the commonest restore trigger a declined
    /// <c>AskRestore</c> returns <c>Continue: true</c>, the caller opens the
    /// store, SQLite creates an empty database, and the offer is gone for good
    /// -- while the one message that names the kept copy is the dialog that
    /// just failed, so the user saw NOTHING. Converted to an outcome of its own
    /// instead, which the caller can act on.</para>
    /// </summary>
    private bool Asked(Func<bool> ask, bool continuing = false)
    {
        try
        {
            var answer = ask();

            // Only a DECLINED continue explains a refusal: the user chose not
            // to start, so they know why SAV did not. An answered question of
            // any other shape explains nothing about a later refusal, and
            // treating it as though it did is what produced the silent exit.
            if (!answer && continuing) RefusalExplained = true;
            return answer;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            throw new PromptUnavailableException(ex);
        }
    }
}
