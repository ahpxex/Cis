using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Testing.Tests;

/// <summary>Whose clock it is: the test's, moved by the test and by what moves to a target, or real time's.</summary>
public sealed class ClockTests
{
    private static Window Waiting(Signal<bool> done) =>
        Window("Timer", size: new Size(200, 100), content: () =>
            StackPanel(padding: 12, content: () => Label(() => done.Value ? "Done" : "Waiting")));

    [Fact]
    public void A_wait_on_a_timer_says_the_clock_stood_still_and_moving_it_fires_the_timer()
    {
        var done = new Signal<bool>(false);
        using var ui = AppSession.Open(Waiting(done), Apps.Options());
        using var timer = ui.Platform.Dispatcher.PostDelayed(TimeSpan.FromMilliseconds(500), () => done.Value = true);

        var failure = Assert.Throws<ExpectationException>(() => Expect(ui.GetByText("Done")).ToBeVisible(TimeSpan.FromMilliseconds(100)));
        Assert.Contains("The clock didn't move while waiting, and a timer is due in 500 ms: move it on (AdvanceTime)", failure.Message, StringComparison.Ordinal);

        ui.AdvanceTime(TimeSpan.FromMilliseconds(499));
        Expect(ui.GetByText("Waiting")).ToBeVisible();
        ui.AdvanceTime(TimeSpan.FromMilliseconds(1));
        Expect(ui.GetByText("Done")).ToBeVisible();
    }

    [Fact]
    public void In_real_time_a_timer_fires_while_an_expectation_waits_and_the_test_doesnt_move_the_clock()
    {
        var done = new Signal<bool>(false);
        using var ui = AppSession.Open(Waiting(done), Apps.Options() with { RealTime = true });
        using var timer = ui.Platform.Dispatcher.PostDelayed(TimeSpan.FromMilliseconds(100), () => done.Value = true);

        Expect(ui.GetByText("Done")).ToBeVisible();

        Assert.Throws<InvalidOperationException>(() => ui.AdvanceTime(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void A_step_lets_a_fade_arrive_on_the_clock_and_isnt_held_up_by_a_spinner()
    {
        var shown = new Signal<bool>(false);
        var window = Window("Fade", size: new Size(240, 160), content: () =>
            StackPanel(spacing: 8, padding: 12, content: () =>
            {
                Button("Toggle", onClick: () => shown.Value = !shown.Value);
                Show(() => shown.Value, then: () => Label("Hello"), transition: Transition.Fade());
                ProgressRing(indeterminate: true, accessibilityLabel: "Busy");
            }));
        // The spinner asks for every frame for as long as it runs: opening doesn't wait for it, nor move the clock.
        using var ui = AppSession.Open(window, Apps.Options());
        Assert.Equal(TimeSpan.Zero, ui.Platform.Time);
        var start = ui.Platform.Time;

        ui.GetByRole(AccessibilityRole.Button, "Toggle").Click();

        // The fade ran its course, the clock moved a frame at a time for it and no further: a frame shows a refresh
        // interval after it is made, so the last is made that much before the fade ends (give or take the clock's ticks).
        var moved = ui.Platform.Time - start;
        var frame = ui.Platform.Options.RefreshInterval;
        var tick = TimeSpan.FromMilliseconds(0.01);
        Assert.InRange(moved, Transition.DefaultFadeDuration - frame - tick, Transition.DefaultFadeDuration + tick);
        Assert.False(ui.Window.IsTransitioning);
        Assert.True(ui.Window.IsSettled);
        Expect(ui.GetByText("Hello")).ToBeVisible();
    }
}
