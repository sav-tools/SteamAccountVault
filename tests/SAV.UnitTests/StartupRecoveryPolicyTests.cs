using System.Linq;
using SAV.Core;
using SAV.Infrastructure;
using SAV.Recovery;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The junction that lost data: the recovery decision and the startup backup.
///
/// <para>Both sides had their own tests and both were right alone. The pair was
/// destructive, and nothing could test the pair, because the decision lived in
/// a WPF class the unit tests cannot reference. These tests exist because that
/// was the actual defect -- not the missing guard, but the untestable
/// junction.</para>
///
/// <para>Every assertion below is about <c>BackupIsSafeToRefresh</c>. If it is
/// true when the database SAV is about to open is not known to be the user's
/// real data, the user's backup is destroyed on this startup.</para>
/// </summary>
public sealed class StartupRecoveryPolicyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sav-policy-" + Guid.NewGuid().ToString("N"));

    private string Db => Path.Combine(_dir, "accounts.db");
    private string Bak => Db + ".bak";

    public StartupRecoveryPolicyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    /// <summary>Records what the policy asked and said, and answers as told.</summary>
    private sealed class Prompt : IRecoveryPrompt
    {
        public bool RestoreAnswer { get; init; }
        public bool ContinueAnswer { get; init; }

        public int RestoreAsked { get; private set; }
        public int ContinueAsked { get; private set; }
        public bool SaidDeclined { get; private set; }
        public bool SaidCopiesPresent { get; private set; }
        public IReadOnlyList<string> CopiesNamed { get; private set; } = [];
        public bool SaidCheckFailed { get; private set; }
        public bool SaidRestoreFailed { get; private set; }
        public IReadOnlyList<string> CouldNotProtect { get; private set; } = [];
        public string? KeptAside => KeptAsideAll.Count > 0 ? KeptAsideAll[0].Path : null;
        public IReadOnlyList<KeptCopy> KeptAsideAll { get; private set; } = [];

        /// <summary>
        /// The paths SAV said it could vouch for, and the ones it only kept
        /// because it could not read them. Collected separately so a test can
        /// assert which heading the user would have been shown: the whole
        /// point of the distinction is that the two are not interchangeable,
        /// and a fake that flattened them would let the old wording back in.
        /// </summary>
        public IReadOnlyList<string> VouchedFor =>
            [.. KeptAsideAll.Where(c => c.HoldsRecords).Select(c => c.Path)];

        public IReadOnlyList<string> KeptUnread =>
            [.. KeptAsideAll.Where(c => !c.HoldsRecords).Select(c => c.Path)];
        public RestoreResult? Outcome { get; private set; }

        public bool AskRestore(RecoveryAssessment a) { RestoreAsked++; return RestoreAnswer; }
        public bool AskContinue(RecoveryAssessment a) { ContinueAsked++; return ContinueAnswer; }
        public void SayCheckFailed(Exception e) => SaidCheckFailed = true;
        public void SayRestoreFailed(Exception e) => SaidRestoreFailed = true;
        public void SayDeclined(RecoveryAssessment a, IReadOnlyList<KeptCopy> keptAside)
        {
            SaidDeclined = true;
            KeptAsideAll = keptAside;
        }
        public void SayKeptAside(IReadOnlyList<KeptCopy> keptAside) => KeptAsideAll = keptAside;
        public void SayRestoreOutcome(RestoreResult r) => Outcome = r;
        public void SayCopiesPresent(IReadOnlyList<string> copies)
        {
            SaidCopiesPresent = true;
            CopiesNamed = copies;
        }
        public void SayCannotProtect(IReadOnlyList<KeptCopy> copies) =>
            CouldNotProtect = [.. copies.Select(c => c.Path)];

        /// <summary>
        /// Kept apart from <see cref="CouldNotProtect"/> on purpose. The two
        /// messages name the same kind of file and differ in what SAV does
        /// next -- one closes, one carries on with backups paused -- so a fake
        /// that merged them would let a test pass while the user was shown the
        /// wrong one.
        /// </summary>
        public IReadOnlyList<string> ProtectionDeferred { get; private set; } = [];

        public void SayProtectionDeferred(KeptCopy file) =>
            ProtectionDeferred = [.. ProtectionDeferred, file.Path];

        /// <summary>
        /// Notes SAV could not delete. Kept apart from <see cref="KeptAsideAll"/>
        /// and from <see cref="ProtectionDeferred"/>: this one says the copy was
        /// made and only SAV's own bookkeeping is stuck, which is a different
        /// thing to tell the user and a different thing for a test to assert.
        /// </summary>
        public IReadOnlyList<string> NoteStuck { get; private set; } = [];

        public void SayNoteStuck(string notePath) =>
            NoteStuck = [.. NoteStuck, notePath];
    }

    private RecoveryDecision Decide(IRecoveryPrompt prompt) =>
        StartupRecoveryPolicy.Decide(Db, Bak, AccountStore.IsIntactDatabase, prompt);

    private void MakeDatabase(string path, int records)
    {
        using var store = new AccountStore(path);
        for (var i = 0; i < records; i++)
        {
            store.Save(new AccountRecord
            {
                Id = Guid.NewGuid(),
                Alias = "alias" + i,
                Identity = SteamIdentity.FromAccountId((uint)(30001 + i)),
                AccountName = "login" + i,
            });
        }
    }

    private int RecordsIn(string path)
    {
        using var store = new AccountStore(path);
        return store.Count();
    }

    // ------------------------------------------------------- the safe branches

    [Fact]
    public void A_healthy_database_may_refresh_its_backup()
    {
        MakeDatabase(Db, 2);
        var prompt = new Prompt();

        var decision = Decide(prompt);

        Assert.True(decision.Continue);
        Assert.True(decision.BackupIsSafeToRefresh);
        Assert.Equal(0, prompt.RestoreAsked);
    }

    [Fact]
    public void A_genuinely_fresh_install_may_refresh_its_backup()
    {
        var prompt = new Prompt();

        var decision = Decide(prompt);

        Assert.True(decision.Continue);
        Assert.True(decision.BackupIsSafeToRefresh);
        Assert.False(prompt.SaidCopiesPresent);
    }

    [Fact]
    public void A_successful_restore_may_refresh_its_backup()
    {
        MakeDatabase(Bak, 3);
        var prompt = new Prompt { RestoreAnswer = true };

        var decision = Decide(prompt);

        Assert.Equal(1, prompt.RestoreAsked);
        Assert.True(prompt.Outcome?.Restored);
        Assert.True(decision.Continue);
        Assert.True(decision.BackupIsSafeToRefresh);
        Assert.Equal(3, RecordsIn(Db));
    }

    // ----------------------------------------------------- the unsafe branches

    [Fact]
    public void Declining_a_restore_forbids_refreshing_the_backup()
    {
        // The defect itself. True here means the empty database AccountStore is
        // about to create gets copied over the user's only good backup, on this
        // startup, after a dialog telling them it would be left untouched.
        MakeDatabase(Bak, 3);
        var prompt = new Prompt { RestoreAnswer = false };

        var decision = Decide(prompt);

        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
        Assert.True(prompt.SaidDeclined);
        Assert.Equal(3, RecordsIn(Bak));
    }

    [Fact]
    public void Declining_a_restore_sets_a_durable_copy_aside()
    {
        // Refusing the backup refresh only covers this startup. The copy is
        // what covers the ones after it, where the empty database reports
        // healthy, nothing is offered, and adding a single account takes the
        // store's record-count guard out of play.
        MakeDatabase(Bak, 3);
        var prompt = new Prompt { RestoreAnswer = false };

        Decide(prompt);

        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside));
        Assert.DoesNotContain(KeptCopies.RotatedSuffix, Path.GetFileName(prompt.KeptAside));
    }

    [Fact]
    public void A_failed_restore_forbids_refreshing_the_backup()
    {
        // A restore that could not complete leaves exactly the unknown database
        // a declined one does.
        //
        // This test used to prove nothing. It wrote garbage to both files, which
        // the validator rejects on both, so the engine reported
        // PrimaryCorruptNoBackup and the policy went to the AskContinue branch
        // without ever offering a restore. The assertion passed because that
        // branch also forbids the refresh -- a different line of code entirely.
        // A re-audit caught it. So the restore is now genuinely reached and
        // genuinely fails: a validator that accepts the backup and rejects the
        // copy of it made at the primary's path, which is what a restore that
        // writes a damaged file looks like from here.
        File.WriteAllText(Db, "corrupt but present");
        File.WriteAllText(Bak, "stands in for a good backup");

        static bool OnlyTheBackupIsValid(string path) =>
            path.EndsWith(".bak", StringComparison.Ordinal);

        var prompt = new Prompt { RestoreAnswer = true };
        var decision = StartupRecoveryPolicy.Decide(Db, Bak, OnlyTheBackupIsValid, prompt);

        Assert.Equal(1, prompt.RestoreAsked);
        Assert.NotNull(prompt.Outcome);
        Assert.False(prompt.Outcome!.Restored);
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void Declining_a_restore_of_a_corrupt_primary_still_keeps_a_copy()
    {
        // The other way into OfferRestore. The primary is present but damaged,
        // so nothing is about to create an empty file -- and the copy still has
        // to be made, because the rotation will reach the backup either way
        // once the user starts adding accounts to the broken database.
        MakeDatabase(Bak, 3);
        File.WriteAllText(Db, "corrupt but present");

        var prompt = new Prompt { RestoreAnswer = false };
        var decision = Decide(prompt);

        Assert.Equal(1, prompt.RestoreAsked);
        Assert.True(prompt.SaidDeclined);
        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside!));
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void A_rotated_generation_alone_is_moved_out_of_the_rotation_namespace()
    {
        // The defect a re-audit found in the first fix. With no database and no
        // live backup but a rotated generation sitting there, the policy told
        // the user "SAV will not overwrite those copies" and then did, two
        // startups later: the empty database wrote a new .bak, and the start
        // after that rotated that empty .bak onto the .bak.1 holding their only
        // remaining records.
        //
        // Skipping this startup's backup was never enough. The promise and the
        // durable action have to happen together, so the file has to leave the
        // namespace the rotation writes to.
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);

        var prompt = new Prompt();
        var decision = Decide(prompt);

        Assert.True(prompt.SaidCopiesPresent);
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);

        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));
        var kept = Directory.GetFiles(_dir, "accounts.db.bak.1.kept-*");
        Assert.True(
            kept.Count() == 1,
            "expected exactly one entry in kept");
        Assert.Equal(2, RecordsIn(kept[0]));
    }

    [Fact]
    public void Copies_that_cannot_be_moved_to_safety_stop_startup()
    {
        // If the copies cannot be got out of the rotation namespace, starting
        // leaves them one or two startups from being overwritten. Being unusable
        // for one start costs the user minutes; the alternative costs them
        // everything. So SAV stops, and names the files.
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);
        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var prompt = new Prompt();
        var decision = Decide(prompt);

        Assert.NotEmpty(prompt.CouldNotProtect);
        Assert.True(prompt.CouldNotProtect.Contains(Bak + KeptCopies.RotatedSuffix), "expected the list to name this file");
        Assert.False(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
        Assert.True(File.Exists(Bak + KeptCopies.RotatedSuffix));
    }

    [Fact]
    public void Kept_copies_with_no_database_are_not_treated_as_a_fresh_install()
    {
        MakeDatabase(Bak, 2);
        var kept = KeptCopies.SetAside(Bak);
        Assert.NotNull(kept);
        File.Delete(Bak);

        var prompt = new Prompt();
        var decision = Decide(prompt);

        Assert.True(prompt.SaidCopiesPresent);
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
        Assert.Equal(2, RecordsIn(kept));
    }

    [Fact]
    public void A_locked_database_forbids_refreshing_the_backup()
    {
        MakeDatabase(Db, 2);
        using var hold = new FileStream(Db, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var prompt = new Prompt { ContinueAnswer = true };
        var decision = Decide(prompt);

        Assert.Equal(1, prompt.ContinueAsked);
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void Refusing_to_continue_stops_startup()
    {
        MakeDatabase(Db, 2);
        using var hold = new FileStream(Db, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var decision = Decide(new Prompt { ContinueAnswer = false });

        Assert.False(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void A_recovery_check_that_throws_forbids_refreshing_the_backup()
    {
        // If SAV cannot tell a healthy database from a damaged one, it has no
        // business copying one over the backup.
        MakeDatabase(Db, 2);
        var prompt = new Prompt();

        var decision = StartupRecoveryPolicy.Decide(
            Db, Bak, _ => throw new InvalidOperationException("validator broke"), prompt);

        Assert.True(prompt.SaidCheckFailed);
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void An_ordinary_fault_in_recovery_does_not_stop_SAV_running()
    {
        MakeDatabase(Db, 1);

        var decision = StartupRecoveryPolicy.Decide(
            Db, Bak, _ => throw new InvalidOperationException("broken"), new Prompt());

        Assert.True(decision.Continue);
    }

    [Fact]
    public void A_corrupted_process_state_is_not_swallowed()
    {
        // The catch filter deliberately excludes OutOfMemoryException and
        // StackOverflowException. Carrying on from those would be the global
        // handler's worst failure mode: an application still running on a
        // process whose state is no longer trustworthy, quietly writing to the
        // user's database. This asserts the exclusion, because an over-broad
        // filter here would look like robustness and be the opposite.
        MakeDatabase(Db, 1);

        Assert.Throws<OutOfMemoryException>(() => StartupRecoveryPolicy.Decide(
            Db, Bak, _ => throw new OutOfMemoryException(), new Prompt()));
    }

    // ------------------- the protection that was tied to the user's answer

    [Fact]
    public void A_restore_that_fails_still_leaves_a_durable_copy()
    {
        // The second audit's headline, and the worst shape this defect has
        // taken yet: the HELPFUL answer was the dangerous one.
        //
        // The durable copy was made only when the user DECLINED a restore, so
        // it was tied to their answer rather than to the state of the files.
        // Say yes, have the restore fail -- a locked accounts.db-wal beside the
        // primary is enough, and the engine correctly refuses to restore over
        // one -- and the original four-startup loss ran in full:
        //
        //   1. restore fails, "nothing was changed", no copy kept
        //   2. empty database looks healthy, nothing offered
        //   3. user adds an account, the store's guard stops applying
        //   4. two rotations and the records are gone
        //
        // Everything the user was told was true at the moment it was said.
        File.WriteAllText(Db, "corrupt but present");
        MakeDatabase(Bak, 3);

        // A validator that accepts the backup and rejects the copy of it made
        // at the primary's path: what a restore that writes a damaged file
        // looks like from here.
        static bool OnlyTheBackupIsValid(string path) =>
            path.EndsWith(".bak", StringComparison.Ordinal);

        var prompt = new Prompt { RestoreAnswer = true };
        var decision = StartupRecoveryPolicy.Decide(Db, Bak, OnlyTheBackupIsValid, prompt);

        Assert.False(prompt.Outcome?.Restored);
        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside!));
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void A_check_that_throws_still_leaves_a_durable_copy()
    {
        // Same shape, reached differently. If the validator throws once --
        // transiently: a sharing violation, a path error, anything
        // IsIntactDatabase does not catch -- SAV carries on without ever
        // offering a restore. It used to carry on without keeping a copy
        // either, which is the same four startups to the same loss. This
        // branch knows the assessment was never obtained, which is the
        // strongest reason there is to protect what is on disk first.
        MakeDatabase(Bak, 3);
        var prompt = new Prompt();

        var decision = StartupRecoveryPolicy.Decide(
            Db, Bak, _ => throw new InvalidOperationException("validator broke"), prompt);

        Assert.True(prompt.SaidCheckFailed);
        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside!));
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);

        // And the two assertions that have to disagree. The file really does
        // hold three records -- the line above opens it and counts them -- and
        // SAV must still say it does not know, because the validator threw
        // before it could find out. That is the whole of N1: the message named
        // this file as "a copy of your accounts" on the one path where SAV is
        // least entitled to say so, and keeping a file it cannot read is
        // exactly what the uncertainty is FOR.
        //
        // The grid cannot reach this. Its validator is AccountStore's, which
        // never throws, so every row it generates lands on a judgement SAV
        // genuinely made.
        Assert.True(
            !prompt.VouchedFor.Any(),
            "expected nothing in prompt.VouchedFor");
        Assert.True(
            prompt.KeptUnread.Count() == 1,
            "expected exactly one entry in prompt.KeptUnread");
    }

    [Fact]
    public void A_check_that_throws_with_nothing_to_protect_still_starts()
    {
        // The other side of it. Nothing to protect is not a failure: a
        // validator that throws with no backup on disk must not stop SAV from
        // running. Without this the protection added above would turn every
        // transient fault on a machine that has no backup yet into a refusal
        // to start.
        MakeDatabase(Db, 2);
        var prompt = new Prompt();

        var decision = StartupRecoveryPolicy.Decide(
            Db, Bak, _ => throw new InvalidOperationException("validator broke"), prompt);

        Assert.True(prompt.SaidCheckFailed);
        Assert.Null(prompt.KeptAside);
        Assert.True(
            !prompt.CouldNotProtect.Any(),
            "expected nothing in prompt.CouldNotProtect");
        Assert.True(decision.Continue);
    }

    [Fact]
    public void A_decline_that_cannot_keep_a_copy_stops_startup()
    {
        // The one line that turns "SAV refuses to start rather than leave the
        // user unprotected" from a claim into a behaviour, and it had no test
        // of its own until an audit tried mutating it.
        //
        // What that test bites on is the MESSAGE, not the decision: a later
        // audit checked and the previous commit already returned Continue only
        // when a copy had been made, so the earlier note here -- "changing it
        // back to Continue: true left all 194 passing" -- described a mutation
        // nobody had shipped rather than what the code used to do. Corrected
        // rather than deleted, because a comment that overstates its own
        // evidence is the thing this file is most careful about.
        //
        // It pins a second thing now. The protection skips files the validator
        // positively condemns, and IsIntactDatabase condemns a locked file
        // exactly as it condemns a malformed one -- it swallows the sharing
        // violation and answers "no". A held backup full of records would be
        // written off as worthless. Deleting the readability check in Judge
        // fails this test, which is how that was caught.
        MakeDatabase(Bak, 3);
        using var hold = new FileStream(Bak, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var prompt = new Prompt { RestoreAnswer = false };
        var decision = Decide(prompt);

        Assert.NotEmpty(prompt.CouldNotProtect);
        Assert.False(prompt.SaidDeclined);
        Assert.False(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void Copies_that_could_not_be_moved_are_never_named_as_kept()
    {
        // The dialog said "SAV has set those copies aside and will not
        // overwrite them:" and then listed, by name, the files it had NOT set
        // aside -- because the call fell back to naming the originals when
        // every move failed. That is the exact pattern this whole area exists
        // to stamp out, reintroduced by the fix for it.
        //
        // The existing stop-startup test drives this same path and never
        // noticed, because it only asserted what SayCannotProtect was told.
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);
        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var prompt = new Prompt();
        Decide(prompt);

        Assert.False(prompt.SaidCopiesPresent);
        Assert.False(prompt.CopiesNamed.Contains(Bak + KeptCopies.RotatedSuffix), "the list must not name this file");
        Assert.True(prompt.CouldNotProtect.Contains(Bak + KeptCopies.RotatedSuffix), "expected the list to name this file");
    }

    [Fact]
    public void A_complete_staged_backup_is_protected_rather_than_ignored()
    {
        // accounts.db.bak.new is never half-written: BackupTo writes into a
        // .tmp and only then renames. So a leftover .bak.new is either absent
        // or a COMPLETE database holding the newest copy of the user's
        // accounts, left behind when the process died between writing it and
        // installing it.
        //
        // It was filtered out of Beside as "staging", so the startup path
        // neither named it nor set it aside, and the next rotation wrote
        // straight over it. The filter's justification was wrong too: a
        // genuinely fresh installation cannot have a .bak.new, because only
        // BackupToIfSafe ever creates one.
        MakeDatabase(Bak + ".new", 3);
        File.Delete(Db);

        var prompt = new Prompt();
        var decision = Decide(prompt);

        Assert.True(prompt.SaidCopiesPresent);
        Assert.False(File.Exists(Bak + ".new"));
        var kept = Directory.GetFiles(_dir, "accounts.db.bak.new.kept-*");
        Assert.True(
            kept.Count() == 1,
            "expected exactly one entry in kept");
        Assert.Equal(3, RecordsIn(kept[0]));
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    // ------------------------------- the generation behind the live backup

    [Fact]
    public void A_corrupt_live_backup_does_not_hide_the_generation_behind_it()
    {
        // Proven with a scratch probe before it was fixed, not reasoned about.
        // Database gone, accounts.db.bak corrupt, accounts.db.bak.1 holding
        // three real accounts. Every protection in here keyed on .bak, so the
        // restore was offered, failed on the corrupt backup, and the copy then
        // kept "so the user does not lose their accounts" was a copy of the
        // corrupt file -- while the file that actually held the accounts stayed
        // in the rotation's path and died two startups later.
        //
        // The reasoning that allowed it was that the rotation always puts the
        // older copy into .1, so the live one must be the better copy. That is
        // true only while both are readable.
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        File.WriteAllText(Bak, "this is not a database");

        var prompt = new Prompt { RestoreAnswer = true };
        var decision = Decide(prompt);

        Assert.False(prompt.Outcome?.Restored);
        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside!));

        // Out of the rotation's reach, not merely copied out of it. A copy
        // would leave the original exactly where the next rotation writes.
        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void A_corrupt_backup_is_never_named_as_a_copy_of_the_accounts()
    {
        // The other half of the same fix. With nothing readable beside the
        // database there is nothing to protect, and the decline message must
        // not print "a copy of your accounts has been set aside here" over a
        // file that holds none. It used to copy the live backup
        // unconditionally and name it, which is how the probe above ended with
        // its only kept copy being of the corrupt file.
        File.WriteAllText(Bak, "this is not a database");

        var prompt = new Prompt { RestoreAnswer = false };
        var decision = Decide(prompt);

        Assert.True(prompt.SaidDeclined);
        Assert.True(
            !prompt.KeptAsideAll.Any(),
            "expected nothing in prompt.KeptAsideAll");
        Assert.True(
            !prompt.CouldNotProtect.Any(),
            "expected nothing in prompt.CouldNotProtect");
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void Both_generations_are_protected_not_only_the_live_one()
    {
        // Both readable, and the rotated one holding more. Refusing this
        // startup's refresh is not enough to save it: the next start reads
        // Healthy, the user adds an account so the store's record-count guard
        // stops applying, and the rotation puts the smaller live backup onto
        // the larger generation behind it. Protecting whatever is readable, in
        // the same breath as the promise, is the only form of this that holds.
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);

        var prompt = new Prompt { RestoreAnswer = false };
        var decision = Decide(prompt);

        Assert.True(prompt.SaidDeclined);
        Assert.Equal(2, prompt.KeptAsideAll.Count);

        var counts = new List<int>();
        foreach (var kept in prompt.KeptAsideAll) counts.Add(RecordsIn(kept.Path));
        Assert.Contains(2, counts);
        Assert.Contains(3, counts);

        // Both were opened and both held records, so both are named under the
        // heading that says so. Asserted because the other heading exists now:
        // a file SAV could not read is kept too, and must not be announced as
        // a copy of the user's accounts.
        Assert.Equal(2, prompt.VouchedFor.Count);
        Assert.True(
            !prompt.KeptUnread.Any(),
            "expected nothing in prompt.KeptUnread");

        // The live backup stays where the next start looks for it; the rotated
        // generation has no such duty and leaves the namespace outright.
        Assert.True(File.Exists(Bak));
        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    // --------------------------------- states no hand-picked probe had tried

    [Fact]
    public void A_zero_byte_database_with_no_backup_still_protects_the_rotation()
    {
        // The audit finding my own probe missed, and the reason this work moved
        // from picking states to enumerating them.
        //
        // A zero-byte accounts.db is what a full disk or an unclean exit
        // actually leaves. IsIntactDatabase rejects it, so recovery reaches the
        // branch for damage it cannot repair -- but SQLite opens a zero-byte
        // file and builds a schema in it without complaint, so unlike a file
        // full of garbage the store does NOT throw. The next start reads
        // Healthy, and the four-startup loss runs in full over a .bak.1 holding
        // every record the user had. My first probe used garbage rather than
        // zero bytes, SQLite threw, nothing wrote, and I concluded the branch
        // was safe.
        //
        // The dialog meanwhile said "there is no usable backup". It had looked
        // at two paths and there were three.
        File.WriteAllBytes(Db, []);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);

        var prompt = new Prompt { ContinueAnswer = true };
        var decision = Decide(prompt);

        Assert.Equal(1, prompt.ContinueAsked);
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);

        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside!));
        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));
    }

    [Fact]
    public void Declining_to_start_past_unrepairable_damage_protects_nothing_and_stops()
    {
        // The other answer to the same question. Saying no must stop, and must
        // not quietly carry on having made copies.
        //
        // A re-verification reported that this test could not fail. I could not
        // reproduce that, and the record should say so rather than repeat it.
        // Two mutations of the declined branch were tried and each turns the
        // test as it already stood red: dropping the early return so the
        // branch falls through to ProtectThenContinue fails on
        // decision.Continue, and protecting first and then stopping fails on
        // the record count, because MoveAside takes .bak.1 out of the folder
        // the count reads.
        //
        // The three assertions below are added anyway, because the test was
        // weaker than its name. "Protects nothing" was inferred from one file
        // still being where it was put; these pin the consequence directly --
        // no copy was created in the folder, and the user was told neither
        // that something had been kept nor that something could not be.
        File.WriteAllBytes(Db, []);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);

        var prompt = new Prompt { ContinueAnswer = false };
        var decision = Decide(prompt);

        Assert.False(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
        Assert.Equal(3, RecordsIn(Bak + KeptCopies.RotatedSuffix));

        Assert.True(
            !Directory.GetFiles(_dir, "*.kept-*").Any(),
            "expected nothing in Directory.GetFiles(_dir, '*.kept-*')");
        Assert.True(
            !prompt.KeptAsideAll.Any(),
            "expected nothing in prompt.KeptAsideAll");
        Assert.True(
            !prompt.CouldNotProtect.Any(),
            "expected nothing in prompt.CouldNotProtect");

        // The one mutation the assertions above do not catch: a policy that
        // stops WITHOUT ever asking. Every other line here is satisfied by
        // refusing to start in silence, which is the behaviour this whole area
        // treats as the worst outcome -- SAV may refuse, but only after
        // putting the decision to the user. Asked exactly once, because asking
        // twice in one startup is its own defect.
        Assert.Equal(1, prompt.ContinueAsked);
    }

    [Fact]
    public void A_successful_restore_protects_the_generation_behind_the_backup()
    {
        // The most surprising finding in any of this, and the grid's rather
        // than anyone's intuition: the SUCCESSFUL restore loses data.
        //
        // A restore means the primary was lost, so the generation behind the
        // live backup is the only copy of anything the live backup does not
        // itself hold. The restore makes the primary healthy, which allows the
        // refresh, which rotates -- all inside the startup that puts "Your
        // accounts were restored from the backup." on screen.
        //
        //   .bak = 2 records      .bak.1 = 3 records      primary gone
        //   restore succeeds, refresh runs, .bak.1 := .bak
        //   the third record now exists in no file at all
        //
        // And that state is ordinary: a user who deletes a record by mistake
        // and restarts leaves exactly it behind. Keeping one generation so they
        // can go back is the stated reason .bak.1 exists at all.
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);

        var prompt = new Prompt { RestoreAnswer = true };
        var decision = Decide(prompt);

        Assert.True(prompt.Outcome?.Restored);
        Assert.True(decision.Continue);

        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside!));
        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));

        // The live backup is left where it is: the primary was just written
        // from it, so a second copy of it would be clutter, not safety.
        Assert.Equal(2, RecordsIn(Bak));
    }

    [Fact]
    public void A_successful_restore_with_nothing_behind_the_backup_still_refreshes()
    {
        // The guard above must not cost the ordinary case its backup. With no
        // rotated generation there is nothing to age out, so the refresh goes
        // ahead exactly as before.
        MakeDatabase(Bak, 2);

        var prompt = new Prompt { RestoreAnswer = true };
        var decision = Decide(prompt);

        Assert.True(prompt.Outcome?.Restored);
        Assert.True(decision.Continue);
        Assert.True(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void A_restore_that_throws_still_leaves_a_durable_copy()
    {
        // The branch the third audit found untested. Reverting its one call
        // and running the WHOLE suite left every test green, and the property
        // the Prompt gained for it was asserted nowhere.
        //
        // It is a different branch from the one that IS tested. RecoveryEngine
        // catches IOException and UnauthorizedAccessException and turns them
        // into Restored = false, so the motivating case the commit described --
        // a locked accounts.db-wal -- goes through the returns-false path. What
        // escapes Restore() is anything else the validator can raise, and this
        // is the exit for that.
        MakeDatabase(Bak, 3);

        // Valid on the backup, so Assess still reaches CanRestore = true, and
        // throwing on anything else, so the check Restore makes on the file it
        // has just written escapes.
        static bool ThrowsOffTheBackup(string path) =>
            path.EndsWith(".bak", StringComparison.Ordinal)
                ? true
                : throw new InvalidOperationException("validator broke mid-restore");

        var prompt = new Prompt { RestoreAnswer = true };
        var decision = StartupRecoveryPolicy.Decide(Db, Bak, ThrowsOffTheBackup, prompt);

        Assert.True(prompt.SaidRestoreFailed);
        Assert.NotNull(prompt.KeptAside);
        Assert.Equal(3, RecordsIn(prompt.KeptAside!));
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void Setting_the_same_backup_aside_again_does_not_make_a_second_copy()
    {
        // Twenty declined restores made twenty full copies of the same
        // database, each one named to the user in its own dialog, and nothing
        // in SAV ever removes one. Deleting them automatically is not an
        // option -- they are copies of the user's data, which is the entire
        // point -- so the fix is not to make the duplicate in the first place.
        MakeDatabase(Bak, 3);

        var first = KeptCopies.SetAside(Bak);
        var second = KeptCopies.SetAside(Bak);

        Assert.NotNull(first);
        Assert.True(first == second, "the same state must produce the same note path");
        Assert.True(
            Directory.GetFiles(_dir, "accounts.db.bak.kept-*").Count() == 1,
            "expected exactly one entry in Directory.GetFiles(_dir, 'accounts.db.bak.kept-*')");
        Assert.Equal(3, RecordsIn(first!));

        // Different contents still get their own copy: the deduplication is on
        // what the file holds, not on where it came from.
        MakeDatabase(Db, 1);
        File.Delete(Bak);
        File.Move(Db, Bak);

        var third = KeptCopies.SetAside(Bak);

        Assert.NotNull(third);
        Assert.True(first != third, "a different database must produce a different note path");
        Assert.Equal(2, Directory.GetFiles(_dir, "accounts.db.bak.kept-*").Length);
    }

    [Fact]
    public void Nothing_can_lock_a_file_out_from_under_the_judgement()
    {
        // Judge asks two questions -- "can SAV open this?" and "is it a good
        // database?" -- and it used to close the file between them. Anything
        // that took an exclusive lock in that gap got the validator's
        // swallowed "no", which Judge read as Corrupt and the caller read as
        // "not worth a copy". The readability check was added precisely to
        // stop a locked-but-good database being written off, and a window of
        // microseconds walked straight back through it. On the startup path
        // the likeliest other process in the world to be holding these files
        // is the file-sync or antivirus tool that put the check there.
        //
        // A race is not testable by racing it, so this tests the property that
        // closes it: while Judge is deciding, the file cannot be opened with
        // FileShare.None. The validator itself plays the intruder, which puts
        // the attempt exactly inside the window.
        MakeDatabase(Bak, 3);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);
        File.Delete(Db);

        var calls = 0;
        var pinnedEveryTime = true;

        bool Validator(string path)
        {
            calls++;

            // Throwing on the first call sends the policy down the
            // check-failed branch, which exists to protect what is on disk
            // when SAV could not even assess it. That matters for this test
            // beyond the coverage: from here on, every validator call comes
            // from Judge, so the probe below cannot be attributed to some
            // other caller that has no reason to hold a handle.
            if (calls == 1) throw new InvalidOperationException("validator broke");

            try
            {
                using var stolen = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.None);
                pinnedEveryTime = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Denied, which is the answer this test wants.
            }

            return AccountStore.IsIntactDatabase(path);
        }

        var prompt = new Prompt();
        StartupRecoveryPolicy.Decide(Db, Bak, Validator, prompt);

        Assert.True(prompt.SaidCheckFailed, "the check-failed branch was not reached");
        Assert.True(calls > 1, "the judgement never ran, so nothing was tested");
        Assert.True(pinnedEveryTime, "a file was opened exclusively while SAV was judging it");
    }

    // ----------------------------------------------------------------------
    // The obligation a successful restore leaves behind.
    //
    // A restore means the primary was lost, so the generation behind the live
    // backup is the only copy of anything the live backup does not hold, and
    // the refresh this startup is about to allow would age it out. The policy
    // moves it out of the way first. The question these four tests answer is
    // what happens when that move FAILS, and the answer used to be: withhold
    // this startup's refresh, say nothing, and forget. Forgetting was fatal,
    // because the restore makes the primary healthy and every later start then
    // takes the Healthy path, which never looks at the rotated generation.
    // ----------------------------------------------------------------------

    [Fact]
    public void A_restore_that_cannot_protect_the_generation_behind_it_writes_the_obligation_down()
    {
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        File.WriteAllText(Db, "not a database");

        using (new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var prompt = new Prompt { RestoreAnswer = true };
            var decision = Decide(prompt);

            // Carries on -- the records are restored and fine -- but the
            // rotation stays frozen, and the user is told which file and why.
            Assert.True(decision.Continue);
            Assert.False(decision.BackupIsSafeToRefresh);
            Assert.True(prompt.ProtectionDeferred.Contains(Bak + KeptCopies.RotatedSuffix), "expected the list to name this file");
            Assert.True(
                !prompt.CouldNotProtect.Any(),
                "expected nothing in prompt.CouldNotProtect");

            // And the part that makes carrying on defensible at all: a later
            // start can find out that this happened.
            Assert.True(File.Exists(OwedProtection.PathFor(Db)));
        }

        // The note names the file, so a user who finds it knows what it is
        // about, and holds nothing else. "No account data in it" is a promise
        // the file itself makes; this checks it.
        //
        // Both assertions are booleans with fixed text rather than Contains or
        // DoesNotContain, which print the haystack -- and this haystack is the
        // note, which holds an absolute path and so the Windows username that
        // AppendNote redacts everywhere else. An audit flagged it; this project
        // has already shipped one assertion that printed what it existed to
        // keep out of the output.
        var note = File.ReadAllText(OwedProtection.PathFor(Db));
        Assert.True(
            note.Contains("accounts.db.bak.1", StringComparison.Ordinal),
            "the note must name the file it is about");
        Assert.True(
            !note.Contains("SteamID", StringComparison.Ordinal),
            "the note must not carry account data");
    }

    [Fact]
    public void A_later_healthy_start_meets_the_obligation_and_lets_the_rotation_run_again()
    {
        // The start after the one above. The database is healthy now, so the
        // policy takes the Healthy path, which is exactly the path that knew
        // nothing about any of this and allowed the refresh immediately.
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        Assert.True(OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix));

        var prompt = new Prompt();
        var decision = Decide(prompt);

        Assert.True(decision.Continue);
        Assert.True(decision.BackupIsSafeToRefresh);

        // The generation is out of the rotation's namespace, the user has been
        // told where it went, and the note is gone so this does not repeat.
        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));
        Assert.True(prompt.VouchedFor.Any(p => p.Contains(".kept-", StringComparison.Ordinal)), "expected a .kept- entry");
        Assert.False(File.Exists(OwedProtection.PathFor(Db)));
        Assert.Equal(3, RecordsIn(prompt.VouchedFor[0]));
    }

    [Fact]
    public void An_obligation_that_still_cannot_be_met_keeps_the_rotation_frozen()
    {
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        Assert.True(OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix));

        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var prompt = new Prompt();
        var decision = Decide(prompt);

        // Still starts, still does not refresh, still says so. Indefinitely if
        // need be: a frozen backup is recoverable and an aged-out only copy is
        // not.
        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
        Assert.True(prompt.ProtectionDeferred.Contains(Bak + KeptCopies.RotatedSuffix), "expected the list to name this file");
        Assert.True(File.Exists(OwedProtection.PathFor(Db)));
    }

    [Fact]
    public void An_obligation_whose_file_is_gone_is_discharged_rather_than_held_forever()
    {
        // The branch no test reached, and an audit pointed out that an
        // implementation which froze backups forever here passed all four of
        // the tests around it. It is also the branch the note's own text sends
        // the user to: "copy that file somewhere safe yourself and delete this
        // note" -- and a user who copies the file and deletes only the FILE
        // lands exactly here.
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        Assert.True(OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix));
        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));

        var prompt = new Prompt();
        var decision = Decide(prompt);

        // Nothing left to protect, so the obligation is met: backups resume and
        // the note goes, rather than SAV holding its rotation back for the rest
        // of the installation's life over a file that is not there.
        Assert.True(decision.Continue);
        Assert.True(decision.BackupIsSafeToRefresh);
        Assert.False(File.Exists(OwedProtection.PathFor(Db)));
        Assert.True(
            !prompt.ProtectionDeferred.Any(),
            "expected nothing in prompt.ProtectionDeferred");
    }

    [Fact]
    public void A_dialog_that_fails_does_not_stop_SAV_starting()
    {
        // Decide and Settle both document "never throws" and both did, which an
        // audit found: the try covered Assess alone, and every one of the
        // interface's sixteen call sites is a MessageBox in the shipping
        // implementation. An escaped dialog failure reached OnStartup before
        // _startupComplete was set, which the crash handler reads as "SAV could
        // not finish starting and will close".
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        Assert.True(OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix));

        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Reaches SayProtectionDeferred, which throws.
        var decision = Decide(new ThrowingPrompt());

        Assert.True(decision.Continue);
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    [Fact]
    public void A_question_that_cannot_be_asked_does_not_let_SAV_open_the_store()
    {
        // The regression a fourth audit found in my own fix, on the commonest
        // restore trigger. Swallowing a failed AskRestore and answering "no"
        // looked conservative and was the opposite: declining returns
        // Continue: true, the caller then opens the account store, SQLite
        // CREATES an empty accounts.db over the missing one, and every later
        // start reads Healthy -- so the restore is never offered again. The one
        // message naming the kept copy is SayDeclined, the same dialog that
        // just failed, so the user saw nothing at all and their records were in
        // a file SAV never mentioned.
        //
        // Continue: false is what stops that, because the caller shuts down
        // before it constructs the store. CouldNotAsk is what stops the exit
        // being silent.
        MakeDatabase(Bak, 3);
        Assert.False(File.Exists(Db));

        var decision = Decide(new ThrowingPrompt());

        Assert.False(decision.Continue, "a failed question must not let the caller open the store");
        Assert.True(decision.CouldNotAsk, "the caller cannot explain a refusal it is not told about");
        Assert.False(decision.BackupIsSafeToRefresh);

        // And nothing was consumed: the backup is untouched, so the next start
        // offers the restore again.
        Assert.Equal(3, RecordsIn(Bak));
    }

    [Fact]
    public void A_stuck_note_pauses_the_backups_instead_of_repeating_forever()
    {
        // Settle called OwedProtection.Clear and ignored what it returned, on
        // the strength of a comment saying a stuck note "costs one redundant
        // pass next start, by which point the file it names is gone". A fourth
        // audit measured both halves false: the decision came back with the
        // refresh ALLOWED, so the rotation recreated .bak.1 immediately, so the
        // file was not gone, so the pass repeated -- four startups gave four
        // dialogs and four full copies of the database, two byte-identical,
        // and no retained generation at all.
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        Assert.True(OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix));

        var note = OwedProtection.PathFor(Db);
        File.SetAttributes(note, FileAttributes.ReadOnly);

        try
        {
            var prompt = new Prompt();
            var decision = Decide(prompt);

            // The copy was made, so the records are safe and startup continues.
            Assert.True(decision.Continue);
            Assert.True(
                prompt.VouchedFor.Count() == 1,
                "expected exactly one entry in prompt.VouchedFor");

            // But the note is still there, so SAV cannot prove the obligation
            // discharged -- and the invariant Decide states is that the refresh
            // is never allowed while a protection is owed.
            Assert.True(OwedProtection.Exists(Db));
            Assert.False(
                decision.BackupIsSafeToRefresh,
                "refreshing here recreates .bak.1 and the whole pass repeats next start");
            Assert.True(prompt.NoteStuck.Contains(note), "expected the list to name this file");
        }
        finally
        {
            File.SetAttributes(note, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_directory_at_the_note_path_does_not_let_the_refresh_through()
    {
        // The half of this a fourth audit found missing. The sibling test below
        // sets up this exact state and asserts Continue, but not the refresh --
        // and the refresh was being allowed while OwedProtection.Exists still
        // reported the obligation, which is the one thing Decide's comment
        // promises cannot happen and which the grid's REFRESH-WHILE-OWED fault
        // asserts and can never reach.
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        Directory.CreateDirectory(OwedProtection.PathFor(Db));

        var decision = Decide(new Prompt());

        Assert.True(OwedProtection.Exists(Db));
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    /// <summary>Delivers everything EXCEPT the message that explains a refusal.</summary>
    private sealed class AllButTheRefusal : IRecoveryPrompt
    {
        public bool ContinueAnswer = true;

        public bool AskRestore(RecoveryAssessment a) => false;
        public bool AskContinue(RecoveryAssessment a) => ContinueAnswer;
        public void SayCheckFailed(Exception e) { }
        public void SayRestoreFailed(Exception e) { }
        public void SayDeclined(RecoveryAssessment a, IReadOnlyList<KeptCopy> k) { }
        public void SayKeptAside(IReadOnlyList<KeptCopy> k) { }
        public void SayCopiesPresent(IReadOnlyList<string> c) { }
        public void SayProtectionDeferred(KeptCopy f) { }
        public void SayNoteStuck(string n) { }
        public void SayRestoreOutcome(RestoreResult r) { }

        public void SayCannotProtect(IReadOnlyList<KeptCopy> c) =>
            throw new InvalidOperationException("no dialog");
    }

    [Fact]
    public void A_refusal_the_user_could_not_read_is_still_reported_as_unexplained()
    {
        // A seventh audit measured the regression this pins: the caller asked
        // whether ANYTHING had reached the user, so a question answered
        // earlier in the same startup suppressed the only dialog it had. The
        // user here is asked "restore the backup?", answers no, and then the
        // one message naming the files they must move by hand fails. Under
        // the previous predicate SAV exited without a word.
        MakeDatabase(Bak, 3);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);
        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var decision = Decide(new AllButTheRefusal());

        Assert.False(decision.Continue, "SAV must still refuse to start");
        Assert.True(
            decision.NeedsExplaining,
            "a question answered earlier does not explain a refusal, so the caller "
            + "must still be told to say something");
    }

    [Fact]
    public void A_refusal_the_user_did_read_is_not_announced_twice()
    {
        // The other half, and the reason the broken predicate was written: a
        // failed informational message must NOT make the caller announce that
        // it could not display a refusal it did display.
        MakeDatabase(Bak, 3);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);
        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var decision = Decide(new Prompt());

        Assert.False(decision.Continue, "this state must refuse");
        Assert.False(
            decision.NeedsExplaining,
            "the refusal was displayed, so the caller must not say it could not be");
    }

    [Fact]
    public void A_user_who_asked_SAV_to_start_is_never_left_with_nothing()
    {
        // The worst shape the audit found: the user answers YES to "start
        // anyway", protection then fails, and SAV refuses. Their own answer
        // explains nothing about this refusal -- they asked it to start -- so
        // the caller must speak.
        File.WriteAllText(Db, "not a database at all");
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);
        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var decision = Decide(new AllButTheRefusal { ContinueAnswer = true });

        Assert.False(decision.Continue, "protection failing must still stop SAV");
        Assert.True(
            decision.NeedsExplaining,
            "a user who said yes to starting cannot have learnt why SAV stopped");
    }

    [Fact]
    public void A_user_who_declined_to_start_has_already_been_told_why()
    {
        // The one case where a question DOES explain a refusal: the user
        // themselves said no. Without this the caller would add a dialog
        // saying it could not explain a decision the user just made.
        File.WriteAllText(Db, "not a database at all");

        var decision = Decide(new Prompt { ContinueAnswer = false });

        Assert.False(decision.Continue, "answering no must stop SAV");
        Assert.False(
            decision.NeedsExplaining,
            "the user's own answer is the explanation");
    }

    [Fact]
    public void A_huge_unwritable_file_at_the_note_path_is_not_read_or_written()
    {
        // The third of 3e1d72f's untested fixes, and the one I wrongly
        // reported as pinned: the 64 KiB cap on reading the note back.
        //
        // Without it, a large UNWRITABLE file here makes the write throw (so
        // the truncation never happens) and ReadAllText then throws
        // OutOfMemoryException -- which the catch filters in NeverThrows,
        // Decide and the global handler all deliberately exclude, so it would
        // escape startup and SAV would not open at all.
        //
        // 128 KiB is over the cap and far under anything that would really
        // exhaust memory: the point is that Record REFUSES rather than reads,
        // and the refusal is what keeps the throw out of startup.
        // The oversized file ENDS WITH the target path, which is what makes
        // this discriminating. My first version filled it with 'x' alone, so
        // the readback could not have matched either way and Record returned
        // false for the wrong reason -- it passed with the cap removed, which
        // is the same hollow-guard defect this commit set out to stop. With
        // the target present, removing the cap lets the readback succeed and
        // Record returns TRUE, so the assertion below goes red.
        var target = Bak + KeptCopies.RotatedSuffix;
        var note = OwedProtection.PathFor(Db);
        File.WriteAllText(note, new string('x', 100 * 1024) + target);
        var readOnly = new FileInfo(note) { IsReadOnly = true };

        try
        {
            Assert.False(
                OwedProtection.Record(Db, target),
                "an oversized file must be refused on its LENGTH, before SAV reads it back");
        }
        finally
        {
            readOnly.IsReadOnly = false;
        }
    }

    [Fact]
    public void A_note_SAV_cannot_write_is_named_to_the_user_whatever_is_in_the_way()
    {
        // IsBlocked tested Directory.Exists alone, so the fix was half a fix: a
        // READ-ONLY note is the state Record's read-back check exists for, and
        // it is a FILE. Record refused it correctly and IsBlocked then said
        // nothing was in the way, so the message named accounts.db.bak.1 and
        // never mentioned the note -- verbatim the defect IsBlocked was added
        // to close, surviving for the commoner of the two causes.
        MakeDatabase(Db, 2);
        var note = OwedProtection.PathFor(Db);
        File.WriteAllText(note, "a note about some other file entirely");
        File.SetAttributes(note, FileAttributes.ReadOnly);

        try
        {
            Assert.False(OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix));
            Assert.True(
                OwedProtection.IsBlocked(Db),
                "a note SAV cannot write is blocking it, whether it is a file or a directory");
        }
        finally
        {
            File.SetAttributes(note, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_dialog_that_fails_is_not_consent_to_carry_on()
    {
        // The defect the FIRST version of that fix introduced, pinned here so
        // it cannot come back. Wrapping the whole body in one try and returning
        // Continue: true means a dialog failure overturns CannotProtect's
        // deliberate Continue: false -- the exit whose own comment reads
        // "unusable for one start costs the user minutes; carrying on costs
        // them everything". Silence from a dialog is not the user's consent.
        //
        // The same setup as Copies_that_cannot_be_moved_to_safety_stop_startup,
        // which is the test that pins the Continue: false this must not
        // overturn -- a rotated copy that cannot be got out of the rotation
        // namespace, so it is one or two startups from being overwritten.
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);

        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var decision = Decide(new ThrowingPrompt());

        Assert.False(decision.Continue, "a failed dialog must not be read as permission to carry on");
        Assert.False(decision.BackupIsSafeToRefresh);
    }

    /// <summary>
    /// Fails at everything, the questions included. Separate from
    /// <see cref="Prompt"/> on purpose: a flag on that one would be a fake
    /// configured to misbehave, and this is a different contract being tested.
    /// </summary>
    /// <summary>
    /// Fails only the <c>Say*</c> calls, and records what it DELIVERED rather
    /// than what it was asked to deliver. That distinction is the whole point
    /// of these tests: the previous fake recorded attempts, so an assertion
    /// over it could not tell "SAV told the user" from "SAV tried to".
    /// </summary>
    private sealed class MutePrompt : IRecoveryPrompt
    {
        public List<string> Delivered { get; } = [];

        public bool AskRestore(RecoveryAssessment a) { Delivered.Add("AskRestore"); return false; }
        public bool AskContinue(RecoveryAssessment a) { Delivered.Add("AskContinue"); return true; }

        public void SayCheckFailed(Exception e) => throw new InvalidOperationException("no dialog");
        public void SayRestoreFailed(Exception e) => throw new InvalidOperationException("no dialog");
        public void SayDeclined(RecoveryAssessment a, IReadOnlyList<KeptCopy> k) =>
            throw new InvalidOperationException("no dialog");
        public void SayKeptAside(IReadOnlyList<KeptCopy> k) => throw new InvalidOperationException("no dialog");
        public void SayCopiesPresent(IReadOnlyList<string> c) => throw new InvalidOperationException("no dialog");
        public void SayCannotProtect(IReadOnlyList<KeptCopy> c) => throw new InvalidOperationException("no dialog");
        public void SayProtectionDeferred(KeptCopy f) => throw new InvalidOperationException("no dialog");
        public void SayNoteStuck(string n) => throw new InvalidOperationException("no dialog");
        public void SayRestoreOutcome(RestoreResult r) => throw new InvalidOperationException("no dialog");
    }

    [Fact]
    public void A_refusal_nobody_heard_is_reported_as_unexplained()
    {
        // A fifth audit reproduced the silent exit on the CannotProtect
        // refusal. SAV stops specifically to tell the user about records they
        // must move by hand, the only message that does so is SayCannotProtect,
        // the wrapper swallows it, and the caller then exited with no dialog,
        // no log line and no crash note -- because it ASSUMED, in a comment,
        // that every refusal but CouldNotAsk had already been explained.
        //
        // The same shape as the defect CouldNotAsk was added for, one exit
        // along. What makes it invisible to the old design is that nothing
        // anywhere distinguished "SAV said it" from "SAV tried to say it".
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 2);
        using var hold = new FileStream(
            Bak + KeptCopies.RotatedSuffix, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var prompt = new MutePrompt();
        var decision = Decide(prompt);

        Assert.False(decision.Continue, "SAV must still refuse to start");
        Assert.False(decision.CouldNotAsk, "no question was asked here, so this is the other fault");
        Assert.True(
            decision.Unexplained,
            "a refusal the user never heard must be reported as unexplained, "
            + "or the caller exits in silence");
        Assert.True(
            decision.Undelivered is { Count: > 0 },
            "the decision must carry what could not be said");
    }

    [Fact]
    public void A_message_that_fails_never_changes_what_SAV_decides()
    {
        // The guard on this fix. Recording a failed Say* must not promote it
        // into the decision: if a failed SayKeptAside could reach
        // PromptUnavailableException, an informational message failing on a
        // healthy start would become a refusal to start. That is the shape of
        // a defect caught internally in round three, where a fix for one
        // finding overturned a deliberate Continue: false.
        //
        // This drove a HEALTHY start until a sixth audit caught it: no Say*
        // is reached on that path, so MutePrompt never threw and the two runs
        // were the same traversal. It passed under a mutation that made a
        // failed Say a refusal -- the exact defect it names. A guard that
        // cannot go red is the anti-pattern this project added to CLAUDE.md in
        // the same commit that shipped this test.
        //
        // The declined-restore state instead: AskRestore is answered, then
        // SayDeclined runs, so muting actually mutes something.
        // Both runs must start from the SAME disk state, or the comparison is
        // between two different situations rather than two prompts.
        void Fresh()
        {
            foreach (var f in Directory.GetFiles(_dir)) File.Delete(f);
            MakeDatabase(Bak, 3);
        }

        Fresh();
        var heard = Decide(new Prompt());

        Fresh();
        var deaf = Decide(new MutePrompt());

        Assert.True(
            deaf.Undelivered is { Count: > 0 },
            "the muted run must actually reach a message, or this test proves nothing");
        Assert.True(
            heard.Continue == deaf.Continue,
            "whether a message could be displayed must not change whether SAV starts");
        Assert.True(
            heard.BackupIsSafeToRefresh == deaf.BackupIsSafeToRefresh,
            "whether a message could be displayed must not change the backup decision");
    }

    [Fact]
    public void A_start_that_goes_ahead_still_reports_what_it_could_not_say()
    {
        // Findings 2 and 3: on these paths SAV carries on, so the user is not
        // blocked -- but the message that failed is the ONLY mention the
        // information ever gets. Declining a restore makes a .kept- copy whose
        // name appears in SayDeclined and nowhere else; a stuck note pauses
        // backups for the life of the installation and says so only in
        // SayNoteStuck. Swallowed without a trace, the user's records end up
        // under a filename nothing ever named.
        File.Delete(Db);
        MakeDatabase(Bak, 3);

        var decision = Decide(new MutePrompt());

        Assert.True(decision.Continue, "declining a restore still starts SAV");
        Assert.True(
            decision.Undelivered is { Count: > 0 },
            "the caller must be able to log what the user did not hear");

        // The CONTENTS, not just the count: the whole value of the record is
        // the file name inside it, and a count cannot tell a useful entry
        // from an empty one.
        //
        // This pins the DECLINED detail specifically. An eighth audit caught
        // the comment that used to sit here claiming it closed the seventh
        // audit's quarantine finding as well -- it does not, because this
        // state declines the restore, so SayRestoreOutcome is never reached
        // and QuarantinedOriginal never enters Undelivered. That half is
        // pinned by the test below instead, which drives a restore that
        // actually succeeds.
        var kept = Directory.GetFiles(_dir, "*.kept-*");
        Assert.True(kept.Length > 0, "this state must make a kept copy to name");
        Assert.True(
            decision.Undelivered.Any(u => u.Contains(Path.GetFileName(kept[0]), StringComparison.Ordinal)),
            "the undelivered record must name the copy the failed message would have named");
    }

    /// <summary>
    /// Delivers everything except the restore outcome, so only that message
    /// is lost. Answers yes to a restore, to reach the path where SAV
    /// quarantines a corrupt primary.
    /// </summary>
    private sealed class OutcomeMute : IRecoveryPrompt
    {
        public bool AskRestore(RecoveryAssessment a) => true;
        public bool AskContinue(RecoveryAssessment a) => true;
        public void SayCheckFailed(Exception e) { }
        public void SayRestoreFailed(Exception e) { }
        public void SayDeclined(RecoveryAssessment a, IReadOnlyList<KeptCopy> k) { }
        public void SayKeptAside(IReadOnlyList<KeptCopy> k) { }
        public void SayCopiesPresent(IReadOnlyList<string> c) { }
        public void SayCannotProtect(IReadOnlyList<KeptCopy> c) { }
        public void SayProtectionDeferred(KeptCopy f) { }
        public void SayNoteStuck(string n) { }
        public void SayRestoreOutcome(RestoreResult r) =>
            throw new InvalidOperationException("no dialog");
    }

    [Fact]
    public void The_name_of_a_damaged_file_still_reaches_the_log_when_the_dialog_fails()
    {
        // A successful restore of a CORRUPT primary moves the damaged file
        // aside under a .damaged- name. Per the policy's own comment that is
        // the one file name the user is ever given for it, and it is given
        // only by SayRestoreOutcome. If that dialog fails and the name is not
        // recorded, the user's original records sit on disk under a filename
        // nothing ever named -- recoverable, but not findable.
        //
        // An eighth audit found this unpinned at every level: dropping
        // QuarantinedOriginal from the wrapper's detail left all 263 tests
        // green, and the grid reads Undelivered nowhere. The test that
        // claimed to cover it drives a DECLINED restore, which never reaches
        // this message at all.
        File.WriteAllText(Db, "not a database");
        MakeDatabase(Bak, 3);

        var decision = Decide(new OutcomeMute());

        var damaged = Directory.GetFiles(_dir, "*.damaged-*")
            .Where(p => !p.EndsWith("-wal", StringComparison.Ordinal)
                     && !p.EndsWith("-shm", StringComparison.Ordinal))
            .ToList();

        Assert.True(decision.Continue, "a successful restore still starts SAV");
        Assert.True(damaged.Count > 0, "this state must quarantine the damaged primary");
        Assert.True(
            decision.Undelivered is { Count: > 0 },
            "the caller must be able to log what the user did not hear");
        Assert.True(
            decision.Undelivered!.Any(u =>
                u.Contains(Path.GetFileName(damaged[0]), StringComparison.Ordinal)),
            "the undelivered record must name the file holding the user's original records");
    }

    private sealed class ThrowingPrompt : IRecoveryPrompt
    {
        public bool AskRestore(RecoveryAssessment a) => throw new InvalidOperationException("no dialog");
        public bool AskContinue(RecoveryAssessment a) => throw new InvalidOperationException("no dialog");
        public void SayCheckFailed(Exception e) => throw new InvalidOperationException("no dialog");
        public void SayRestoreFailed(Exception e) => throw new InvalidOperationException("no dialog");
        public void SayDeclined(RecoveryAssessment a, IReadOnlyList<KeptCopy> k) =>
            throw new InvalidOperationException("no dialog");
        public void SayKeptAside(IReadOnlyList<KeptCopy> k) => throw new InvalidOperationException("no dialog");
        public void SayCopiesPresent(IReadOnlyList<string> c) => throw new InvalidOperationException("no dialog");
        public void SayCannotProtect(IReadOnlyList<KeptCopy> c) => throw new InvalidOperationException("no dialog");
        public void SayProtectionDeferred(KeptCopy f) => throw new InvalidOperationException("no dialog");
        public void SayNoteStuck(string n) => throw new InvalidOperationException("no dialog");
        public void SayRestoreOutcome(RestoreResult r) => throw new InvalidOperationException("no dialog");
    }

    [Fact]
    public void A_directory_sitting_where_the_note_goes_is_treated_as_an_obligation_owed()
    {
        // An audit found this inverted. A DIRECTORY at the note's path made
        // File.Exists answer false, which reads as "nothing is owed" -- so the
        // refresh went ahead and aged out the generation the note existed to
        // protect, while Record could never succeed and the user was told SAV
        // could not protect accounts.db.bak.1 without being told what was in
        // the way.
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);
        Directory.CreateDirectory(OwedProtection.PathFor(Db));

        Assert.True(OwedProtection.Exists(Db), "something at the note's path means the obligation stands");
        Assert.True(OwedProtection.IsBlocked(Db));
        Assert.False(OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix));
        Assert.False(OwedProtection.Clear(Db), "Clear must not report success over something it cannot remove");

        var prompt = new Prompt();
        var decision = Decide(prompt);

        // It is read as owed, so the generation is got out of the way rather
        // than aged out -- which is the whole point of assuming the obligation
        // when SAV cannot tell.
        Assert.True(decision.Continue);
        Assert.False(File.Exists(Bak + KeptCopies.RotatedSuffix));
        Assert.True(prompt.VouchedFor.Any(p => p.Contains(".kept-", StringComparison.Ordinal)), "expected a .kept- entry");
    }

    [Fact]
    public void A_note_that_cannot_be_rewritten_is_not_reported_as_recorded()
    {
        // Existence alone was the test, and an audit found what that costs: a
        // read-only note left by an earlier obligation makes the write throw,
        // the file is still there, and Record reported success over text naming
        // the PREVIOUS file. The note's one job is saying which file is stuck.
        MakeDatabase(Db, 2);
        var note = OwedProtection.PathFor(Db);
        File.WriteAllText(note, "a note about some other file entirely");
        File.SetAttributes(note, FileAttributes.ReadOnly);

        try
        {
            Assert.False(
                OwedProtection.Record(Db, Bak + KeptCopies.RotatedSuffix),
                "a note that does not name this obligation is not a record of it");
        }
        finally
        {
            File.SetAttributes(note, FileAttributes.Normal);
        }
    }

    [Fact]
    public void An_ordinary_healthy_start_refreshes_and_leaves_the_generation_alone()
    {
        // The anti-freeze check, and the reason the obligation is a written
        // note rather than a rule about file contents.
        //
        // After a restore the files on disk are {A,B} primary, {A,B} backup,
        // {A,B,C} rotated. After an ordinary deletion of C they are the SAME
        // three files with the SAME contents. Any rule that decides by reading
        // them treats both alike, so it either refuses every rotation that
        // would age out a deleted record -- leaving the live backup stale
        // forever -- or ages the restored user's only copy out anyway. What
        // tells the two apart is not on disk: it is that SAV already decided
        // the file needed protecting and failed. Hence the note.
        //
        // Without this test a fix that over-retains looks identical to a fix
        // that works, because every other assertion in this group rewards
        // keeping more.
        MakeDatabase(Db, 2);
        MakeDatabase(Bak, 2);
        MakeDatabase(Bak + KeptCopies.RotatedSuffix, 3);

        var prompt = new Prompt();
        var decision = Decide(prompt);

        Assert.True(decision.Continue);
        Assert.True(decision.BackupIsSafeToRefresh);

        // Untouched: no copy taken, nothing said, nothing moved. The rotation
        // is free to age it out, which is what the user asked for by deleting
        // the record.
        Assert.True(File.Exists(Bak + KeptCopies.RotatedSuffix));
        Assert.True(
            !prompt.ProtectionDeferred.Any(),
            "expected nothing in prompt.ProtectionDeferred");
        Assert.True(
            !prompt.VouchedFor.Any(),
            "expected nothing in prompt.VouchedFor");
        Assert.True(
            !prompt.KeptUnread.Any(),
            "expected nothing in prompt.KeptUnread");
        Assert.True(
            !Directory.GetFiles(_dir, "*.kept-*").Any(),
            "expected nothing in Directory.GetFiles(_dir, '*.kept-*')");
    }
}
