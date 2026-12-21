using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SAV.Core;
using SAV.Infrastructure;
using SAV.Recovery;

// A GRID, not a hand-picked state.
//
// Every round of this work, the defect lived in a state nobody had thought to
// try: .bak corrupt with .bak.1 good; a ZERO-BYTE primary rather than a
// garbage-filled one, which is the difference between SQLite throwing and
// SQLite quietly building a schema; a complete .bak.new nobody looked at. So
// this stops guessing and enumerates.
//
// It lived in a scratch folder for three rounds, which is the reason it is
// here now: it is the acceptance check for the whole recovery area, and an
// acceptance check that only exists in %TEMP% is one reboot from gone. Run by
// tools\build.ps1 grid, and by the release path.
//
// Not an xUnit test, deliberately. 960 rows of real SQLite files take minutes,
// and putting that in the suite would turn a fifteen-second loop into one
// nobody runs. Out here it is a gate rather than a tax.
//
// Everything runs through the product's own calls -- StartupRecoveryPolicy.Decide
// and AccountStore -- over real files in a temp directory. Nothing of the
// user's is read or written.

/// <summary>
/// What varies ACROSS startups within one row. The base grid varies the files
/// on disk; these vary what happens while SAV is looking at them, which is
/// where three of the findings in this area actually lived.
/// </summary>
internal enum Pass
{
    /// <summary>Everything answers yes, nothing fails. The original 192 rows.</summary>
    Plain,

    /// <summary>
    /// The user says NO to "start anyway" on the first startup, then yes. A
    /// refusal writes nothing, so a row that refuses and stops proves nothing
    /// -- it has to carry on afterwards for the loss to have a chance to
    /// happen. The old grid answered yes always, which is why it reported
    /// "refused-to-start rows: 0" and nobody noticed that was a gap.
    /// </summary>
    NoThenYes,

    /// <summary>
    /// The validator throws on the first startup only. This is the audit's own
    /// shape -- one transient fault, four startups to the loss -- and the only
    /// pass that reaches Judgement.Unknown through the catch rather than
    /// through a lock.
    /// </summary>
    ThrowsOnce,

    /// <summary>
    /// The backup files are held open with FileShare.None during the first
    /// startup, then released. Reaches CanBeRead returning false, which is the
    /// OTHER road to Unknown, and the only one that then fails to copy the
    /// file -- so it is the pass that exercises the CannotProtect refusal.
    /// </summary>
    LockedOnce,

    /// <summary>
    /// Only <c>.bak.1</c> is held open, and only on the first startup. The
    /// difference from <see cref="LockedOnce"/> is the whole point: with the
    /// live backup readable, a restore can SUCCEED and then fail to protect
    /// the generation behind it, which is the one branch in the policy that
    /// used to carry on in silence with nothing durable to show for it.
    ///
    /// <para>LockedOnce cannot reach it. Holding every backup open means the
    /// restore itself has nothing to read, so it never succeeds, so the
    /// post-restore protection never runs. One file alone is the fault that
    /// finds this.</para>
    /// </summary>
    RotatedLockedOnce,

    /// <summary>
    /// Every message to the user fails on the first startup, the way a dead
    /// display stack makes MessageBox.Show throw.
    ///
    /// <para>Added because the first five passes could not see the fifth
    /// audit's first three findings AT ALL: no pass ever made a prompt fail,
    /// so the policy's swallow-and-continue behaviour was never exercised
    /// against a refusal. The defect was a refusal SAV took in total silence
    /// -- no dialog, no log line, no crash note -- on the exit it takes
    /// specifically to tell the user about records they must move by hand.
    /// This pass is what makes "did the words reach the user" a measured
    /// property of the gate rather than an assumption in a comment.</para>
    /// </summary>
    SaysFailOnce,
}

internal sealed class Prompt : IRecoveryPrompt
{
    public bool RestoreAnswer;
    public bool ContinueAnswer = true;

    /// <summary>Every path SAV NAMED to the user as a copy of their accounts.</summary>
    public readonly List<string> Named = [];

    /// <summary>Every path SAV kept while saying it could not read it.</summary>
    public readonly List<string> Unread = [];

    /// <summary>
    /// Every message that actually REACHED the user. Not what SAV tried to
    /// say: a Say* call that throws adds nothing here.
    ///
    /// <para>That distinction is the whole of the fifth audit's first finding.
    /// This list used to be appended to on entry, so the no-silent-stops
    /// assertion below counted an ATTEMPTED CannotProtect as "the user was
    /// told" -- the same assumption the shipping caller made in a comment, and
    /// wrong in the same way. An oracle phrased in the implementation's own
    /// vocabulary ratifies the implementation's own blind spot.</para>
    /// </summary>
    public readonly List<string> Said = [];

    /// <summary>When set, every Say* fails the way a dead display stack does.</summary>
    public bool SaysFail;

    /// <summary>Records a message as delivered, or fails it. Never both.</summary>
    private void Say(string what)
    {
        if (SaysFail) throw new InvalidOperationException("no dialog");
        Said.Add(what);
    }

    public bool AskRestore(RecoveryAssessment a) { Said.Add("AskRestore"); return RestoreAnswer; }
    public bool AskContinue(RecoveryAssessment a) { Said.Add("AskContinue"); return ContinueAnswer; }
    public void SayCheckFailed(Exception e) => Say("CheckFailed");
    public void SayRestoreFailed(Exception e) => Say("RestoreFailed");
    /// <summary>
    /// The restore outcome, kept whole rather than reduced to a bool.
    ///
    /// <para>This recorded only <c>"Restored:" + r.Restored</c>, and an audit
    /// pointed out what that cost: the Explanation and the file names were
    /// discarded, so no row in 960 could notice a result claiming "SAV left
    /// your files as they were" over a replaced database, or naming a file that
    /// is not on disk. Both of those were real defects in the code this grid
    /// was gating.</para>
    /// </summary>
    public RestoreResult? Outcome { get; private set; }

    public void SayRestoreOutcome(RestoreResult r)
    {
        Say("Restored:" + r.Restored);
        Outcome = r;
    }

    public void SayDeclined(RecoveryAssessment a, IReadOnlyList<KeptCopy> kept)
    {
        Say("Declined");
        Record(kept);
    }

    public void SayKeptAside(IReadOnlyList<KeptCopy> kept)
    {
        Say("KeptAside");
        Record(kept);
    }

    // The two headings are not interchangeable, which is the whole of N1: one
    // claims the file holds the user's accounts and the other admits SAV could
    // not read it. Collected apart so the assertions can hold each to what it
    // actually says.
    private void Record(IReadOnlyList<KeptCopy> kept)
    {
        foreach (var copy in kept)
        {
            if (copy.HoldsRecords) Named.Add(copy.Path);
            else Unread.Add(copy.Path);
        }
    }

    // Deliberately NOT added to Named. This message says these files MAY be
    // copies -- it is the one that is allowed to name a file SAV has not read.
    public void SayCopiesPresent(IReadOnlyList<string> c) => Say("CopiesPresent");

    public void SayCannotProtect(IReadOnlyList<KeptCopy> c) => Say("CannotProtect");

    // Named, like SayKeptAside, because this message DOES vouch for the file
    // when HoldsRecords is set -- it tells the user their accounts are in it
    // and invites them to copy it. The no-silent-stops and misnaming
    // assertions both have to see it.
    public void SayProtectionDeferred(KeptCopy file)
    {
        Say("ProtectionDeferred");
        Record([file]);
    }

    // Deliberately NOT routed through Record. The note is SAV's own bookkeeping
    // file, not a copy of the user's records, so the misnaming assertion must
    // not be handed it -- that assertion fails anything SAV names that is not a
    // readable database, and the note is text by design.
    public void SayNoteStuck(string notePath)
    {
        Say("NoteStuck");
        StuckNote = notePath;
    }

    public string? StuckNote { get; private set; }
}

internal sealed record Row(string Db, string Bak, string Rot, string New, bool Restore, Pass Pass);

internal static class Program
{
    private const int Startups = 5;

    // Record sets. B_super is deliberately a superset of A: the audit's F1b,
    // where both files are perfectly readable and the OLDER one holds more.
    private static readonly string[] SetA = ["A1", "A2"];
    private static readonly string[] SetBSuper = ["A1", "A2", "B3"];
    private static readonly string[] SetBOther = ["B1", "B2", "B3"];
    private static readonly string[] SetC = ["C1", "C2", "C3", "C4"];

    private static string _dir = "";
    private static string Db => Path.Combine(_dir, "accounts.db");
    private static string Bak => Db + ".bak";
    private static string Rot => Bak + ".1";
    private static string New => Bak + ".new";

    private static int _failed;
    private static int _ran;

    /// <summary>Per-pass tallies, so a pass that stops exercising its own point says so.</summary>
    private static readonly Dictionary<Pass, int> Refused = [];
    private static readonly Dictionary<Pass, int> SaidUnread = [];
    private static readonly Dictionary<Pass, int> SaidCannotProtect = [];
    private static readonly Dictionary<Pass, int> SaidDeferred = [];

    /// <summary>
    /// How many startups named a file as holding the user's records.
    ///
    /// <para>A re-verification pointed out that nothing counted this, and so
    /// the whole MISNAMED assertion could be satisfied by naming nothing at
    /// all. A policy that set <c>HoldsRecords</c> to false everywhere -- or one
    /// that stopped making copies -- would pass the grid silently. Over-naming
    /// is checked; under-naming was not.</para>
    /// </summary>
    private static readonly Dictionary<Pass, int> SaidNamed = [];

    /// <summary>
    /// Optionally one pass name, so a revert-check does not have to sit
    /// through all five. No argument runs the whole grid, which is what the
    /// gate does.
    /// </summary>
    private static int Main(string[] args)
    {
        SQLitePCL.Batteries_V2.Init();

        Pass[] passes = Enum.GetValues<Pass>();
        if (args.Length > 0)
        {
            if (!Enum.TryParse<Pass>(args[0], ignoreCase: true, out var only))
            {
                Console.WriteLine($"unknown pass '{args[0]}'; expected one of {string.Join(", ", Enum.GetNames<Pass>())}");
                return 2;
            }
            passes = [only];
            Console.WriteLine($"running the {only} pass only -- NOT the gate");
        }

        string[] dbStates = ["absent", "zero", "garbage"];
        string[] bakStates = ["absent", "zero", "garbage", "A"];
        string[] rotStates = ["absent", "garbage", "Bsuper", "Bother"];
        string[] newStates = ["absent", "C"];

        foreach (var pass in passes)
        {
            Refused[pass] = 0;
            SaidUnread[pass] = 0;
            SaidCannotProtect[pass] = 0;
            SaidDeferred[pass] = 0;
            SaidNamed[pass] = 0;
        }

        // The passes are run OVER the base grid, not crossed with each other.
        // Crossing them would be four times the rows for states that answer no
        // question the single-fault rows do not: the findings here have all
        // been one thing going wrong, several startups deep.
        foreach (var pass in passes)
        foreach (var db in dbStates)
        foreach (var bak in bakStates)
        foreach (var rot in rotStates)
        foreach (var nw in newStates)
        foreach (var restore in new[] { true, false })
            Run(new Row(db, bak, rot, nw, restore, pass));

        Console.WriteLine();
        foreach (var pass in passes)
            Console.WriteLine(
                $"  {pass,-18} refused={Refused[pass],-5} kept-unread={SaidUnread[pass],-5} "
                + $"named={SaidNamed[pass],-5} could-not-protect={SaidCannotProtect[pass],-5} "
                + $"deferred={SaidDeferred[pass]}");

        // Floors, so a pass cannot quietly stop reaching the state it exists
        // for. Each of these was zero in the version of this grid that ran for
        // three rounds, and nothing said so.
        // Real numbers, not `> 0`. A fourth audit pointed out that the previous
        // commit accepted "a floor of one is not a floor" for `named` and then
        // left these four at `== 0` -- so a collapse from 168 kept-unread
        // copies to a single one would still have passed. Measured values are
        // in the comments; each floor sits below its pass's minimum and far
        // above a collapse. Raise them if a pass's shape changes on purpose.
        var hollow = new List<string>();
        if (Ran(Pass.NoThenYes) && Refused[Pass.NoThenYes] < 40)            // measured 96
            hollow.Add($"only {Refused[Pass.NoThenYes]} rows refused to start in the NoThenYes pass");
        if (Ran(Pass.ThrowsOnce) && SaidUnread[Pass.ThrowsOnce] < 80)       // measured 168
            hollow.Add($"only {SaidUnread[Pass.ThrowsOnce]} rows kept an unread copy in the ThrowsOnce pass");
        if (Ran(Pass.LockedOnce) && SaidCannotProtect[Pass.LockedOnce] < 80) // measured 182
            hollow.Add($"only {SaidCannotProtect[Pass.LockedOnce]} rows hit the CannotProtect refusal in the LockedOnce pass");
        if (Ran(Pass.RotatedLockedOnce) && SaidDeferred[Pass.RotatedLockedOnce] < 9) // measured 18
            hollow.Add($"only {SaidDeferred[Pass.RotatedLockedOnce]} rows deferred a protection in the RotatedLockedOnce pass");

        // The muted pass earns its place only if rows actually REFUSE while
        // deaf: that is the state the silent exit lives in. Without the lock
        // this pass refused 0 rows and asserted nothing at all, which is the
        // shape of a gate that passes because it never arrives.
        if (Ran(Pass.SaysFailOnce) && Refused[Pass.SaysFailOnce] < 60) // measured 126
            hollow.Add($"only {Refused[Pass.SaysFailOnce]} rows refused to start in the SaysFailOnce pass");

        // The two floors a re-verification named, and the reason they are not
        // about one pass. MISNAMED only ever fires on naming too much, so a
        // policy that named nothing -- HoldsRecords false everywhere, or no
        // copies made at all -- passed every assertion here. And the Plain
        // pass, the one with no injected fault, had no floor of its own, so if
        // it had quietly stopped doing anything the other three would still
        // have carried the run.
        // A floor of one is not a floor, which an audit said plainly: the
        // measured values are 64 to 144 per pass, so `== 0` let a regression
        // from 132 naming startups down to a single one pass unnoticed. The
        // VDF grid in the same change set used real numbers; this did not.
        // Fifty, below the lowest pass and far above a collapse.
        const int namedFloor = 50;
        foreach (var pass in passes)
            if (SaidNamed[pass] < namedFloor)
                hollow.Add(
                    $"only {SaidNamed[pass]} startups named a copy of the user's records "
                    + $"in the {pass} pass");

        bool Ran(Pass pass) => passes.Contains(pass);

        Console.WriteLine();
        foreach (var line in hollow) Console.WriteLine("HOLLOW: " + line);
        Console.WriteLine($"rows run: {_ran}   FAILURES: {_failed}   hollow passes: {hollow.Count}");

        return _failed > 0 || hollow.Count > 0 ? 1 : 0;
    }

    private static void Run(Row row)
    {
        _ran++;
        _dir = Path.Combine(Path.GetTempPath(), "sav-grid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);

        try
        {
            Place(Db, row.Db);
            Place(Bak, row.Bak);
            Place(Rot, row.Rot);
            Place(New, row.New);

            // A write-ahead log beside the primary, whenever there is a primary
            // at all. Not decoration: an audit found that AccountStore.Dispose
            // clears SQLite's pool and leaves no sidecars, and Place writes
            // only the four database names -- so NO row in 960 ever had a -wal
            // on disk, and RecoveryEngine's entire Companions loop, its
            // `displaced` list and every PutBack path over it were never
            // executed by the gate. That is where the stranded write-ahead log
            // defect lived.
            //
            // Content is deliberately junk rather than a real log. The primary
            // in every row is absent, zero-byte or garbage, never a valid
            // database, so nothing here will ever try to replay it -- and a
            // real log would be a fixture this grid cannot honestly build.
            if (row.Db != "absent") File.WriteAllText(Db + "-wal", "stands in for a write-ahead log");

            // Every alias that is readable somewhere at the start. These must
            // still be readable somewhere at the end.
            //
            // Computed from the ROW rather than by reading the folder, and
            // that is a correction rather than a shortcut. Reading the folder
            // meant opening every intact file through new AccountStore(path),
            // which puts a -wal and a -shm beside .bak, .bak.1 and .bak.new
            // before startup 1 ever runs: the grid measured its own starting
            // state by changing it, and all 192 rows ran from a state no row
            // named. (Re-running with this fix changed no result, which is
            // worth writing down -- the observer was not hiding a loss. It was
            // still wrong, and would have hidden the next one.)
            var owed = Owed(row);

            var faults = new List<string>();
            var unreadEver = new List<string>();

            for (var startup = 1; startup <= Startups; startup++)
            {
                var first = startup == 1;
                var prompt = new Prompt
                {
                    RestoreAnswer = row.Restore,
                    ContinueAnswer = !(first && row.Pass == Pass.NoThenYes),
                    SaysFail = first && row.Pass == Pass.SaysFailOnce,
                };

                Func<string, bool> validator = first && row.Pass == Pass.ThrowsOnce
                    ? _ => throw new InvalidOperationException("validator broke")
                    : AccountStore.IsIntactDatabase;

                RecoveryDecision decision;
                var locks = first
                    ? row.Pass switch
                    {
                        Pass.LockedOnce => HoldBackupsOpen(),
                        Pass.RotatedLockedOnce => HoldOpen([Rot]),

                        // The same lock as RotatedLockedOnce, because that is
                        // the shape that reaches the CannotProtect refusal --
                        // and a muted pass that never refuses cannot exercise
                        // the no-silent-stops assertion at all. Mute alone put
                        // 0 rows through a refusal; mute PLUS this lock is the
                        // state the fifth audit reproduced by hand.
                        Pass.SaysFailOnce => HoldOpen([Rot]),

                        _ => [],
                    }
                    : [];
                try
                {
                    decision = StartupRecoveryPolicy.Decide(Db, Bak, validator, prompt);
                }
                finally
                {
                    foreach (var held in locks) held.Dispose();
                }

                // SAV must never name a file as a copy of the user's accounts
                // unless it really is one.
                foreach (var named in prompt.Named)
                    if (!File.Exists(named) || !AccountStore.IsIntactDatabase(named))
                        faults.Add($"MISNAMED s{startup} {Path.GetFileName(named)}");

                // The restore result's own claims, checked against the disk --
                // the thing this grid could not see at all until an audit said
                // so, because the outcome was reduced to a bool before it got
                // here. Two separate defects lived in exactly this gap.
                if (prompt.Outcome is { } outcome)
                {
                    // Anything a result names has to be there. The dialog
                    // prints these paths as "your file is here".
                    foreach (var named in outcome.FilesLeftBehind)
                        if (!File.Exists(named))
                            faults.Add($"NAMED-MISSING s{startup} {Path.GetFileName(named)}");

                    if (outcome.QuarantinedOriginal is { } kept && !File.Exists(kept))
                        faults.Add($"NAMED-MISSING s{startup} {Path.GetFileName(kept)}");

                    // And a failed restore may claim nothing changed only when
                    // nothing did. A quarantined original or a leftover copy
                    // is a change, whatever the sentence says.
                    var claimsUntouched =
                        outcome.Explanation.Contains("left your files as they were", StringComparison.Ordinal)
                        || outcome.Explanation.Contains("Nothing was changed", StringComparison.Ordinal);

                    // Scoped to what THIS startup left behind. The quarantine
                    // check that used to be ORed in here was
                    // `Directory.GetFiles(_dir, "*.damaged-*").Length > 0`,
                    // which is row-wide: a later startup's honest "nothing was
                    // changed" over an earlier startup's successful-restore
                    // quarantine file would have fired it. Unreachable today
                    // (a successful restore leaves the primary healthy, so no
                    // second restore happens in a row) but a false positive
                    // waiting on the intact-primary rows CLAUDE.md contemplates
                    // adding -- and a gate that cries wolf gets ignored.
                    if (!outcome.Restored && claimsUntouched
                        && (outcome.FilesLeftBehind.Count > 0
                            || outcome.QuarantinedOriginal is not null))
                        faults.Add($"FALSE-UNCHANGED s{startup}");
                }

                // A file kept BECAUSE SAV could not read it must not then be
                // lost. It is the case where SAV knows least, so it is the case
                // where throwing the file away costs most.
                unreadEver.AddRange(prompt.Unread);
                if (prompt.Unread.Count > 0) SaidUnread[row.Pass]++;
                if (prompt.Named.Count > 0) SaidNamed[row.Pass]++;
                if (prompt.Said.Contains("CannotProtect")) SaidCannotProtect[row.Pass]++;
                if (prompt.Said.Contains("ProtectionDeferred")) SaidDeferred[row.Pass]++;

                // A deferred protection is a promise to try again, and the
                // promise is only as good as the note on disk. Saying it
                // without writing one is the original defect wearing a
                // message.
                if (prompt.Said.Contains("ProtectionDeferred")
                    && !File.Exists(OwedProtection.PathFor(Db)))
                    faults.Add($"DEFERRED-WITHOUT-NOTE s{startup}");

                // And the refresh must actually be withheld while one is
                // outstanding, or the note is decoration.
                if (File.Exists(OwedProtection.PathFor(Db)) && decision.BackupIsSafeToRefresh)
                    faults.Add($"REFRESH-WHILE-OWED s{startup}");

                if (!decision.Continue)
                {
                    Refused[row.Pass]++;

                    // No silent stops. SAV may refuse only after saying why, or
                    // because the user answered no to the question it asked.
                    //
                    // Said holds what was DELIVERED, so this is evidence the
                    // policy does not supply: the row watches the user's side.
                    // When nothing reached them, the refusal is only acceptable
                    // if SAV itself reported that -- which is what the caller
                    // needs in order to say anything at all.
                    var explained = prompt.Said.Contains("CannotProtect")
                                 || (prompt.Said.Contains("AskContinue") && !prompt.ContinueAnswer);

                    // NeedsExplaining is what the caller branches on, so it is
                    // what this row has to check. The previous version asserted
                    // Unexplained instead -- and when the caller switched to a
                    // different predicate, the gate went on green while 114 of
                    // these 126 refusals showed the user nothing. Two
                    // components had a contract and one changed; the gate was
                    // watching the half that did not.
                    if (!explained && !decision.NeedsExplaining && !decision.CouldNotAsk)
                        faults.Add($"SILENT-STOP s{startup}");

                    // The mirror, so this cannot be satisfied by always
                    // claiming a refusal is unexplained: when SAV DID tell the
                    // user, it must not ask the caller to tell them again.
                    if (explained && decision.NeedsExplaining)
                        faults.Add($"DOUBLE-TOLD s{startup}");

                    // The caller consumes TWO properties: NeedsExplaining for
                    // the dialog, and Undelivered for the errors.log line that
                    // the dialog then promises the user ("Details were written
                    // to errors.log"). The gate used to assert Unexplained --
                    // the log property -- and was changed to assert the dialog
                    // property, leaving the promise checked by one hand-written
                    // unit state while KNOWN_LIMITATIONS claimed the grid
                    // covered both. An eighth audit measured this at 0 hits
                    // across all 1,152 rows, so it holds today; it is here so
                    // that it keeps holding.
                    if (decision.NeedsExplaining
                        && !decision.CouldNotAsk
                        && decision.Undelivered is not { Count: > 0 })
                        faults.Add($"LOG-GAP s{startup}");

                    // Carry on to the next startup rather than ending the row.
                    // A refusal writes nothing, so stopping here would end the
                    // row before the four-startup loss had a chance to run --
                    // which is the shape every finding in this area has had.
                    continue;
                }

                AccountStore store;
                try { store = new AccountStore(Db); }
                catch (Exception) { continue; }   // store refused to open; nothing writes

                using (store)
                {
                    // The obvious thing to do in front of an empty list, and
                    // the step that takes Count() off zero and past the
                    // record-count guard.
                    if (startup == 2) store.Save(Record("ADDED", 49999));

                    if (decision.BackupIsSafeToRefresh) store.BackupToIfSafe(Bak, out _);
                }
            }

            foreach (var kept in unreadEver.Distinct(StringComparer.OrdinalIgnoreCase))
                if (!File.Exists(kept))
                    faults.Add($"LOST-UNREAD {Path.GetFileName(kept)}");

            var survived = AliasesOnDisk();
            foreach (var alias in owed.Except(survived).OrderBy(x => x, StringComparer.Ordinal))
                faults.Add("LOST " + alias);

            if (faults.Count > 0)
            {
                _failed++;
                Console.WriteLine(
                    $"FAIL {row.Pass,-10} db={row.Db,-7} bak={row.Bak,-7} rot={row.Rot,-7} "
                    + $"new={row.New,-6} restore={row.Restore,-5} [{string.Join("; ", faults)}]");
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Holds whichever backup files exist open so nothing can read or copy
    /// them. FileShare.None is the point: CanBeRead opens with
    /// FileShare.ReadWrite, so this is what makes it answer no and the
    /// judgement come back Unknown through the road a lock takes rather than
    /// the road a throwing validator takes.
    /// </summary>
    private static List<FileStream> HoldBackupsOpen() => HoldOpen([Bak, Rot, New]);

    private static List<FileStream> HoldOpen(string[] paths)
    {
        var held = new List<FileStream>(paths.Length);
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            try { held.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return held;
    }

    /// <summary>
    /// Every alias this row put into a file SAV can actually read. The
    /// unreadable states hold nothing, so they owe nothing.
    /// </summary>
    private static HashSet<string> Owed(Row row)
    {
        var owed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var state in new[] { row.Db, row.Bak, row.Rot, row.New })
            foreach (var alias in AliasesOf(state))
                owed.Add(alias);
        return owed;
    }

    private static string[] AliasesOf(string state) => state switch
    {
        "A" => SetA,
        "Bsuper" => SetBSuper,
        "Bother" => SetBOther,
        "C" => SetC,
        _ => [],
    };

    private static void Place(string path, string state)
    {
        switch (state)
        {
            case "absent": return;
            case "zero": File.WriteAllBytes(path, []); return;
            case "garbage": File.WriteAllText(path, "this is not a database at all"); return;
            case "A": Make(path, SetA); return;
            case "Bsuper": Make(path, SetBSuper); return;
            case "Bother": Make(path, SetBOther); return;
            case "C": Make(path, SetC); return;
            default: throw new ArgumentOutOfRangeException(nameof(state), state);
        }
    }

    private static void Make(string path, string[] aliases)
    {
        using var store = new AccountStore(path);
        var id = 41000u;
        foreach (var alias in aliases) store.Save(Record(alias, id++));
    }

    private static AccountRecord Record(string alias, uint accountId) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = "login" + accountId,
    };

    /// <summary>
    /// Every alias readable in any intact database in the folder -- the live
    /// files, the rotation, the staging names and every .kept- copy.
    ///
    /// <para>Only ever called at the END of a row, because it opens databases
    /// and so leaves sidecars behind. Measuring the start this way was the
    /// observer bug; measuring the end is harmless, since nothing runs after
    /// it.</para>
    /// </summary>
    private static HashSet<string> AliasesOnDisk()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var found = new HashSet<string>(StringComparer.Ordinal);

        foreach (var path in Directory.GetFiles(_dir))
        {
            if (path.EndsWith("-wal", StringComparison.Ordinal)) continue;
            if (path.EndsWith("-shm", StringComparison.Ordinal)) continue;
            if (!AccountStore.IsIntactDatabase(path)) continue;

            try
            {
                using var store = new AccountStore(path);
                foreach (var record in store.List()) found.Add(record.Alias);
            }
            catch (Exception) { /* unreadable: holds nothing we can count on */ }
            finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); }
        }

        return found;
    }
}
