using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using SAV.Core;
using SAV.Desktop.Services;
using SAV.Desktop.ViewModels;
using SAV.Desktop.Views;
using SAV.Infrastructure;
using SAV.Steam;

namespace SAV.Desktop;

/// <summary>
/// Composition root. The Steam adapter is bound to <see cref="ISteamAdapter"/>
/// here and nowhere else, so swapping in <see cref="MockSteamAdapter"/> for a
/// demo or a UI test touches exactly one line.
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _services;
    private TrayIcon? _tray;
    private bool _handlingFailure;
    private static Mutex? _singleInstance;

    /// <summary>
    /// False until the shell is up. An exception before that point means the
    /// application never became usable, so swallowing it would leave a process
    /// with no window -- which is exactly what happened when a stale resource
    /// key broke startup: the handler kept a zombie alive holding its own
    /// executable open.
    /// </summary>
    private bool _startupComplete;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Without this a WPF app dies silently on an unhandled exception: the
        // window vanishes and the user is told nothing. Found when a bad
        // --screenshot path killed the process with no message at all.
        DispatcherUnhandledException += OnUnhandledException;
        _startupComplete = false;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteCrashNote(args.ExceptionObject as Exception);

        // An isolated update-test build NEVER talks to Steam, whatever the
        // command line says: it runs on the mock adapter and its own data
        // folder, so an end-to-end update test cannot touch the user's Steam.
        var useMock = e.Args.Contains("--mock", StringComparer.OrdinalIgnoreCase)
                      || SAV.Diagnostics.AppIdentity.IsTestBuild;

        // Single instance, per user.
        //
        // SwitchCoordinator's gate is an instance field, so it guards one
        // process only. Two copies of SAV -- the portable build and the
        // installed one, say -- would run two coordinators against one Steam
        // client: two shutdowns, two registry writes, last writer wins, and both
        // verifiers polling the same ActiveProcess. One of them could report a
        // verified switch for an account the other selected.
        //
        // Mock runs are exempt so a demo can sit alongside a real instance.
        if (!useMock && !TryClaimSingleInstance())
        {
            ActivateExistingInstance();
            Shutdown(0);
            return;
        }

        // The user's remembered choices come first, so the command-line flags
        // below still override them for screenshots and review runs. Reading
        // them cannot fail in a way that matters: UserPreferences.Load falls
        // back to the defaults rather than throwing, because a preferences
        // file is never worth refusing to start over.
        // A screenshot run reads the stored preferences but never writes
        // them. Without that, --light and --table -- which are applied after
        // the window is built, so after preferences start being saved --
        // would persist, and every later capture would silently depend on the
        // order the screenshots had been taken in.
        var capturing = e.Args.Contains("--screenshot", StringComparer.OrdinalIgnoreCase);
        var preferences = UserPreferences.Load(DatabasePath(useMock));
        if (preferences.Language == "ar")
            SAV.Localization.Strings.SetLanguage(SAV.Localization.AppLanguage.Arabic);
        if (preferences.Theme == "light")
            Services.ThemeManager.Apply(Services.AppTheme.Light);

        // Start in Arabic for review and screenshots; the in-app toggle does the
        // same thing live.
        if (e.Args.Contains("--ar", StringComparer.OrdinalIgnoreCase))
            SAV.Localization.Strings.SetLanguage(SAV.Localization.AppLanguage.Arabic);

        // Check SAV's own data BEFORE opening it. AccountStore opens with
        // ReadWriteCreate, so a missing database would otherwise be recreated
        // empty without a word -- and an empty account list is indistinguishable
        // from a genuine fresh install once that has happened.
        var databasePath = DatabasePath(useMock);
        var recovery = StartupRecovery.Proceed(databasePath);
        if (!recovery.Continue)
        {
            // A refusal the user never heard is the silent exit -- they
            // double-click SAV and nothing happens. Two different faults reach
            // it: the question could not be put (CouldNotAsk), or the refusal
            // itself could not be shown (NeedsExplaining).
            //
            // NeedsExplaining, not Unexplained. Unexplained asks whether
            // anything at all went undelivered, which is the question for the
            // log below, not for the dialog.
            //
            // This used to say "every other refusal has already been explained
            // by a dialog from the recovery prompt" and handle only the first.
            // A fifth audit falsified that comment: the policy swallows every
            // Say* call, so the CannotProtect refusal -- the one taken
            // precisely to tell the user about records they must move by hand
            // -- exited with no dialog, no log line and no crash note. Do not
            // reintroduce an assumption here about what the policy has already
            // said; ask it, as below.
            // Logging and telling are SEPARATE questions, and conflating them
            // put a second dialog in front of users who had just read the real
            // refusal: a failed SayKeptAside sets Unexplained even when
            // SayCannotProtect itself was delivered, so SAV said "could not
            // display the message" immediately after displaying it.
            //
            // Always log what did not arrive. The failed message may be the
            // only thing that named a .kept- copy, and on a refusal this is
            // the only route to errors.log -- the Continue-path note below
            // sits after the return.
            if (recovery.Undelivered is { Count: > 0 } lost)
            {
                WriteCrashNote(new InvalidOperationException(
                    "SAV stopped before opening the account database. What it could not "
                    + "display: " + string.Join("; ", lost)));
            }

            // Tell when the user cannot have read the reason. The policy
            // decides that, deliberately: this file is WPF and has no
            // automated coverage, so a predicate written HERE is one nothing
            // can catch -- which is how the version of this line that asked
            // "did anything at all get through" shipped. It was satisfied by
            // any earlier question, so on 114 of 126 refusals in the grid's
            // muted pass SAV showed nothing and exited.
            if (recovery.CouldNotAsk || recovery.NeedsExplaining)
            {
                if (recovery.CouldNotAsk)
                {
                    WriteCrashNote(new InvalidOperationException(
                        "SAV needed to ask about recovering the account database and could not "
                        + "show the question, so it did not start. Nothing was changed, and no "
                        + "empty database was created."));
                }

                Tell(
                    "Steam Account Vault needs to tell you something about its data file, "
                    + "and could not display the message, so it has not started.\n\n"
                    + "Nothing was changed. Your accounts and any backup are untouched.\n\n"
                    + "Details were written to errors.log in SAV's data folder. Restarting "
                    + "Windows usually clears this.",
                    MessageBoxImage.Error);
            }

            // Exit 1, not 0. SAV refused to start, which is a failure however
            // deliberate: the user has been told to move a file by hand and
            // start again, and a wrapper, a scheduled task or a shortcut that
            // reads the exit code should not be told everything went fine.
            Shutdown(1);
            return;
        }

        // SAV is starting, so the user is not blocked -- but something it
        // meant to tell them did not arrive, and on two of these paths that
        // message is the ONLY mention the information ever gets: the name of
        // the .kept- copy made when a restore is declined, and the note that
        // says backups are paused indefinitely. Losing it silently is how a
        // user ends up with their records sitting under a filename nothing
        // ever named. The log line is not a substitute for the dialog; it is
        // the difference between recoverable and gone.
        if (recovery.Undelivered is { Count: > 0 } unsaid)
        {
            AppendNote(
                "SAV started, but could not show you this: " + string.Join("; ", unsaid));
        }

        var services = new ServiceCollection();

        var longNames = e.Args.Contains("--long-names", StringComparer.OrdinalIgnoreCase);
        if (useMock) services.AddSingleton<ISteamAdapter>(_ => DemoData.BuildMockAdapter(longNames));
        else services.AddSingleton<ISteamAdapter>(_ => new WindowsSteamAdapter());

        services.AddSingleton(sp => new SwitchCoordinator(sp.GetRequiredService<ISteamAdapter>()));
        services.AddSingleton(_ =>
        {
            // Demo only, mock only: force a protection state so the footer
            // and the locked-row marker can be rendered and looked at. These
            // two states are reached in real life by moving the database to
            // another Windows account or by running on a machine where
            // ProtectedData fails, neither of which can be staged for a
            // screenshot. The protectors below are the same shapes the tests
            // use; nothing here weakens protection on a real run, because
            // both branches require --mock.
            IDataProtector? demoProtector = null;
            if (useMock && e.Args.Contains("--demo-no-dpapi", StringComparer.OrdinalIgnoreCase))
            {
                demoProtector = new DemoBrokenProtector();
            }
            else if (useMock && e.Args.Contains("--demo-other-user", StringComparer.OrdinalIgnoreCase))
            {
                // Seed the file under one "Windows account", then open it
                // under another. The two steps matter: an earlier version
                // used a single protector that refused to decrypt even its
                // OWN output, which is a state real DPAPI cannot produce --
                // user B opens what user B protected, and fails on user A's.
                // That unfaithful double sent the whole feature down the
                // wrong branch and put a re-key button on screen that could
                // never have worked.
                using (var seed = new AccountStore(databasePath, new DemoUserProtector(1))) { }
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                demoProtector = new DemoUserProtector(2);
            }

            var store = new AccountStore(databasePath, demoProtector);

            // Demo runs only. The seeding is what makes the account states
            // reviewable at all: two of its records belong to accounts the
            // mock Steam does not list, which is the only way to see a
            // Previously Remembered card without waiting for real Steam to
            // drop a session. It never touches the real database, and it
            // leaves an existing demo database alone.
            if (useMock)
            {
                try { DemoData.SeedStore(store, longNames); }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                {
                    // A demo that cannot seed is still a usable demo; it just
                    // shows no stored details. Never worth failing startup.
                    AppendNote($"demo seeding skipped: {ex.GetType().Name}");
                }
            }

            return store;
        });
        services.AddSingleton(sp => new ShellViewModel(
            sp.GetRequiredService<ISteamAdapter>(),
            sp.GetRequiredService<SwitchCoordinator>(),
            sp.GetRequiredService<AccountStore>(),
            Dispatcher,
            capturing ? "" : databasePath,
            preferences));
        services.AddSingleton<ShellWindow>();

        _services = services.BuildServiceProvider();

        var window = _services.GetRequiredService<ShellWindow>();
        var shell = _services.GetRequiredService<ShellViewModel>();
        window.DataContext = shell;
        MainWindow = window;

        shell.AddAccountRequested += (_, _) =>
        {
            var wizard = new AddAccountWindow(shell) { Owner = window };
            wizard.ShowDialog();
            shell.Refresh();
        };

        // No Refresh afterwards on purpose. EditAccount updates the card in
        // place once the change has reached storage, and a full refresh here
        // would rebuild the list, throwing away the user's scroll position
        // and their place in it for no gain.
        shell.EditAccountRequested += (_, account) =>
        {
            new EditAccountWindow(shell, account) { Owner = window }.ShowDialog();
        };

        shell.ManageGroupsRequested += (_, _) =>
        {
            new ManageGroupsWindow(shell) { Owner = window }.ShowDialog();
        };

        // 1.0.1: records that name no Steam account. The link window
        // rebuilds the list itself on success, because two rows become one.
        shell.LinkAccountRequested += (_, account) =>
        {
            new LinkAccountWindow(shell, account) { Owner = window }.ShowDialog();
        };

        // Delete asks first, every time, with No as the default button. The
        // store refuses on its own if the record has meanwhile been linked,
        // so a confirmation shown for an unlinked label cannot delete an
        // account's record.
        shell.DeleteUnlinkedRequested += (_, account) =>
        {
            var options = SAV.Localization.Strings.IsRightToLeft
                ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign
                : MessageBoxOptions.None;
            var answer = MessageBox.Show(
                window,
                string.Format(SAV.Localization.Strings.Culture, SAV.Localization.Strings.Get("Unlinked.DeleteConfirm"), account.DisplayName),
                SAV.Localization.Strings.Get("Unlinked.DeleteTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                options);
            if (answer == MessageBoxResult.Yes) shell.DeleteUnlinkedRecord(account);
        };

        if (e.Args.Contains("--light", StringComparer.OrdinalIgnoreCase))
        {
            Services.ThemeManager.Apply(Services.AppTheme.Light);
            shell.SetThemeCommand.Execute("light");
        }

        if (e.Args.Contains("--list", StringComparer.OrdinalIgnoreCase))
            shell.SetViewModeCommand.Execute("1");
        if (e.Args.Contains("--table", StringComparer.OrdinalIgnoreCase))
            shell.SetViewModeCommand.Execute("2");
        if (e.Args.Contains("--unlinked", StringComparer.OrdinalIgnoreCase))
            shell.SelectedStatus = shell.StatusChoices.First(c => c.Status == AccountDisplayStatus.Unlinked);
        if (e.Args.Contains("--locked", StringComparer.OrdinalIgnoreCase))
            shell.LockCommand.Execute(null);
        if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
            shell.NavigateCommand.Execute("Settings");

        window.Show();

        // Take the backup only once the database has opened cleanly and the
        // shell is up, so a backup is never made from a database SAV has not
        // managed to read. A failure here is not worth interrupting anyone
        // over: the app works fine without it, and the next start tries again.
        //
        // recovery.BackupIsSafeToRefresh is the guard that matters. "Opened
        // cleanly" is not enough on its own: a database AccountStore has just
        // created from nothing opens perfectly cleanly and reports
        // "ok (0 records)", so without this check, declining a restore replaced
        // the user's only good backup with an empty one. BackupToIfSafe refuses
        // that same substitution independently, so the mistake would now have
        // to be made twice to cost anything.
        try
        {
            if (recovery.BackupIsSafeToRefresh)
            {
                var store = _services.GetRequiredService<AccountStore>();
                try
                {
                    if (store.CheckHealth().StartsWith("ok", StringComparison.Ordinal) &&
                        !store.BackupToIfSafe(StartupRecovery.BackupPathFor(databasePath), out var refused))
                    {
                        AppendNote($"startup backup skipped: {refused}");
                    }
                }
                finally
                {
                    // In a finally, and that is the fix for a gap a
                    // re-verification found. The rescue happens INSIDE
                    // BackupToIfSafe -- it renames a complete backup out of the
                    // way before writing a new one -- so if that method throws
                    // after rescuing, the rename has already happened on disk
                    // and the only record of it was in a list this line never
                    // reached. The user would be left with a .kept- file nobody
                    // had told them about, produced by the one failure path
                    // most likely to make them go looking.
                    //
                    // Logged whether the backup went ahead, was refused, or
                    // threw, because a rescue happens on all three and is the
                    // only record that a file the user may one day want has
                    // been renamed. Paths only -- these are SAV's own files in
                    // SAV's own folder, and nothing here is read from them.
                    //
                    // Its own guard, so a logging failure in here cannot
                    // replace the exception that is on its way out. A finally
                    // that throws discards the original, which would turn a
                    // reported backup failure into an unexplained one.
                    try
                    {
                        foreach (var kept in store.DrainRescued())
                            AppendNote($"a complete backup was moved to safety: {kept}");
                    }
                    catch (Exception drainFailure)
                        when (drainFailure is not OutOfMemoryException and not StackOverflowException)
                    {
                        // Deliberately silent: AppendNote is the thing that
                        // would have recorded this, and it is what just failed.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            WriteCrashNote(ex);
        }

        // The tray icon owns the window's close behaviour, so create it after
        // the window exists. Screenshot runs skip it: it would outlive the shot.
        var screenshotMode = e.Args.Contains("--screenshot", StringComparer.OrdinalIgnoreCase);
        if (!screenshotMode)
        {
            _tray = new TrayIcon(window, shell);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.Closed += (_, _) => Shutdown();
        }

        // Startup is complete HERE, not at window.Show(). An audit pointed out
        // the window between the two: with the flag already set, an exception
        // thrown while taking the startup backup or creating the tray icon is
        // treated as a recoverable post-startup failure, so SAV carries on
        // running with no tray icon -- which owns the close behaviour -- and
        // ShutdownMode still at its default, where closing the window ends the
        // process the tray was meant to keep alive. Benign in practice and free
        // to fix, which is reason enough.
        //
        // Moving it does change one thing deliberately: a failure in that
        // window now closes SAV with "could not finish starting" rather than
        // leaving it half-configured. That is the honest description of what
        // happened.
        _startupComplete = true;

        AttachUpdater(shell, useMock, e.Args);

        // Demo only, and only ever against the mock adapter: shows the switching
        // screen mid-flight for design review. Never touches real Steam.
        // --demo-storage-fail: provoke a REAL storage refusal so the notice
        // above the list can be rendered and looked at. Mock only.
        //
        // It asks for an alias another account already has, which is a path a
        // user reaches by typing, rather than setting StorageMessage directly.
        // A screenshot of a message assigned by the harness would prove the
        // Border draws and nothing about whether anything ever sets the
        // property -- and "nothing ever reads this property" is precisely the
        // defect the notice exists to fix.
        if (useMock && e.Args.Contains("--demo-storage-fail", StringComparer.OrdinalIgnoreCase))
        {
            var rows = shell.Accounts.Where(a => a.Record is not null).Take(2).ToList();
            if (rows.Count == 2)
                shell.EditAccount(rows[1], rows[0].Record!.Alias, null, null, null);
        }

        if (useMock && e.Args.Contains("--demo-switch", StringComparer.OrdinalIgnoreCase))
        {
            var target = shell.Accounts.FirstOrDefault(a => !a.IsActive);
            if (target is not null && shell.SwitchToCommand.CanExecute(target))
                shell.SwitchToCommand.Execute(target);
        }

        // --screenshot <path>: render the window with WPF itself and exit.
        // Capturing with PrintWindow proved unreliable for this app: it returned
        // a DPI-virtualized rect, and on a right-to-left window the WS_EX_LAYOUTRTL
        // GDI mirroring produced a mirrored bitmap that looked like a layout bug.
        // Rendering from inside the app removes both artifacts.
        var shotIndex = Array.FindIndex(e.Args, a => a.Equals("--screenshot", StringComparison.OrdinalIgnoreCase));
        if (shotIndex >= 0 && shotIndex + 1 < e.Args.Length)
        {
            var path = e.Args[shotIndex + 1];
            var delay = e.Args.Contains("--demo-switch", StringComparer.OrdinalIgnoreCase) ? 7000 : 1800;
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(delay),
            };
            var wantWizard = e.Args.Contains("--wizard", StringComparer.OrdinalIgnoreCase);
            var wantEdit = e.Args.Contains("--edit", StringComparer.OrdinalIgnoreCase);
            var wantGroups = e.Args.Contains("--groups", StringComparer.OrdinalIgnoreCase);
            var wantLink = e.Args.Contains("--link", StringComparer.OrdinalIgnoreCase);
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    if (wantWizard)
                    {
                        var dialog = new AddAccountWindow(shell) { Owner = window };
                        dialog.Show();
                        dialog.UpdateLayout();
                        Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        SaveWindowPng(dialog, path);
                        dialog.Close();
                    }
                    else if (wantGroups)
                    {
                        var dialog = new ManageGroupsWindow(shell) { Owner = window };
                        dialog.Show();
                        dialog.UpdateLayout();
                        Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        SaveWindowPng(dialog, path);
                        dialog.Close();
                    }
                    else if (wantLink && shell.Accounts.FirstOrDefault(a => a.IsUnlinked) is { } unlinked)
                    {
                        // 1.0.1's link dialog, for the same reason as the edit
                        // dialog below. An account that already has a record is
                        // selected so the merge questions are rendered too; the
                        // dialog is closed without confirming, so nothing is
                        // written.
                        var dialog = new LinkAccountWindow(shell, unlinked) { Owner = window };
                        dialog.Show();
                        var withRecord = dialog.Targets.Items.Cast<object>()
                            .FirstOrDefault(i => i.GetType().GetProperty("Target")?.GetValue(i)
                                is ViewModels.ShellViewModel.LinkTarget { Account.Record: not null });
                        if (withRecord is not null) dialog.Targets.SelectedItem = withRecord;
                        dialog.UpdateLayout();
                        Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        SaveWindowPng(dialog, path);
                        dialog.Close();
                    }
                    else if (wantEdit && shell.Accounts.Count > 0)
                    {
                        // The edit dialog is the one piece of new interface
                        // that no automated test can reach, and a XAML fault
                        // in it would surface only when a user opened it.
                        // Rendering it here is how it gets reviewed at all.
                        var subject = shell.Accounts.FirstOrDefault(a => a.Record is not null)
                                      ?? shell.Accounts[0];
                        var dialog = new EditAccountWindow(shell, subject) { Owner = window };
                        dialog.Show();
                        dialog.UpdateLayout();
                        Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        SaveWindowPng(dialog, path);
                        dialog.Close();
                    }
                    else if (ArgValue(e.Args, "--size") is { } size)
                    {
                        // --size 1920x1032 [--scale 1.25]: the main window laid
                        // out at that many DIPs and rasterised at that scale, so
                        // 1080p, 1440p and 4K at their usual Windows scaling can
                        // be reviewed on one machine. Layout in WPF depends only
                        // on the DIP size; the scale only changes the pixels.
                        var wh = size.Split('x', 'X');
                        var scale = ArgValue(e.Args, "--scale") is { } sc
                            ? double.Parse(sc, System.Globalization.CultureInfo.InvariantCulture) : 1.0;
                        SaveContentPng(window, double.Parse(wh[0], System.Globalization.CultureInfo.InvariantCulture),
                            double.Parse(wh[1], System.Globalization.CultureInfo.InvariantCulture), scale, path);
                    }
                    else
                    {
                        SaveWindowPng(window, path);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or ArgumentException or NotSupportedException)
                {
                    // --screenshot is a developer affordance; a bad path should
                    // exit with a code, not raise an unhandled exception.
                    WriteCrashNote(ex);
                    Environment.ExitCode = 2;
                }
                finally { Shutdown(); }
            };
            timer.Start();
        }
    }

    /// <summary>
    /// Keeps the app alive and tells the user, rather than disappearing.
    /// The message deliberately carries no file paths or account details.
    /// </summary>
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashNote(e.Exception);

        // Re-entrancy guard. MessageBox.Show pumps the dispatcher, so a
        // recurring exception (the 5s poll, say) would stack modal dialogs
        // without bound while the first one is still up.
        if (_handlingFailure)
        {
            // Handled, unless the fault is one SAV must not carry on from.
            //
            // This used to read `_startupComplete && !IsUnrecoverable(...)`,
            // which left a second exception during startup unhandled -- the
            // OS crash report on top of SAV's own dialog, and a duplicate
            // AppDomain log line. The exact symptom F8 was about, one nesting
            // level in. The startup branch below now ends the process itself,
            // so there is nothing left for a rethrow to accomplish.
            e.Handled = !IsUnrecoverable(e.Exception);
            return;
        }
        _handlingFailure = true;
        try
        {
            HandleFailure(e);
        }
        finally
        {
            _handlingFailure = false;
        }
    }

    private void HandleFailure(DispatcherUnhandledExceptionEventArgs e)
    {
        if (IsUnrecoverable(e.Exception))
        {
            // Quiesce first, as everything in here does, then say so and let
            // the exception go unhandled -- which ends the process.
            //
            // Deliberately NOT e.Handled, and deliberately not Shutdown(): a
            // clean shutdown would run more of SAV's own code, including the
            // account store's dispose path, on a process that has just proved
            // it cannot be trusted to run it. Letting WPF terminate is the
            // honest outcome and the safe one.
            ReleaseAfterFailure();

            // One honest limitation, which an audit was right to name. The
            // dialog below is a modal Win32 message loop, so it pumps the
            // dispatcher: queued continuations can still run while it is up,
            // including ones that write to the account database. That sits
            // awkwardly beside this branch's own reasoning for not calling
            // Shutdown(). Quiescing first is what narrows it -- the poll is
            // stopped and the switch guards are released before the dialog
            // appears -- but it does not close it. Suppressing dispatcher
            // processing around the dialog would, and is not done here because
            // a deadlock in the handler of last resort is a worse failure than
            // the one it would prevent, and it could not be verified. Stated
            // rather than papered over.
            // Building and showing a dialog allocates, which is the one thing
            // an OutOfMemoryException says cannot be relied on. The message is
            // a courtesy; closing is the requirement.
            Tell(
                FailureMessage(e.Exception, resumed: false, final: false)
                + Environment.NewLine + Environment.NewLine
                + "SAV must close. Continuing could damage your saved accounts.",
                MessageBoxImage.Error);

            return;
        }

        if (!_startupComplete)
        {
            // Nothing is usable yet. Keeping the process alive would leave a
            // window-less zombie holding files open. Fail fast, after telling
            // the user why the window they were waiting for never appeared.
            // Guarded, like the branch above. This one was not, and a
            // re-verification was right to flag it: an exception out of this
            // call escapes HandleFailure, escapes the DispatcherUnhandledException
            // handler, and kills the process with e.Handled never set and the
            // Shutdown(1) below never reached -- so the user gets the operating
            // system's crash report instead of SAV's explanation, which is the
            // double-report this branch's own comment says it exists to stop.
            Tell(
                FailureMessage(e.Exception, resumed: false, final: false)
                + Environment.NewLine + Environment.NewLine
                + "SAV could not finish starting and will close.",
                MessageBoxImage.Warning);

            // Handled, then Shutdown. Leaving it unhandled let WPF rethrow on
            // top of the shutdown that was already under way: the user got the
            // dialog above and then the operating system's crash report as
            // well, the AppDomain handler logged the same exception a second
            // time, and the exit code was the runtime's rather than the 1 this
            // line asks for. The process still has to end -- but it should end
            // the way SAV says, not twice.
            //
            // Safe here, and not above, because nothing about a failed startup
            // says the process itself is damaged: the case that drove this was
            // a stale resource key in a XAML file.
            e.Handled = true;
            Shutdown(1);
            return;
        }

        // Quiesce FIRST, then tell the user. The comment here used to say that
        // while the code did the opposite: MessageBox.Show pumps the
        // dispatcher, so the five-second poll went on firing -- and throwing --
        // behind the modal dialog the user was still reading.
        ReleaseAfterFailure();

        // Polling is stopped by the quiesce, and nothing used to start it
        // again. After any handled failure the active-account display froze
        // silently for the rest of the session while the window carried on
        // looking entirely healthy: a stale account shown as current, with no
        // indication it had stopped updating. That is precisely the
        // "running in an inconsistent state" the app must not be left in.
        //
        // So resume, but not without limit -- the poll is the likeliest source
        // of a repeating fault, and resuming into one would dialog the user
        // every five seconds. After a few, leave it stopped and say so, which
        // is the honest version of the same outcome.
        //
        // The counting, the two-minute episode window and the latch now live in
        // SAV.Core.FailureEpisodes, with its reasoning. They were four fields
        // and six lines here, which put a decision with three interacting
        // pieces of state inside a WPF class no unit test can reference -- the
        // same position the recovery decision was in when it lost data, and
        // StartupRecoveryPolicy exists because of it. Nothing about the
        // behaviour changed; it is now reachable from a test.
        var resume = _failures.ShouldResume(DateTime.UtcNow);

        // The last of the three, and the one where an unguarded dialog cost the
        // most. Everything after this line is what returns SAV to a consistent
        // state: resuming the poll so the active-account display is live again,
        // and e.Handled so WPF does not tear the process down on top of a
        // failure the handler has already dealt with. An exception out of the
        // dialog skipped both -- leaving exactly the state the brief forbids,
        // reached through the code written to prevent it.
        //
        // The dialog still comes BEFORE the resume, and that is deliberate
        // rather than overlooked. MessageBox.Show pumps the dispatcher, so a
        // poll resumed first would fire while the user is still reading -- and
        // the poll is the likeliest source of a repeating fault, which is the
        // defect the "quiesce FIRST" comment above records. Guarding the dialog
        // makes the resume unconditional without putting the poll back behind
        // it.
        Tell(
            FailureMessage(e.Exception, resumed: resume, final: !resume),
            MessageBoxImage.Warning);

        if (resume)
        {
            try
            {
                _services?.GetService<ShellViewModel>()?.ResumePolling();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                WriteCrashNote(ex);
            }
        }

        e.Handled = true;
    }

    /// <summary>
    /// A message box that cannot throw out of the handler of last resort.
    ///
    /// <para>All three dialogs in <see cref="HandleFailure"/> go through this.
    /// Two of them used to call <c>MessageBox.Show</c> directly, and a dialog
    /// is not a safe thing to call unguarded from there: it allocates, it
    /// creates a window, it pumps a modal message loop, and any of that can
    /// fail on a process that has just faulted. An exception escaping here
    /// escapes the handler, which kills the process with the recovery steps
    /// after the dialog never taken.</para>
    ///
    /// <para><see cref="IsUnrecoverable"/> rather than a type list, so an
    /// OutOfMemoryException from the dialog is still allowed to end the
    /// process -- that is this file's standing policy and a dialog is not the
    /// place to make an exception to it.</para>
    /// </summary>
    private static void Tell(string message, MessageBoxImage image)
    {
        try
        {
            MessageBox.Show(message, "Steam Account Vault", MessageBoxButton.OK, image);
        }
        catch (Exception dialogFailure) when (!IsUnrecoverable(dialogFailure))
        {
            // Recorded rather than swallowed in silence: a SAV that cannot put
            // a dialog on screen is worth knowing about, and the log is now the
            // only place it could say so.
            WriteCrashNote(dialogFailure);
        }
    }

    /// <summary>
    /// Exceptions after which the process itself can no longer be trusted, so
    /// SAV must close whatever else the handler would have preferred.
    ///
    /// <para>The handler's purpose is to keep SAV alive and tell the user, and
    /// for an ordinary fault that is right. An <see cref="OutOfMemoryException"/>
    /// is not an ordinary fault: the allocation that failed could have been
    /// anywhere, half an operation deep, and the next thing a resumed SAV does
    /// is poll Steam and write to the user's account database. "Left running in
    /// an unsafe or inconsistent state" is the exact description.</para>
    ///
    /// <para>These are NOT excluded by the catch filters elsewhere in this
    /// codebase, and an earlier version of this comment claimed they were. The
    /// eighteen filters in SAV exclude OutOfMemoryException and
    /// StackOverflowException only; SEHException and AccessViolationException
    /// appear nowhere outside this method. So an SEHException raised inside
    /// the recovery check, the account refresh or the startup backup is
    /// swallowed by one of those filters and never reaches here at all. This
    /// method is the last line, not the only one, and it is not a substitute
    /// for the filters being right.</para>
    ///
    /// <para>It looks inside wrappers, which the first version did not. An OOM
    /// thrown under reflection arrives as TargetInvocationException, one from a
    /// static constructor as TypeInitializationException, and one from
    /// <c>Task.Result</c> or <c>Wait()</c> as AggregateException -- and
    /// SwitchViewModel runs the coordinator through <c>Task.Run</c>. A type
    /// check on the outermost exception would have resumed polling on all
    /// three. The walk is depth-limited because an exception chain can be made
    /// cyclic.</para>
    ///
    /// <para><see cref="InsufficientMemoryException"/> is deliberately NOT in
    /// this set despite deriving from OutOfMemoryException. It means a check
    /// declined an allocation BEFORE attempting it, so nothing is half-done and
    /// nothing is damaged -- that is the whole reason the type exists.</para>
    ///
    /// <para>Two of the four can actually arrive. A StackOverflowException
    /// cannot be caught in .NET Core -- the runtime fast-fails the process --
    /// and an AccessViolationException is a corrupted-state exception that is
    /// not delivered to managed handlers by default. They are listed because
    /// the set is a statement of intent about what SAV will not resume from,
    /// and because a future runtime or a HandleProcessCorruptedStateExceptions
    /// setting would change which of them reach here. OutOfMemoryException and
    /// SEHException are the live cases today.</para>
    /// </summary>
    private static bool IsUnrecoverable(Exception? ex, int depth = 0)
    {
        if (ex is null || depth > 8) return false;

        if (ex is OutOfMemoryException and not InsufficientMemoryException
            || ex is StackOverflowException
            || ex is AccessViolationException
            || ex is System.Runtime.InteropServices.SEHException)
            return true;

        if (ex is AggregateException aggregate)
            return aggregate.InnerExceptions.Any(inner => IsUnrecoverable(inner, depth + 1));

        return IsUnrecoverable(ex.InnerException, depth + 1);
    }

    /// <summary>
    /// Whether to restart the background poll after a handled failure. See
    /// <see cref="FailureEpisodes"/>, which holds the counting, the episode
    /// window and the latch, and the reasoning for all three.
    /// </summary>
    private readonly FailureEpisodes _failures = new();

    /// <summary>
    /// What the user is told. It names the exception type only -- never its
    /// message, which carries account names, aliases and absolute paths.
    /// </summary>
    private static string FailureMessage(Exception ex, bool resumed, bool final)
    {
        var text = "Steam Account Vault hit an unexpected problem and stopped what it was doing."
            + Environment.NewLine + Environment.NewLine
            + ex.GetType().Name
            + Environment.NewLine + Environment.NewLine
            + "Your Steam accounts are unaffected: SAV holds no credentials. "
            + "Details were written to errors.log in SAV's data folder.";

        // Future tense, and an audit is the reason. This read "SAV has carried
        // on and is still checking which account is signed in" -- past tense,
        // written and shown BEFORE ResumePolling() is called, so a resume that
        // throws leaves the user holding a dialog that asserts something that
        // did not happen. Resuming first would mean polling behind a modal
        // dialog, which is the thing this ordering exists to avoid, so the
        // honest fix is the wording plus a pointer at the one signal that
        // cannot be wrong: the banner, which stays up precisely when the
        // resume failed.
        if (resumed)
            return text + Environment.NewLine + Environment.NewLine
                + "SAV is carrying on and will go back to checking which account is "
                + "signed in. If the banner at the top of the window still says checking "
                + "has stopped, restart SAV.";

        if (final)
            return text + Environment.NewLine + Environment.NewLine
                + "SAV has stopped checking which account is signed in, so the account "
                + "shown as active may now be out of date. Restart SAV to resume checking.";

        return text;
    }

    /// <summary>
    /// Quiesces anything that would keep throwing, so the user gets one message
    /// rather than a cascade.
    ///
    /// <para>This must be TOTAL. An earlier version caught only two exception
    /// types, so anything else thrown in here escaped the dispatcher handler
    /// before <c>e.Handled</c> was ever set -- and an exception raised inside a
    /// <c>DispatcherUnhandledException</c> handler kills the process. The
    /// handler meant to keep the app alive would have killed it, for exactly
    /// the error class it exists to absorb.</para>
    ///
    /// <para>It also deliberately does NOT re-read Steam or the database: if
    /// that read is what threw, doing it again here throws again.</para>
    ///
    /// <para>The filter below asks <see cref="IsUnrecoverable"/> rather than
    /// listing types of its own. It used to exclude all of
    /// OutOfMemoryException, which includes InsufficientMemoryException -- a
    /// type <c>IsUnrecoverable</c> deliberately treats as recoverable, because
    /// it means an allocation was declined before being attempted. So one
    /// thrown by the quiesce escaped the dispatcher handler and killed the
    /// process, while the same type arriving from anywhere else was resumed
    /// from. Two definitions of "fatal" in one handler is one too many.</para>
    /// </summary>
    private void ReleaseAfterFailure()
    {
        try
        {
            _services?.GetService<ShellViewModel>()?.QuiesceAfterFailure();
        }
        catch (Exception ex) when (!IsUnrecoverable(ex))
        {
            // Nothing further is safe to attempt. Record and carry on.
            WriteCrashNote(ex);
        }
    }

    /// <summary>
    /// Exceptions already written, so the same one is never recorded twice.
    ///
    /// <para>A dispatcher exception SAV declines to handle is rethrown and
    /// arrives again at the AppDomain handler, so the single failure the user
    /// most wants to read about appeared in errors.log as two identical lines,
    /// which reads like two faults. Reference equality, because it is literally
    /// the same object arriving by a second route.</para>
    ///
    /// <para>A set rather than one slot, which is what an audit found wrong
    /// with the first version. On the unrecoverable path the quiesce can throw
    /// and be logged, and the modal dialog pumps the dispatcher so anything
    /// arriving there is logged too -- each of which overwrote the single slot
    /// and let the original through a second time. The exact duplicate the fix
    /// was for. Cleared when it grows, since nothing here needs memory of a
    /// session's worth of faults.</para>
    ///
    /// <para>Locked because the AppDomain handler can run on another thread.
    /// The previous single field was benign under a race; a HashSet is not.</para>
    /// </summary>
    /// <para>Identity hashes, not the exceptions themselves. An audit pointed
    /// out that a set of up to 33 <see cref="Exception"/> objects held in a
    /// static keeps every captured stack trace, every inner exception and
    /// every object those close over alive for the life of the process -- a
    /// leak proportional to whatever the faulting code happened to be holding,
    /// in the one code path that runs when something has already gone wrong.
    /// <see cref="RuntimeHelpers.GetHashCode"/> gives the same
    /// reference-identity test and holds nothing. Two distinct exceptions can
    /// share a hash, in which case one note is skipped; that is a cosmetic
    /// cost on a deduplication set, and worth it.</para>
    private static readonly HashSet<int> Noted = [];

    private static readonly object NotedGate = new();

    private static void WriteCrashNote(Exception? ex)
    {
        if (ex is null) return;

        lock (NotedGate)
        {
            if (Noted.Count > 32) Noted.Clear();
            if (!Noted.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ex))) return;
        }

        // InvalidDataException is the one type SAV throws with the user's own
        // text inside the message: "The alias 'X' is already in use", and the
        // field-name validation failures. That text is right for the dialog the
        // UI builds from it and wrong for a file the user may send to someone,
        // and DiagnosticReport.Redact cannot help -- it removes SteamID64s and
        // named AccountIDs, which are recognisable shapes, and an alias is an
        // arbitrary string. Scrubbing arbitrary labels out of finished text is
        // also how a redaction rule starts eating legitimate content; this
        // project already had one destroy the Steam client build number.
        //
        // So the label never enters the log, rather than being chased out of
        // it. Same reasoning as the VDF parser reporting a line number and
        // never the line.
        // ex.Message is a property, and on a third-party or wrapper exception
        // it is arbitrary code that can itself throw. Reading it inside the
        // last-chance handler without a guard makes the reporting path a second
        // way to lose the process. The type name is the part worth having
        // anyway.
        string note;
        try
        {
            note = ex is InvalidDataException
                ? $"{ex.GetType().FullName}: (message withheld: validation messages quote the user's own labels)"
                : $"{ex.GetType().FullName}: {ex.Message}";
        }
        catch (Exception describeFailure)
            when (describeFailure is not OutOfMemoryException and not StackOverflowException)
        {
            note = "an exception whose own Message could not be read";
        }

        AppendNote(note);
    }

    /// <summary>
    /// Appends one line to errors.log, redacted, rotating the file when it
    /// grows. Used for crashes and for the handful of non-fatal events worth
    /// recording -- a skipped startup backup, say, which the user should be
    /// able to find an explanation for without SAV interrupting them over it.
    /// </summary>
    private static void AppendNote(string text)
    {
        try
        {
            var dir = SAV.Diagnostics.AppIdentity.DataRoot;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "errors.log");

            // Rotate before it grows without bound.
            const long maxBytes = 1024 * 1024;
            if (File.Exists(path) && new FileInfo(path).Length > maxBytes)
            {
                var previous = path + ".1";
                File.Delete(previous);
                File.Move(path, previous);
            }

            // Redact. Exception messages carry user text: the account store
            // embeds the user's alias, and .NET's own messages carry absolute
            // paths and so the Windows username. The crash dialog promises no
            // account details -- that promise has to hold for the file it
            // points at too. Every note goes through this, not just crash
            // notes, so a line added later cannot quietly become the exception.
            //
            // The VDF parser used to be on that list and no longer is: it
            // reports a line number and never the line. The comment here said
            // otherwise for a while, which is its own small lesson about
            // comments that describe other files.
            var message = SAV.Diagnostics.DiagnosticReport.Redact(text);
            message = RedactUserName(message);

            File.AppendAllText(path,
                $"{DateTimeOffset.Now:O}  {message}{Environment.NewLine}");
        }
        catch (Exception writeFailure)
            when (writeFailure is not OutOfMemoryException and not StackOverflowException)
        {
            // Nothing sensible left to do; never let logging itself crash the
            // app. This used to catch only IOException and
            // UnauthorizedAccessException, which a re-verification pointed out
            // is not the set of things the body above can throw: an empty
            // LocalApplicationData makes Directory.CreateDirectory throw
            // ArgumentException, the two Redact calls are regex work and can
            // throw RegexMatchTimeoutException, and a locked-down profile can
            // throw SecurityException.
            //
            // That mattered more than it looks, because of WHERE this is
            // called from. WriteCrashNote runs inside
            // DispatcherUnhandledException and inside the AppDomain's
            // UnhandledException handler. An exception escaping a last-chance
            // handler is not a logging failure; it is the process dying with
            // the original fault unreported and whatever the handler was about
            // to do -- the re-entrancy guard, the save, the dialog -- never
            // happening. The brief's requirement is that an unexpected
            // exception must not leave the application in an unsafe or
            // inconsistent state, and the narrow catch made the logger itself
            // the way to breach it.
            //
            // OOM and StackOverflow stay out, as everywhere else in this file:
            // neither is recoverable and neither is this code's business.
        }
    }

    private static string? ArgValue(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>
    /// Review only (<c>--screenshot</c> with <c>--size</c>). Resizes the real
    /// window to <paramref name="width"/> x <paramref name="height"/> DIPs and
    /// renders it at <paramref name="scale"/>. Windows caps a window at roughly
    /// the screen's size, so for the length of this one screenshot run the cap
    /// is lifted (WM_GETMINMAXINFO); otherwise a 4K layout could not be laid
    /// out on a smaller monitor.
    /// </summary>
    private static void SaveContentPng(Window window, double width, double height, double scale, string path)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook(LiftSizeCap);
        window.WindowState = WindowState.Normal;
        window.MaxWidth = window.MaxHeight = double.PositiveInfinity;
        window.Width = width;
        window.Height = height;
        window.UpdateLayout();
        Current.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

        // --size is the CLIENT area. Add back whatever the frame and title bar
        // took, so the content is laid out at exactly the size asked for.
        var target = (FrameworkElement)(window.Content ?? window);
        window.Width = width + (width - target.ActualWidth);
        window.Height = height + (height - target.ActualHeight);
        window.UpdateLayout();
        Current.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        window.UpdateLayout();

        var w = (int)Math.Ceiling(target.ActualWidth * scale);
        var h = (int)Math.Ceiling(target.ActualHeight * scale);
        var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(target);
        // Same mirroring compensation as SaveWindowPng, for the same reason.
        BitmapSource output = rtb;
        if (window.FlowDirection == FlowDirection.RightToLeft)
            output = new TransformedBitmap(rtb, new ScaleTransform(-1, 1));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static IntPtr LiftSizeCap(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (msg == WM_GETMINMAXINFO)
        {
            // MINMAXINFO: five POINTs; ptMaxTrackSize is the fifth (offset 32).
            System.Runtime.InteropServices.Marshal.WriteInt32(lParam, 32, 20000);
            System.Runtime.InteropServices.Marshal.WriteInt32(lParam, 36, 20000);
        }
        return IntPtr.Zero;
    }

    private static void SaveWindowPng(Window window, string path)
    {
        var source = PresentationSource.FromVisual(window);
        var m = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        var scaleX = m.M11 == 0 ? 1 : m.M11;
        var scaleY = m.M22 == 0 ? 1 : m.M22;

        var w = (int)Math.Ceiling(window.ActualWidth * scaleX);
        var h = (int)Math.Ceiling(window.ActualHeight * scaleY);
        if (w <= 0 || h <= 0) return;

        var target = window.Content as Visual ?? window;
        var rtb = new RenderTargetBitmap(w, h, 96 * scaleX, 96 * scaleY, PixelFormats.Pbgra32);
        rtb.Render(target);

        // A right-to-left WPF window gets WS_EX_LAYOUTRTL, so Windows mirrors the
        // window surface and WPF renders its content pre-mirrored to compensate.
        // On screen the two cancel out, but a visual-tree capture only sees the
        // pre-compensation pass, which comes out written backwards. Undo it here
        // so the saved image matches what the user actually sees.
        BitmapSource output = rtb;
        if (window.FlowDirection == FlowDirection.RightToLeft)
            output = new TransformedBitmap(rtb, new ScaleTransform(-1, 1));

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private const string SingleInstanceName = SAV.Diagnostics.AppIdentity.MutexName;
    private const string ActivateMessageName = SAV.Diagnostics.AppIdentity.ActivateMessage;

    private static bool TryClaimSingleInstance()
    {
        try
        {
            _singleInstance = new Mutex(initiallyOwned: true, SingleInstanceName, out var createdNew);
            if (createdNew) return true;
            _singleInstance.Dispose();
            _singleInstance = null;
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            // If the mutex cannot be used at all, do not block the user from
            // running their own application. Log it and carry on single-copy.
            WriteCrashNote(ex);
            return true;
        }
    }

    /// <summary>Asks the running copy to show itself, so the second launch is not silent.</summary>
    private static void ActivateExistingInstance()
    {
        try
        {
            var message = RegisterWindowMessage(ActivateMessageName);
            if (message != 0) PostMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, message, IntPtr.Zero, IntPtr.Zero);
        }
        catch (EntryPointNotFoundException) { /* nothing more we can do */ }
    }

    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(
        System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(
        System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>Replaces the user's profile path, and so their Windows username, with a placeholder.</summary>
    private static string RedactUserName(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
            text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

        var user = Environment.UserName;
        if (!string.IsNullOrEmpty(user) && user.Length > 2)
            text = text.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);

        return text;
    }

    private static string DatabasePath(bool useMock)
    {
        var dir = SAV.Diagnostics.AppIdentity.DataRoot;
        return Path.Combine(dir, useMock ? "demo.db" : "accounts.db");
    }

    /// <summary>
    /// Held from the moment the installer is verified until this process
    /// exits, so the file the installer runs from cannot be replaced after
    /// the last check. Never disposed on purpose: process exit releases it.
    /// </summary>
    private static SAV.Updates.HandoffLease? _installerLease;

    private System.Windows.Threading.DispatcherTimer? _dailyUpdateCheck;

    /// <summary>
    /// Builds the update card. A failure here must never stop SAV starting:
    /// it is logged and the card simply does not appear.
    /// </summary>
    private void AttachUpdater(ShellViewModel shell, bool useMock, string[] args)
    {
        try
        {
            var runningText = System.Reflection.Assembly.GetEntryAssembly()?
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!SAV.Updates.ReleaseVersion.TryParse(runningText, out var running)) return;

            SAV.Updates.IUpdateEngine engine;
            SAV.Updates.InstallKind kind;
            SAV.Updates.StartupOutcome startup;
            string? record = null;
            var demo = DemoUpdateEngine.StateFrom(args);
            if (useMock && !SAV.Diagnostics.AppIdentity.IsTestBuild)
            {
                // Mock runs never touch the real updater, its folder, or the network.
                var d = DemoUpdateEngine.For(demo ?? "notconfigured");
                (engine, kind, startup) = (d, d.Kind, d.Startup);
            }
            else
            {
                var dataRoot = SAV.Diagnostics.AppIdentity.DataRoot;
                // The installer's own record of how far it got; see SAV_Setup.nsi.
                using (var appKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\" + SAV.Diagnostics.AppIdentity.ShortName, writable: true))
                {
                    record = appKey?.GetValue("UpdateResult") as string;
                    if (record is not null) appKey!.DeleteValue("UpdateResult", throwOnMissingValue: false);
                }
                startup = SAV.Updates.UpdateStartup.Resolve(dataRoot, running, record);
                if (startup.Outcome is SAV.Updates.UpdateOutcome.NotApplied or SAV.Updates.UpdateOutcome.Unknown)
                    AppendNote($"update to {startup.TargetVersion} was not confirmed: {startup.Outcome}; running {running}");
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SAV.Diagnostics.AppIdentity.UninstallKey);
                kind = SAV.Updates.InstallKindRule.Detect(AppContext.BaseDirectory,
                    key?.GetValue("InstallLocation") as string, File.Exists);
                engine = SAV.Updates.UpdateServiceFactory.CreateShipped(dataRoot);
            }

            var updates = shell.AttachUpdates(engine, running, kind, StartInstaller, startup,
                openPage: uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(),
                revealFile: path => Process.Start("explorer.exe", "/select,\"" + path + "\"")?.Dispose());

#if SAV_TEST_IDENTITY
            // Isolated end-to-end test only: record the verdict on the previous
            // run's update, and drive the card through its real commands.
            File.WriteAllText(Path.Combine(SAV.Diagnostics.AppIdentity.DataRoot, "e2e-outcome.txt"),
                $"{startup.Outcome} running={running} target={startup.TargetVersion} record={record}");
            if (args.Contains("--e2e-update", StringComparer.OrdinalIgnoreCase))
            {
                _ = E2EDriveAsync(updates);
                return;
            }
#endif
            if (useMock && demo is not null && !SAV.Diagnostics.AppIdentity.IsTestBuild)
            {
                shell.Page = Page.Settings;
                _ = DriveDemoAsync(updates, engine as DemoUpdateEngine);
                return;
            }

            // The daily check, if the user turned it on: once now (after the
            // window is up), then re-evaluated hourly. Each run only shows a
            // result; nothing is downloaded without a press.
            _dailyUpdateCheck = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            _dailyUpdateCheck.Tick += async (_, _) => await updates.MaybeCheckDailyAsync().ConfigureAwait(true);
            _dailyUpdateCheck.Start();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(async () => await updates.MaybeCheckDailyAsync().ConfigureAwait(true)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            AppendNote($"update card not available: {ex.GetType().Name}");
        }
    }

#if SAV_TEST_IDENTITY
    private static async Task E2EDriveAsync(UpdateViewModel updates)
    {
        var log = Path.Combine(SAV.Diagnostics.AppIdentity.DataRoot, "e2e-log.txt");
        void Note(string s) => File.AppendAllText(log, $"{DateTimeOffset.Now:O} {s} phase={updates.Phase}{Environment.NewLine}");
        await updates.CheckAsync().ConfigureAwait(true);
        Note("checked");
        if (updates.Phase != UpdatePhase.Available) return;
        await updates.DownloadAsync().ConfigureAwait(true);
        Note("downloaded");
        updates.Install();
        Note("confirming");
        updates.ConfirmInstall();
        Note("confirmed");
    }
#endif

    private static async Task DriveDemoAsync(UpdateViewModel updates, DemoUpdateEngine? demo)
    {
        if (demo is null || !demo.HasRepository) return;
        var check = updates.CheckAsync();
        if (!check.IsCompleted) return;
        if (demo.DriveToDownload) { _ = updates.DownloadAsync(); }
        if (demo.DriveToConfirm) updates.Install();
        await check.ConfigureAwait(true);
    }

    /// <summary>
    /// Starts the verified installer and closes SAV. Returns false, and closes
    /// nothing, if Windows would not start it.
    /// </summary>
    private bool StartInstaller(SAV.Updates.HandoffLease lease, ProcessStartInfo start)
    {
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                                       or IOException or UnauthorizedAccessException)
        {
            AppendNote($"installer did not start: {ex.GetType().Name}");
            return false;
        }

        _installerLease = lease;
        _dailyUpdateCheck?.Stop();
        Dispatcher.BeginInvoke(new Action(() => Shutdown()));
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _services?.Dispose();
        try { _singleInstance?.ReleaseMutex(); } catch (ApplicationException) { /* not owned */ }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Demo only: a machine where Windows protection does not work.</summary>
    private sealed class DemoBrokenProtector : IDataProtector
    {
        public byte[] Protect(byte[] plaintext) =>
            throw new System.Security.Cryptography.CryptographicException("demo");

        public byte[] Unprotect(byte[] ciphertext) =>
            throw new System.Security.Cryptography.CryptographicException("demo");
    }

    /// <summary>
    /// Demo only: DPAPI CurrentUser modelled faithfully. Every blob carries
    /// the stamp of the account that protected it, and Unprotect refuses a
    /// blob stamped by anyone else -- while opening its own quite happily,
    /// which is the part a cruder double got wrong.
    /// </summary>
    private sealed class DemoUserProtector(byte who) : IDataProtector
    {
        public byte[] Protect(byte[] plaintext)
        {
            var copy = new byte[plaintext.Length + 1];
            copy[0] = who;
            for (var i = 0; i < plaintext.Length; i++) copy[i + 1] = (byte)(plaintext[i] ^ 0x5A);
            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            if (ciphertext.Length == 0 || ciphertext[0] != who)
                throw new System.Security.Cryptography.CryptographicException("another user");

            var copy = new byte[ciphertext.Length - 1];
            for (var i = 0; i < copy.Length; i++) copy[i] = (byte)(ciphertext[i + 1] ^ 0x5A);
            return copy;
        }
    }
}
