using SAV.Core;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The give-up rule for the background poll after a handled crash.
///
/// <para>This is the second time a decision in this project has been found
/// sitting inside a WPF class where no test could reach it, and the first time
/// cost the user their backup. The logic here is small -- a counter, a window
/// and a latch -- and small logic with three interacting pieces of state is
/// exactly the kind that looks obviously right and is not. The latch in
/// particular has to survive the window reset, and nothing checked that.</para>
/// </summary>
public sealed class FailureEpisodeTests
{
    private static readonly DateTime Start = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_first_failures_resume_the_poll_and_the_last_one_gives_up()
    {
        var episodes = new FailureEpisodes();

        // Two dialogs with the poll coming back, then the third stops it. The
        // user is told to restart SAV at that point, so this is the last word.
        Assert.True(episodes.ShouldResume(Start));
        Assert.True(episodes.ShouldResume(Start.AddSeconds(5)));
        Assert.False(episodes.ShouldResume(Start.AddSeconds(10)));
        Assert.True(episodes.GaveUp);
    }

    [Fact]
    public void Unrelated_failures_an_hour_apart_do_not_accumulate()
    {
        // The reason the window exists. Without it, three faults spread across
        // an afternoon stop SAV checking which account is signed in for the
        // rest of the session -- and the active-account display then shows a
        // stale account as current with nothing saying it has stopped
        // updating, which is the "running in an inconsistent state" the brief
        // forbids.
        var episodes = new FailureEpisodes();

        for (var hour = 0; hour < 6; hour++)
        {
            Assert.True(
                episodes.ShouldResume(Start.AddHours(hour)),
                $"failure {hour + 1} was treated as part of an earlier episode");
            Assert.False(episodes.GaveUp);
            Assert.Equal(1, episodes.FailuresInEpisode);
        }
    }

    [Fact]
    public void A_quiet_window_does_not_undo_a_give_up()
    {
        // The mutation worth having a test for, and the one a reader is most
        // likely to introduce by "simplifying" the latch away: put the window
        // reset ahead of the latch and a fault arriving two minutes after the
        // give-up restarts the poll and clears the banner. That contradicts
        // the "Restart SAV to resume checking" the user has just read, and it
        // walks straight back into the fault that stopped the poll, for two
        // more dialogs.
        var episodes = new FailureEpisodes();

        episodes.ShouldResume(Start);
        episodes.ShouldResume(Start.AddSeconds(5));
        Assert.False(episodes.ShouldResume(Start.AddSeconds(10)));

        // Long past the episode window, which would reset the counter if the
        // latch did not come first.
        Assert.False(episodes.ShouldResume(Start.AddHours(3)));
        Assert.False(episodes.ShouldResume(Start.AddDays(1)));
        Assert.True(episodes.GaveUp);
    }

    [Fact]
    public void A_failure_just_inside_the_window_continues_the_episode()
    {
        // The boundary, in both directions, because "> window" and ">= window"
        // read the same and a counter that resets one failure too eagerly never
        // gives up at all.
        var episodes = new FailureEpisodes();

        Assert.True(episodes.ShouldResume(Start));
        Assert.True(episodes.ShouldResume(Start + FailureEpisodes.EpisodeWindow));
        Assert.Equal(2, episodes.FailuresInEpisode);

        var past = new FailureEpisodes();
        Assert.True(past.ShouldResume(Start));
        Assert.True(past.ShouldResume(Start + FailureEpisodes.EpisodeWindow + TimeSpan.FromTicks(1)));
        Assert.Equal(1, past.FailuresInEpisode);
    }

    [Fact]
    public void The_window_slides_from_the_last_failure_not_the_first()
    {
        // The mutation an audit demonstrated: measure the window from the
        // episode's FIRST failure instead of the last, and all the other tests
        // here stay green -- while SAV never gives up on a fault repeating
        // every 110 seconds, which is the outcome this type exists to stop.
        //
        // Nothing else here has two failures inside one window with a third
        // straddling it, which is the only shape that tells the two readings
        // apart. 110-second gaps: each is inside the two-minute window of the
        // one before it, so the episode continues and the third gives up. Under
        // the fixed-window reading the third is 220 seconds from the first,
        // past the window, so the counter resets and SAV dialogues the user
        // every 110 seconds for the rest of the session.
        var episodes = new FailureEpisodes();
        var gap = TimeSpan.FromSeconds(110);

        Assert.True(episodes.ShouldResume(Start));
        Assert.True(episodes.ShouldResume(Start + gap));
        Assert.Equal(2, episodes.FailuresInEpisode);

        Assert.False(episodes.ShouldResume(Start + gap + gap));
        Assert.True(episodes.GaveUp);
    }

    [Fact]
    public void The_limit_is_what_the_constant_says_it_is()
    {
        // Ties the behaviour to the constant rather than to the number 3, so
        // changing the constant changes the test's expectation with it instead
        // of silently making this test about nothing.
        var episodes = new FailureEpisodes();

        for (var i = 1; i < FailureEpisodes.MaxBeforeGivingUp; i++)
            Assert.True(episodes.ShouldResume(Start.AddSeconds(i * 5)));

        Assert.False(episodes.ShouldResume(
            Start.AddSeconds(FailureEpisodes.MaxBeforeGivingUp * 5)));
    }
}
