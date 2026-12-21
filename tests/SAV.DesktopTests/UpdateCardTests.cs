using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Threading;
using SAV.Core;
using SAV.Desktop.ViewModels;
using SAV.Infrastructure;
using SAV.Localization;
using SAV.Steam;
using SAV.Updates;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// Every state of the update card, driven through the view model with a
/// scripted updater. The point of most of these is what does NOT happen: no
/// download without "Download and install", no installer without the final
/// "Close SAV and install", none at all while a switch runs.
/// </summary>
[Collection("language")]
public class UpdateCardTests
{
    private static readonly ReleaseVersion Installed = ReleaseVersion.Parse("1.0.2");

    // ------------------------------------------------------------ fixtures

    /// <summary>Runs on an STA thread with a dispatcher context, so awaits come back here as in the app.</summary>
    private static void OnUiThread(Func<Task> body)
    {
        Exception? escaped = null;
        var t = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(async () =>
            {
                try { await body(); }
                catch (Exception ex) { escaped = ex; }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        if (!t.Join(TimeSpan.FromSeconds(30))) throw new TimeoutException("UI thread did not finish.");
        if (escaped is not null) throw new InvalidOperationException("The test body threw.", escaped);
    }

    /// <summary>Lets posted continuations and progress reports run.</summary>
    private static async Task Settle()
    {
        for (var i = 0; i < 5; i++) await Dispatcher.Yield(DispatcherPriority.Background);
    }

    private static ReleaseManifest Manifest(string version = "1.0.3")
    {
        var json = $$"""
            {"format":"sav-release/1","productId":"SteamAccountVault","releaseId":"v{{version}}","version":"{{version}}",
             "channel":"stable","architecture":"win-x64","published":"2026-12-19T12:00:00Z",
             "notes":{"en":"English notes","ar":"ملاحظات عربية"},
             "packages":[
              {"type":"installer","fileName":"SAV_v{{version}}_Setup.exe","length":2097152,"sha256":"{{new string('a', 64)}}"},
              {"type":"portable","fileName":"SAV_v{{version}}_Portable_win-x64.zip","length":3145728,"sha256":"{{new string('b', 64)}}"}]}
            """;
        return ReleaseManifest.Parse(Encoding.UTF8.GetBytes(json));
    }

    private static readonly ReleaseCandidate Release = new("v1.0.3", ReleaseVersion.Parse("1.0.3"),
        new Uri("https://github.com/example-owner/sav-test/releases/tag/v1.0.3"));

    private sealed class Script : IUpdateEngine, IDisposable
    {
        public bool HasRepository { get; set; } = true;
        public DateTimeOffset? LastCheckUtc { get; set; }
        public string StagingDirectory { get; } = Path.Combine(Path.GetTempPath(), "sav-upd-" + Guid.NewGuid().ToString("N"));

        public Func<CancellationToken, Task<UpdateCheckResult>> OnCheck { get; set; } =
            _ => Task.FromResult(new UpdateCheckResult(UpdateCheckState.Available, Release, Manifest()));
        public Func<IProgress<long>?, CancellationToken, Task<StagedPackage>>? OnDownload { get; set; }
        public Exception? PrepareThrows { get; set; }

        public int Checks, Downloads, Prepares;
        public string? StagedFile;

        public Script() => Directory.CreateDirectory(StagingDirectory);

        public Task<UpdateCheckResult> CheckAsync(ReleaseVersion installed, CancellationToken ct)
        {
            Checks++;
            LastCheckUtc = DateTimeOffset.UtcNow;
            return OnCheck(ct);
        }

        public Task<StagedPackage> DownloadAsync(UpdateCheckResult available, InstallKind kind, IProgress<long>? progress, CancellationToken ct)
        {
            Downloads++;
            if (OnDownload is not null) return OnDownload(progress, ct);
            var package = available.Manifest!.Package(UpdateService.PackageFor(kind))!;
            StagedFile = Path.Combine(StagingDirectory, package.FileName);
            File.WriteAllBytes(StagedFile, [1, 2, 3]);
            progress?.Report(package.Length / 2);
            return Task.FromResult(new StagedPackage(package, StagedFile));
        }

        public (HandoffLease Lease, ProcessStartInfo Start) PrepareInstall(StagedPackage staged, UpdateCheckResult available, ReleaseVersion running)
        {
            Prepares++;
            if (PrepareThrows is not null) throw PrepareThrows;
            File.WriteAllText(Path.Combine(StagingDirectory, PendingUpdate.FileName), "{}");
            var handle = new FileStream(staged.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return (new HandoffLease(staged.Path, handle), UpdateService.InstallerStart(staged.Path, StagingDirectory));
        }

        public void Dispose()
        {
            try { Directory.Delete(StagingDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class Handoffs
    {
        public readonly List<ProcessStartInfo> Started = [];
        public bool Succeeds = true;
        public HandoffLease? Lease;
        public bool Start(HandoffLease lease, ProcessStartInfo start)
        {
            Started.Add(start);
            Lease = lease;
            return Succeeds;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_release_history_is_said_beside_the_result(bool lost)
    {
        using var engine = new Script();
        engine.OnCheck = _ => Task.FromResult(
            new UpdateCheckResult(UpdateCheckState.Available, Release, Manifest()) { HistoryLost = lost });
        var card = Card(engine, new Handoffs());

        await card.CheckAsync();

        Assert.Equal(lost ? Strings.Get("Update.HistoryLost") : null, card.HistoryText);
        var markup = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "SAV.Desktop", "Views", "SettingsView.xaml"));
        Assert.Contains("Text=\"{Binding HistoryText}\"", markup, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d!.FullName;
    }

    private static UpdateViewModel Card(Script engine, Handoffs handoffs, InstallKind kind = InstallKind.Installed,
        Func<HandoffBlock>? gate = null, StartupOutcome? startup = null, bool daily = false,
        List<Uri>? opened = null, List<string>? revealed = null, Func<DateTimeOffset>? clock = null) =>
        new(engine, Installed, kind, gate ?? (() => HandoffGate.Check(kind, false, false)), handoffs.Start,
            startup, daily, null, u => opened?.Add(u), p => revealed?.Add(p), clock);

    // -------------------------------------------------------------- states

    [Fact]
    public void A_build_with_no_approved_source_says_so_and_offers_nothing()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script { HasRepository = false };
            var card = Card(engine, new Handoffs());
            Assert.Equal(UpdatePhase.NotConfigured, card.Phase);
            Assert.Equal(Strings.Get("Update.State.NotConfigured"), card.StatusText);
            Assert.False(card.CanCheckNow);
            await card.CheckAsync();
            Assert.Equal(0, engine.Checks);
            Assert.False(card.ShowIndicator);
        });
    }

    [Fact]
    public void Up_to_date_records_the_check_and_shows_no_marker()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script { OnCheck = _ => Task.FromResult(new UpdateCheckResult(UpdateCheckState.UpToDate)) };
            var card = Card(engine, new Handoffs());
            Assert.Contains(Strings.Get("Common.Never"), card.LastCheckText, StringComparison.Ordinal);
            await card.CheckAsync();
            Assert.Equal(UpdatePhase.UpToDate, card.Phase);
            Assert.Equal(Strings.Get("Update.State.UpToDate"), card.StatusText);
            Assert.DoesNotContain(Strings.Get("Common.Never"), card.LastCheckText, StringComparison.Ordinal);
            Assert.False(card.ShowIndicator);
            Assert.False(card.CanDownload);
        });
    }

    [Fact]
    public void An_available_release_is_shown_with_size_and_notes_and_nothing_is_downloaded_until_asked()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script();
            var card = Card(engine, new Handoffs());
            await card.CheckAsync();
            Assert.Equal(UpdatePhase.Available, card.Phase);
            Assert.Equal(Strings.Format("Update.State.Available", "1.0.3"), card.StatusText);
            Assert.True(card.ShowIndicator);
            Assert.True(card.CanDownload);
            Assert.Equal(Strings.Format("Update.Size", Strings.Format("Update.Megabytes", 2.0)), card.SizeText);
            Assert.Equal(Strings.IsRightToLeft ? "ملاحظات عربية" : "English notes", card.NotesText);
            Assert.Equal(0, engine.Downloads);
        });
    }

    [Fact]
    public void Download_then_install_needs_two_separate_presses_and_hands_over_only_on_the_second()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script();
            var handoffs = new Handoffs();
            var card = Card(engine, handoffs);
            await card.CheckAsync();

            await card.DownloadAsync();
            await Settle();
            Assert.Equal(UpdatePhase.Downloaded, card.Phase);
            Assert.Equal(100, card.ProgressPercent);
            Assert.Equal(0, engine.Prepares);
            Assert.Empty(handoffs.Started);

            card.Install();
            Assert.Equal(UpdatePhase.ConfirmingInstall, card.Phase);
            Assert.Equal(Strings.Format("Update.State.Confirm", "1.0.3"), card.StatusText);
            Assert.Empty(handoffs.Started);

            card.Cancel();   // backing out of the confirmation keeps the download
            Assert.Equal(UpdatePhase.Downloaded, card.Phase);
            Assert.Empty(handoffs.Started);

            card.Install();
            card.ConfirmInstall();
            Assert.Equal(UpdatePhase.HandingOff, card.Phase);
            var start = Assert.Single(handoffs.Started);
            Assert.Equal(["/S", "/UPDATE"], start.ArgumentList);
            handoffs.Lease!.Dispose();
        });
    }

    [Fact]
    public void Confirm_does_nothing_unless_the_confirmation_is_on_screen()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script();
            var handoffs = new Handoffs();
            var card = Card(engine, handoffs);
            await card.CheckAsync();
            card.ConfirmInstall();                 // Available
            await card.DownloadAsync();
            card.ConfirmInstall();                 // Downloaded, not confirming
            Assert.Empty(handoffs.Started);
            Assert.Equal(0, engine.Prepares);
        });
    }

    [Fact]
    public void A_switch_running_at_the_moment_of_the_final_press_blocks_the_handoff()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script();
            var handoffs = new Handoffs();
            var switching = true;
            var card = Card(engine, handoffs, gate: () => HandoffGate.Check(InstallKind.Installed, switching, false));
            await card.CheckAsync();
            await card.DownloadAsync();
            card.Install();
            card.ConfirmInstall();
            Assert.Equal(UpdatePhase.Blocked, card.Phase);
            Assert.Equal(Strings.Get("Update.State.BlockedSwitch"), card.StatusText);
            Assert.Equal(0, engine.Prepares);
            Assert.Empty(handoffs.Started);

            switching = false;
            Assert.True(card.CanInstall);
            card.Install();
            card.ConfirmInstall();
            Assert.Single(handoffs.Started);
            handoffs.Lease!.Dispose();
        });
    }

    [Fact]
    public void An_installer_windows_will_not_start_releases_the_file_clears_the_note_and_changes_nothing()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script();
            var handoffs = new Handoffs { Succeeds = false };
            var card = Card(engine, handoffs);
            await card.CheckAsync();
            await card.DownloadAsync();
            card.Install();
            card.ConfirmInstall();
            Assert.Equal(UpdatePhase.HandoffFailed, card.Phase);
            Assert.Equal(Strings.Get("Update.State.HandoffFailed"), card.StatusText);
            Assert.False(File.Exists(Path.Combine(engine.StagingDirectory, PendingUpdate.FileName)));
            using (new FileStream(engine.StagedFile!, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }   // lease released
            Assert.True(card.CanRetry);
            await card.RetryAsync();
            Assert.Equal(UpdatePhase.ConfirmingInstall, card.Phase);
        });
    }

    [Fact]
    public void A_staged_file_that_fails_its_last_check_is_reported_and_never_handed_over()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script { PrepareThrows = new UpdateRejectedException(RejectionReason.HashMismatch) };
            var handoffs = new Handoffs();
            var card = Card(engine, handoffs);
            await card.CheckAsync();
            await card.DownloadAsync();
            card.Install();
            card.ConfirmInstall();
            Assert.Equal(UpdatePhase.DownloadFailed, card.Phase);
            Assert.Equal(Strings.Format("Update.Code", "HashMismatch"), card.RejectionText);
            Assert.Empty(handoffs.Started);
        });
    }

    [Theory]
    [InlineData(UpdateCheckState.Offline, UpdatePhase.Offline, "Update.State.Offline")]
    [InlineData(UpdateCheckState.Error, UpdatePhase.Error, "Update.State.Error")]
    [InlineData(UpdateCheckState.Invalid, UpdatePhase.Invalid, "Update.State.Invalid")]
    public void Failed_checks_say_what_happened_offer_retry_and_never_a_download(UpdateCheckState state, UpdatePhase phase, string key)
    {
        OnUiThread(async () =>
        {
            using var engine = new Script
            {
                OnCheck = _ => Task.FromResult(new UpdateCheckResult(state, state == UpdateCheckState.Invalid ? Release : null,
                    Rejection: state == UpdateCheckState.Invalid ? RejectionReason.SignatureInvalid : null)),
            };
            var card = Card(engine, new Handoffs());
            await card.CheckAsync();
            Assert.Equal(phase, card.Phase);
            Assert.Equal(Strings.Get(key), card.StatusText);
            Assert.True(card.CanRetry);
            Assert.False(card.CanDownload);
            Assert.False(card.ShowIndicator);
            if (state == UpdateCheckState.Invalid)
                Assert.Equal(Strings.Format("Update.Code", "SignatureInvalid"), card.RejectionText);

            engine.OnCheck = _ => Task.FromResult(new UpdateCheckResult(UpdateCheckState.Available, Release, Manifest()));
            await card.RetryAsync();
            Assert.Equal(UpdatePhase.Available, card.Phase);
            Assert.Equal(2, engine.Checks);
        });
    }

    [Fact]
    public void Link_only_offers_the_release_page_built_from_the_approved_repository_and_nothing_else()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script { OnCheck = _ => Task.FromResult(new UpdateCheckResult(UpdateCheckState.LinkOnly, Release)) };
            var opened = new List<Uri>();
            var card = Card(engine, new Handoffs(), opened: opened);
            await card.CheckAsync();
            Assert.Equal(Strings.Format("Update.State.LinkOnly", "1.0.3"), card.StatusText);
            Assert.True(card.CanOpenPage);
            Assert.False(card.CanDownload);
            Assert.True(card.ShowIndicator);
            card.OpenReleasePage();
            Assert.Equal(Release.Page, Assert.Single(opened));
        });
    }

    [Fact]
    public void A_release_page_that_is_not_https_on_github_is_never_opened()
    {
        OnUiThread(async () =>
        {
            var evil = new ReleaseCandidate("v1.0.3", ReleaseVersion.Parse("1.0.3"), new Uri("http://evil.example/x"));
            using var engine = new Script { OnCheck = _ => Task.FromResult(new UpdateCheckResult(UpdateCheckState.LinkOnly, evil)) };
            var opened = new List<Uri>();
            var card = Card(engine, new Handoffs(), opened: opened);
            await card.CheckAsync();
            card.OpenReleasePage();
            Assert.Empty(opened);
        });
    }

    [Fact]
    public void Cancel_stops_a_check_and_a_download_and_leaves_nothing_staged()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script
            {
                OnCheck = async ct => { await Task.Delay(Timeout.Infinite, ct); return null!; },
            };
            var card = Card(engine, new Handoffs());
            var check = card.CheckAsync();
            Assert.Equal(UpdatePhase.Checking, card.Phase);
            Assert.Equal(Strings.Get("Update.State.Checking"), card.StatusText);
            Assert.True(card.CanCancel);
            card.Cancel();
            await check;
            Assert.Equal(UpdatePhase.Cancelled, card.Phase);

            engine.OnCheck = _ => Task.FromResult(new UpdateCheckResult(UpdateCheckState.Available, Release, Manifest()));
            engine.OnDownload = async (progress, ct) =>
            {
                progress?.Report(1_048_576);
                await Task.Delay(Timeout.Infinite, ct);
                return null!;
            };
            await card.CheckAsync();
            var download = card.DownloadAsync();
            await Settle();
            Assert.Equal(UpdatePhase.Downloading, card.Phase);
            Assert.True(card.ShowProgress);
            Assert.Equal(50, card.ProgressPercent);
            Assert.Equal(Strings.Format("Update.State.Progress", Strings.Format("Update.Megabytes", 1.0), Strings.Format("Update.Megabytes", 2.0)), card.ProgressText);
            card.Cancel();
            await download;
            Assert.Equal(UpdatePhase.Cancelled, card.Phase);
            Assert.Equal(Strings.Get("Update.State.Cancelled"), card.StatusText);
            Assert.False(card.CanInstall);
        });
    }

    [Fact]
    public void A_rejected_download_is_reported_with_its_code_and_retry_downloads_again()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script
            {
                OnDownload = (_, _) => Task.FromException<StagedPackage>(new UpdateRejectedException(RejectionReason.LengthMismatch)),
            };
            var card = Card(engine, new Handoffs());
            await card.CheckAsync();
            await card.DownloadAsync();
            Assert.Equal(UpdatePhase.DownloadFailed, card.Phase);
            Assert.Equal(Strings.Format("Update.Code", "LengthMismatch"), card.RejectionText);
            Assert.False(card.CanInstall);

            engine.OnDownload = null;
            await card.RetryAsync();
            Assert.Equal(UpdatePhase.Downloaded, card.Phase);
            Assert.Equal(2, engine.Downloads);
        });
    }

    [Fact]
    public void A_download_that_loses_the_connection_is_offline_and_retry_resumes_the_download()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script
            {
                OnDownload = (_, _) => Task.FromException<StagedPackage>(new HttpRequestException("gone")),
            };
            var card = Card(engine, new Handoffs());
            await card.CheckAsync();
            await card.DownloadAsync();
            Assert.Equal(UpdatePhase.Offline, card.Phase);
            engine.OnDownload = null;
            await card.RetryAsync();
            Assert.Equal(UpdatePhase.Downloaded, card.Phase);
            Assert.Equal(1, engine.Checks);
        });
    }

    [Fact]
    public void A_portable_copy_downloads_the_zip_and_can_never_reach_the_installer()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script();
            var handoffs = new Handoffs();
            var revealed = new List<string>();
            var card = Card(engine, handoffs, InstallKind.Portable, revealed: revealed);
            Assert.Equal(Strings.Get("Update.DownloadPortable"), card.DownloadLabel);
            await card.CheckAsync();
            await card.DownloadAsync();
            Assert.Equal(UpdatePhase.PortableReady, card.Phase);
            Assert.EndsWith("_Portable_win-x64.zip", engine.StagedFile, StringComparison.Ordinal);
            Assert.Equal(Strings.Format("Update.State.Portable", "1.0.3"), card.StatusText);
            Assert.False(card.CanInstall);
            card.Install();
            card.ConfirmInstall();
            Assert.Empty(handoffs.Started);
            Assert.Equal(0, engine.Prepares);
            Assert.True(card.CanShowFile);
            card.ShowFile();
            Assert.Equal(engine.StagedFile, Assert.Single(revealed));
        });
    }

    [Fact]
    public void Later_hides_the_marker_but_keeps_the_download()
    {
        OnUiThread(async () =>
        {
            using var engine = new Script();
            var card = Card(engine, new Handoffs());
            await card.CheckAsync();
            await card.DownloadAsync();
            Assert.True(card.ShowIndicator);
            card.Later();
            Assert.False(card.ShowIndicator);
            Assert.Equal(UpdatePhase.Downloaded, card.Phase);
            Assert.True(card.CanInstall);
        });
    }

    [Fact]
    public void The_daily_check_runs_only_when_switched_on_and_due_and_never_downloads()
    {
        OnUiThread(async () =>
        {
            var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
            using var engine = new Script { LastCheckUtc = now.AddHours(-30) };
            var off = Card(engine, new Handoffs(), clock: () => now);
            await off.MaybeCheckDailyAsync();
            Assert.Equal(0, engine.Checks);

            var on = Card(engine, new Handoffs(), daily: true, clock: () => now);
            await on.MaybeCheckDailyAsync();
            Assert.Equal(1, engine.Checks);
            Assert.Equal(UpdatePhase.Available, on.Phase);
            Assert.Equal(0, engine.Downloads);

            await on.MaybeCheckDailyAsync();   // Available is not a resting state, and it is no longer due
            Assert.Equal(1, engine.Checks);

            engine.LastCheckUtc = now.AddHours(-2);
            var recent = Card(engine, new Handoffs(), daily: true, clock: () => now);
            await recent.MaybeCheckDailyAsync();
            Assert.Equal(1, engine.Checks);
        });
    }

    [Theory]
    [InlineData(UpdateOutcome.Succeeded, "Update.Outcome.Succeeded", true)]
    [InlineData(UpdateOutcome.NotApplied, "Update.Outcome.NotApplied", false)]
    [InlineData(UpdateOutcome.Unknown, "Update.Outcome.Unknown", false)]
    public void The_previous_runs_update_is_reported_by_what_is_running_now(UpdateOutcome outcome, string key, bool good)
    {
        OnUiThread(() =>
        {
            using var engine = new Script();
            var card = Card(engine, new Handoffs(), startup: new StartupOutcome(outcome, "1.0.1", "1.0.3"));
            var expected = outcome == UpdateOutcome.NotApplied
                ? Strings.Format(key, "1.0.3", "1.0.2")
                : Strings.Format(key, "1.0.2");
            Assert.Equal(expected, card.OutcomeText);
            Assert.Equal(good, card.OutcomeIsGood);
            card.DismissOutcome();
            Assert.Null(card.OutcomeText);
            return Task.CompletedTask;
        });
    }

    // --------------------------------------------------------- with the shell

    private static void WithShell(Func<ShellViewModel, string, Task> body)
    {
        var folder = Path.Combine(Path.GetTempPath(), "sav-upd-shell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            OnUiThread(async () =>
            {
                var db = Path.Combine(folder, "accounts.db");
                using var store = new AccountStore(db);
                var steam = new MockSteamAdapter { SteamRunning = true };
                var shell = new ShellViewModel(steam, new SwitchCoordinator(steam), store, Dispatcher.CurrentDispatcher,
                    databasePath: db, preferences: UserPreferences.Load(db));
                await body(shell, db);
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void The_shells_gate_sees_a_running_switch_and_a_handoff_stops_further_switches()
    {
        WithShell(async (shell, _) =>
        {
            using var engine = new Script();
            var started = new List<ProcessStartInfo>();
            HandoffLease? lease = null;
            var card = shell.AttachUpdates(engine, Installed, InstallKind.Installed, (l, s) => { lease = l; started.Add(s); return true; });
            await card.CheckAsync();
            await card.DownloadAsync();

            shell.Switching.IsRunning = true;
            card.Install();
            card.ConfirmInstall();
            Assert.Equal(UpdatePhase.Blocked, card.Phase);
            Assert.Empty(started);

            shell.Switching.IsRunning = false;
            card.Install();
            card.ConfirmInstall();
            Assert.Single(started);
            Assert.True(shell.Switching.Suspended);
            lease!.Dispose();
        });
    }

    [Fact]
    public void Once_handed_over_no_route_can_start_a_switch()
    {
        ShellHarness.Run(
            (steam, _) => steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111")),
            ctx =>
            {
                var target = ctx.Shell.Accounts.Single(a => a.Steam is not null);
                ctx.Shell.Switching.Suspended = true;
                ctx.Shell.Switching.RunAsync(target, null).GetAwaiter().GetResult();
                Assert.False(ctx.Shell.Switching.IsRunning);
                Assert.Equal(0, ctx.Steam.ShutdownCount);
                Assert.Equal(0, ctx.Steam.StartCount);
            });
    }

    [Fact]
    public void A_handoff_that_fails_lets_switching_resume()
    {
        WithShell(async (shell, _) =>
        {
            using var engine = new Script();
            var card = shell.AttachUpdates(engine, Installed, InstallKind.Installed, (l, _) => { l.Dispose(); return false; });
            await card.CheckAsync();
            await card.DownloadAsync();
            card.Install();
            card.ConfirmInstall();
            Assert.Equal(UpdatePhase.HandoffFailed, card.Phase);
            Assert.False(shell.Switching.Suspended);
        });
    }

    [Fact]
    public void The_daily_setting_is_saved_and_applied_on_the_next_start()
    {
        WithShell((shell, db) =>
        {
            using var engine = new Script();
            var card = shell.AttachUpdates(engine, Installed, InstallKind.Installed, (_, _) => false);
            Assert.False(card.CheckDaily);
            card.CheckDaily = true;
            Assert.True(UserPreferences.Load(db).CheckForUpdatesDaily);

            // A NEW shell from the saved file -- the layer that applies it.
            using var store2 = new AccountStore(db);
            var steam = new MockSteamAdapter();
            var again = new ShellViewModel(steam, new SwitchCoordinator(steam), store2, Dispatcher.CurrentDispatcher,
                databasePath: db, preferences: UserPreferences.Load(db));
            Assert.True(again.AttachUpdates(engine, Installed, InstallKind.Installed, (_, _) => false).CheckDaily);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void A_start_after_an_update_opens_on_settings_where_the_result_is_said()
    {
        WithShell((shell, _) =>
        {
            using var engine = new Script();
            Assert.NotEqual(Page.Settings, shell.Page);
            shell.AttachUpdates(engine, Installed, InstallKind.Installed, (_, _) => false,
                new StartupOutcome(UpdateOutcome.Succeeded, "1.0.1", "1.0.2"));
            Assert.Equal(Page.Settings, shell.Page);
            return Task.CompletedTask;
        });
    }

    // ------------------------------------------------------------- strings

    [Fact]
    public void Every_update_string_exists_in_both_languages_with_the_same_placeholders()
    {
        var keys = Strings.Keys.Where(k => k.StartsWith("Update.", StringComparison.Ordinal)).ToList();
        Assert.True(keys.Count >= 40, $"only {keys.Count} update strings");
        foreach (var key in keys.Append("Settings.LanguageHint"))
        {
            var (en, ar) = Strings.Both(key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(ar), key);
            Assert.NotEqual(en, ar);
            static string Holes(string s) => string.Join(",", System.Text.RegularExpressions.Regex
                .Matches(s, @"\{\d+(:[^}]*)?\}").Select(m => m.Value).Order());
            Assert.Equal(Holes(en), Holes(ar));
        }
    }
}

/// <summary>The card's bindings, and that the Settings page has no English typed into it.</summary>
public class UpdateMarkupTests
{
    private static string Markup(string relativePath)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "src", "SAV.Desktop", relativePath);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(relativePath);
    }

    [Theory]
    [InlineData("StatusText")] [InlineData("InstalledText")] [InlineData("LastCheckText")] [InlineData("OutcomeText")]
    [InlineData("RejectionText")] [InlineData("SizeText")] [InlineData("NotesText")] [InlineData("ProgressPercent")]
    [InlineData("ProgressText")] [InlineData("ShowProgress")] [InlineData("ShowConfirm")] [InlineData("CanCheckNow")]
    [InlineData("CanDownload")] [InlineData("CanInstall")] [InlineData("CanCancel")] [InlineData("CanLater")]
    [InlineData("CanRetry")] [InlineData("CanOpenPage")] [InlineData("CanShowFile")] [InlineData("CheckDaily")]
    [InlineData("CheckCommand")] [InlineData("DownloadCommand")] [InlineData("InstallCommand")]
    [InlineData("ConfirmInstallCommand")] [InlineData("CancelCommand")] [InlineData("LaterCommand")]
    [InlineData("RetryCommand")] [InlineData("OpenReleasePageCommand")] [InlineData("ShowFileCommand")]
    [InlineData("DismissOutcomeCommand")] [InlineData("DownloadLabel")] [InlineData("OutcomeIsGood")]
    public void The_settings_card_binds(string property) =>
        Assert.Matches(@"(\{Binding\s+(Path=)?|<Binding Path="")" + property + @"\b", Markup("Views/SettingsView.xaml"));

    [Fact]
    public void The_card_is_bound_to_the_updater_and_the_sidebar_marker_to_its_indicator()
    {
        Assert.Contains("DataContext=\"{Binding Updates}\"", Markup("Views/SettingsView.xaml"), StringComparison.Ordinal);
        Assert.Contains("{Binding Updates.ShowIndicator", Markup("Views/ShellWindow.xaml"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_settings_page_has_no_text_typed_into_the_markup()
    {
        // Language names are deliberately shown in their own script.
        var literals = System.Text.RegularExpressions.Regex
            .Matches(Markup("Views/SettingsView.xaml"), @"(?:Text|Content)=""([^""{][^""]*)""")
            .Select(m => m.Groups[1].Value)
            .Where(v => v is not "English" and not "العربية" && !v.StartsWith("&#x", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(literals);
    }
}
