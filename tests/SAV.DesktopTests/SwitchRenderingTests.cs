using System.Windows.Threading;
using SAV.Core;
using SAV.Desktop.ViewModels;
using SAV.Localization;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// What the switch panel actually SHOWS for each outcome.
///
/// These exist because three arms in <c>ApplyReport</c> key on the outcome and
/// fall through to a default that means "failed" / "could not be verified". A
/// new outcome is therefore rendered WRONG by default rather than not at all,
/// and nothing in the suite could see it: the whole desktop suite stayed green
/// while a confirmed offline switch drew as a failure. Asserting the rendered
/// text is the point -- an enum assertion would have passed throughout.
/// </summary>
public class SwitchRenderingTests
{
    private static SwitchReport Report(SwitchOutcome outcome) => new()
    {
        Outcome = outcome,
        Stage = SwitchStage.VerifyingActiveAccount,
        Reason = "test",
        Target = SteamIdentity.FromAccountId(4444),
        TargetWantsOfflineMode = outcome == SwitchOutcome.OfflineSessionVerified,
        Stages = [SwitchStage.Preflight, SwitchStage.ClosingSteam,
                  SwitchStage.WaitingForSteamExit, SwitchStage.StartingSteam],
    };

    /// <summary>Drives the view model on a real STA thread, as WPF requires.</summary>
    private static void OnSta(Action<SwitchViewModel> body)
    {
        Exception? escaped = null;
        var thread = new Thread(() =>
        {
            try
            {
                var adapter = new MockSteamAdapter();
                var vm = new SwitchViewModel(
                    adapter,
                    new SwitchCoordinator(adapter),
                    Dispatcher.CurrentDispatcher);
                body(vm);
            }
            catch (Exception ex) { escaped = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("The STA test thread did not finish.");
        if (escaped is not null)
            throw new InvalidOperationException("The test body threw.", escaped);
    }

    [Fact]
    public void A_verified_offline_switch_is_not_drawn_as_a_failure()
    {
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.OfflineSessionVerified));

            // Was StepState.Failed through the `_ =>` arm.
            Assert.Equal(StepState.Done, vm.Steps[3].State);
            Assert.True(vm.ResultIsVerified);
        });
    }

    [Fact]
    public void A_verified_offline_switch_says_it_switched_and_not_that_it_failed()
    {
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.OfflineSessionVerified));

            var shown = vm.ResultMessage!;
            // The exact defect: it fell to Outcome.Unverified and told the
            // user the switch could not be verified, when it had been.
            Assert.NotEqual(Strings.Get("Outcome.Unverified"), shown);
            Assert.Equal(Strings.Get("Outcome.OfflineVerified"), shown);
            Assert.Contains("offline", shown, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void A_verified_offline_switch_is_recorded_as_verified_in_history()
    {
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.OfflineSessionVerified));

            var entry = Assert.Single(vm.History);
            // Said "unverified" in the panel while the dialog said "Switched".
            Assert.True(entry.Verified);
            Assert.Equal(nameof(SwitchOutcome.OfflineSessionVerified), entry.Outcome);
        });
    }

    [Fact]
    public void An_account_that_could_not_be_confirmed_is_still_not_called_verified()
    {
        // The other direction. Widening the verified flag far enough to cover
        // offline must not sweep up the outcome that means "we could not tell"
        // -- that is the false success this project exists to prevent.
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.SwitchedNotSignedIn));

            Assert.False(vm.ResultIsVerified);
            Assert.False(Assert.Single(vm.History).Verified);
        });
    }

    [Fact]
    public void An_authentication_prompt_still_renders_as_one()
    {
        // The offline work must not have blurred the case where the user
        // genuinely has to go and do something in Steam.
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.AuthenticationRequired));

            Assert.False(vm.ResultIsVerified);
            Assert.Equal(Strings.Get("Outcome.AuthRequired"), vm.ResultMessage);
            Assert.Equal(StepState.Failed, vm.Steps[3].State);
        });
    }

    [Fact]
    public void An_unverified_switch_does_not_draw_the_same_green_tick_as_a_verified_one()
    {
        // M11. SwitchedNotSignedIn mapped to StepState.Done, which the
        // converters render as a checkmark in #35C759 -- the same green as a
        // verified switch -- directly beside a message saying the switch is
        // UNVERIFIED. The class doc claims this screen "never shows done
        // until the engine says Completed". Failed would be wrong too:
        // nothing failed. It is its own state.
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.SwitchedNotSignedIn));

            Assert.Equal(StepState.Unverified, vm.Steps[3].State);
            Assert.NotEqual(StepState.Done, vm.Steps[3].State);
            Assert.NotEqual(StepState.Failed, vm.Steps[3].State);
            Assert.False(vm.ResultIsVerified);
        });
    }

    [Theory]
    [InlineData(false, SelectionRollback.NotNeeded, "Outcome.CancelledUnchanged", StepState.Pending)]
    [InlineData(false, SelectionRollback.Restored, "Outcome.CancelledRestored", StepState.Pending)]
    [InlineData(false, SelectionRollback.Failed, "Outcome.RestoreFailed", StepState.Pending)]
    [InlineData(true, SelectionRollback.NotNeeded, "Outcome.CancelledAfterStart", StepState.Unverified)]
    public void A_cancelled_switch_says_what_was_left_behind(
        bool steamStarted, SelectionRollback rollback, string key, StepState step)
    {
        // All four used to read "Could not verify the active account", which
        // does not tell the user that Steam now points somewhere else.
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.Cancelled) with
            {
                SteamWasStarted = steamStarted, Rollback = rollback,
            });

            Assert.Equal(Strings.Get(key), vm.ResultMessage);
            Assert.Equal(step, vm.Steps[3].State);
            Assert.False(vm.ResultIsVerified);
            Assert.False(Assert.Single(vm.History).Verified);
        });
    }

    [Theory]
    [InlineData(false, SelectionRollback.NotNeeded, "Outcome.StoppedUnchanged")]
    [InlineData(false, SelectionRollback.Restored, "Outcome.StoppedRestored")]
    [InlineData(true, SelectionRollback.NotNeeded, "Outcome.Unverified")]
    public void An_error_says_what_became_of_the_selection(bool steamStarted, SelectionRollback rollback, string key)
    {
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.AdapterError) with { SteamWasStarted = steamStarted, Rollback = rollback });
            Assert.Equal(Strings.Get(key), vm.ResultMessage);
            Assert.False(vm.ResultIsVerified);
        });
    }

    [Fact]
    public void A_failed_switch_that_could_not_be_undone_says_so()
    {
        OnSta(vm =>
        {
            vm.ApplyReport(Report(SwitchOutcome.AdapterError) with { Rollback = SelectionRollback.Failed });
            Assert.Equal(Strings.Get("Outcome.RestoreFailed"), vm.ResultMessage);
        });
    }
}
