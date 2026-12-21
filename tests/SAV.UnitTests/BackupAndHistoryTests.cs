using SAV.Core;
using SAV.Diagnostics;
using SAV.Infrastructure;
using SAV.Recovery;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// Covers the three audit findings about machinery that existed but was never
/// invoked: database backups, the recovery engine's startup role, and switch
/// history that did not survive a restart. Synthetic fixtures only.
/// </summary>
public sealed class BackupAndHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sav-backup-" + Guid.NewGuid().ToString("N"));
    private readonly List<AccountStore> _open = [];

    private string Db => Path.Combine(_dir, "accounts.db");
    private string Bak => Db + ".bak";

    private AccountStore Open()
    {
        Directory.CreateDirectory(_dir);
        var store = new AccountStore(Db);
        _open.Add(store);
        return store;
    }

    private static AccountRecord Record(string alias, uint accountId) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = $"login{accountId}",
    };

    public void Dispose()
    {
        foreach (var s in _open) s.Dispose();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // ------------------------------------------------------------------ backup

    [Fact]
    public void Backup_captures_records_committed_in_wal()
    {
        // The database runs in WAL mode, so the newest commits live in the -wal
        // sidecar. A File.Copy of the main file would miss them and produce a
        // backup that looks healthy and is quietly short. This is the test that
        // would fail if BackupTo were ever simplified to a file copy.
        var store = Open();
        store.Save(Record("alpha", 10001));
        store.Save(Record("beta", 10002));

        store.BackupTo(Bak);

        Assert.True(File.Exists(Bak));
        Assert.True(AccountStore.IsIntactDatabase(Bak));

        using var restored = new AccountStore(Bak);
        Assert.Equal(2, restored.Count());
        Assert.Contains(restored.List(), r => r.Alias == "beta");
    }

    [Fact]
    public void Backup_leaves_no_staging_file_behind()
    {
        var store = Open();
        store.Save(Record("alpha", 10001));
        store.BackupTo(Bak);

        Assert.False(File.Exists(Bak + ".tmp"));
    }

    [Fact]
    public void Backup_overwrites_an_earlier_one()
    {
        var store = Open();
        store.Save(Record("alpha", 10001));
        store.BackupTo(Bak);

        store.Save(Record("beta", 10002));
        store.BackupTo(Bak);

        using var restored = new AccountStore(Bak);
        Assert.Equal(2, restored.Count());
    }

    // -------------------------------------------------------------- validation

    [Fact]
    public void A_healthy_database_is_intact_and_a_truncated_one_is_not()
    {
        var store = Open();
        store.Save(Record("alpha", 10001));
        store.BackupTo(Bak);
        Assert.True(AccountStore.IsIntactDatabase(Bak));

        // Garbage of a believable size. The recovery engine's DEFAULT validator
        // only asks whether a file is non-empty, which this would pass -- that
        // is exactly why the store supplies its own.
        File.WriteAllBytes(Bak, new byte[4096]);
        Assert.False(AccountStore.IsIntactDatabase(Bak));
    }

    [Theory]
    [InlineData(false)]   // missing
    [InlineData(true)]    // present but empty
    public void A_missing_or_empty_file_is_not_intact(bool create)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "nothing.db");
        if (create) File.WriteAllBytes(path, []);

        Assert.False(AccountStore.IsIntactDatabase(path));
    }

    // ---------------------------------------------------------------- recovery

    [Fact]
    public void A_missing_database_with_a_backup_is_not_reported_as_a_fresh_install()
    {
        // The finding behind this test: AccountStore opens ReadWriteCreate, so
        // without consulting the engine a vanished database was silently
        // recreated empty and the user was shown an empty list as though it
        // were the truth.
        var store = Open();
        store.Save(Record("alpha", 10001));
        store.BackupTo(Bak);
        store.Dispose();
        _open.Remove(store);

        foreach (var f in Directory.GetFiles(_dir, "accounts.db*"))
            if (!f.EndsWith(".bak", StringComparison.Ordinal)) File.Delete(f);

        var engine = new RecoveryEngine(Db, Bak, AccountStore.IsIntactDatabase);
        var assessment = engine.Assess();

        Assert.Equal(RecoveryState.PrimaryMissingBackupPresent, assessment.State);
        Assert.NotEqual(RecoveryState.Fresh, assessment.State);
        Assert.True(assessment.CanRestore);
    }

    [Fact]
    public void A_corrupt_database_with_a_good_backup_restores_and_keeps_the_original()
    {
        var store = Open();
        store.Save(Record("alpha", 10001));
        store.BackupTo(Bak);
        store.Dispose();
        _open.Remove(store);

        foreach (var f in Directory.GetFiles(_dir, "accounts.db-*")) File.Delete(f);
        File.WriteAllBytes(Db, new byte[4096]);

        var engine = new RecoveryEngine(Db, Bak, AccountStore.IsIntactDatabase);
        Assert.Equal(RecoveryState.PrimaryCorruptBackupPresent, engine.Assess().State);

        var result = engine.Restore();

        Assert.True(result.Restored, result.Explanation);
        Assert.NotNull(result.QuarantinedOriginal);
        Assert.True(File.Exists(result.QuarantinedOriginal!), "the damaged original must be kept, never deleted");
        Assert.True(AccountStore.IsIntactDatabase(Db));
    }

    [Fact]
    public void Genuinely_fresh_stays_fresh()
    {
        Directory.CreateDirectory(_dir);
        var engine = new RecoveryEngine(Db, Bak, AccountStore.IsIntactDatabase);

        Assert.Equal(RecoveryState.Fresh, engine.Assess().State);
    }

    // ----------------------------------------------------------------- history

    [Fact]
    public void History_survives_reopening_the_store_and_names_the_account()
    {
        var store = Open();
        var record = Record("alpha", 10001);
        store.Save(record);
        store.RecordSwitch(record.Id, SwitchOutcome.Completed, verified: true);
        store.RecordSwitch(record.Id, SwitchOutcome.AuthenticationRequired, verified: false);
        store.Dispose();
        _open.Remove(store);

        using var reopened = new AccountStore(Db);
        var history = reopened.History();

        Assert.Equal(2, history.Count);
        Assert.Equal(SwitchOutcome.AuthenticationRequired.ToString(), history[0].Outcome);   // newest first
        Assert.False(history[0].Verified);
        Assert.Equal(record.Id, history[0].AccountId);
    }

    [Fact]
    public void TrimHistory_keeps_only_the_newest_rows()
    {
        var store = Open();
        var record = Record("alpha", 10001);
        store.Save(record);
        for (var i = 0; i < 20; i++)
            store.RecordSwitch(record.Id, SwitchOutcome.Completed, verified: true);

        store.TrimHistory(5);

        Assert.Equal(5, store.History(100).Count);
    }

    // ------------------------------------------------- diagnostics redaction

    [Fact]
    public void An_exported_report_carries_no_account_name_or_steam_id()
    {
        // The export writes exactly what Build produces, so this is the check
        // that the exported file cannot carry identifiers out of the machine.
        IReadOnlyList<SteamAccountInfo> accounts =
        [
            MockSteamAdapter.Account(4242, "alice", autoLogin: true),
            MockSteamAdapter.Account(8888, "bob", offline: true),
        ];

        var report = DiagnosticReport.Build(new DiagnosticReport.Input
        {
            Install = new SteamInstallInfo
            {
                Found = true, ExecutableExists = true,
                InstallPath = @"C:\MockSteam", ExecutablePath = @"C:\MockSteam\steam.exe",
                ClientBuild = "1794536281",
            },
            ActiveState = new SteamActiveState { Kind = ActiveStateKind.SignedOut },
            SteamProcessCount = 1,
            HelperProcessCount = 2,
            RunningAppId = 0,
            Accounts = accounts,
            DatabaseHealth = "ok (3 records)",
            RecentErrors = ["2026-01-01T00:00:00Z  System.Exception: something went wrong"],
        });

        foreach (var a in accounts)
        {
            Assert.DoesNotContain(a.AccountName, report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(a.Identity.SteamId64.ToString(), report, StringComparison.Ordinal);
            if (!string.IsNullOrWhiteSpace(a.PersonaName))
                Assert.DoesNotContain(a.PersonaName!, report, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_report_now_actually_contains_the_recent_errors()
    {
        // It always said count=0 before, whatever had gone wrong.
        var report = DiagnosticReport.Build(new DiagnosticReport.Input
        {
            Install = new SteamInstallInfo { Found = false, ExecutableExists = false },
            ActiveState = new SteamActiveState { Kind = ActiveStateKind.SignedOut },
            SteamProcessCount = 0,
            HelperProcessCount = 0,
            RunningAppId = 0,
            Accounts = [],
            RecentErrors = ["first problem", "second problem"],
        });

        Assert.Contains("count=2", report, StringComparison.Ordinal);
        Assert.Contains("second problem", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_an_absent_error_log_yields_nothing_rather_than_throwing()
    {
        Assert.Empty(ErrorLog.Tail(0));
    }
}
