using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Animations an app describes (<see cref="Animate(Func{float}, TimeSpan, Easing?, bool, string?)"/>, <see cref="Animate(Func{float}, Spring, bool, string?)"/>, <see cref="Animation{T}"/>):
/// where a value is frame by frame, what a new target does part way, what an idle while does, and that it asks for
/// frames only while it moves and allocates nothing then.
/// </summary>
public class AnimationTests
{
    private static readonly Color s_red = new(1, 0, 0);

    // Six refresh intervals, so each frame moves a sixth of the way.
    private static readonly TimeSpan s_duration = TimeSpan.FromSeconds(6.0 / 60);

    private sealed class Fade : IDisposable
    {
        public readonly Signal<bool> Shown = new(true);
        public readonly UIHarness UI;
        public Computed<float> Opacity = null!;
        public Box Box = null!;

        public Fade(Easing easing, bool checkFrames = true)
        {
            UI = new UIHarness(Window("Fade", content: () =>
                Box = Box(width: 20, height: 20, background: Colors.Red,
                    opacity: Opacity = Animate(() => Shown.Value ? 1 : 0, s_duration, easing))), checkFrames: checkFrames);
            UI.Frames();
        }

        /// <summary>One frame, a refresh interval after the last.</summary>
        public void Step()
        {
            UI.Platform.AdvanceTime(UI.Platform.Options.RefreshInterval);
            UI.Platform.RenderFrames();
        }

        public bool AsksForFrames => UI.View.IsFrameRequested;

        public void Dispose() => UI.Dispose();
    }

    [Fact]
    public void A_value_moves_to_each_new_target_over_the_duration_and_arrives_exactly()
    {
        using var fade = new Fade(Easing.Linear);
        // It starts at the first target, still.
        Assert.Equal(1, fade.Opacity.Value);
        Assert.False(fade.AsksForFrames);

        fade.Shown.Value = false;
        Assert.True(fade.AsksForFrames);
        // The first frame already shows it moving, as if the change had come a refresh interval before.
        for (var frame = 1; frame <= 5; frame++)
        {
            fade.Step();
            Assert.Equal(1 - (frame / 6f), fade.Opacity.Value, 1e-4f);
            Assert.Equal(fade.Opacity.Value, fade.Box.Opacity);
        }
        fade.Step();
        Assert.Equal(0, fade.Opacity.Value);
        Assert.Equal(0, fade.Box.Opacity);
        Assert.False(fade.AsksForFrames, fade.UI.Window.DescribeFrameRequests());
    }

    [Fact]
    public void A_new_target_part_way_starts_from_the_value_shown_and_takes_the_whole_duration()
    {
        using var fade = new Fade(Easing.Linear);
        fade.Shown.Value = false;
        for (var i = 0; i < 3; i++) fade.Step();
        Assert.Equal(0.5f, fade.Opacity.Value, 1e-4f);

        fade.Shown.Value = true;
        fade.Step();
        Assert.Equal(0.5f + (0.5f / 6), fade.Opacity.Value, 1e-4f);
        for (var i = 0; i < 4; i++) fade.Step();
        Assert.True(fade.AsksForFrames);
        fade.Step();
        Assert.Equal(1, fade.Opacity.Value);
        Assert.False(fade.AsksForFrames);

        // Back to the target it is at before a frame: there is nothing to move.
        fade.Shown.Value = false;
        fade.Shown.Value = true;
        fade.Step();
        Assert.Equal(1, fade.Opacity.Value);
        Assert.False(fade.AsksForFrames);
    }

    [Fact]
    public void A_transition_after_an_idle_while_starts_on_its_first_frame()
    {
        using var fade = new Fade(Easing.Linear);
        fade.UI.Platform.AdvanceTime(TimeSpan.FromSeconds(10));
        fade.UI.Frames();
        fade.Shown.Value = false;
        fade.Step();
        Assert.Equal(5 / 6f, fade.Opacity.Value, 1e-4f);
    }

    [Fact]
    public void Easing_shapes_the_way_but_not_where_it_ends()
    {
        using var fade = new Fade(Easing.EaseIn);
        fade.Shown.Value = false;
        for (var i = 0; i < 3; i++) fade.Step();
        Assert.Equal(1 - Easing.EaseIn.Apply(0.5f), fade.Opacity.Value, 1e-4f);
        for (var i = 0; i < 3; i++) fade.Step();
        Assert.Equal(0, fade.Opacity.Value);
    }

    /// <summary>
    /// While it moves, the window names it among what asks for frames, but not as something that animates for good (a
    /// clock, a sweeping bar): it ends by itself, so waiting for the window to settle waits for it.
    /// </summary>
    [Fact]
    public void While_it_moves_the_window_says_which_animation_asks_for_frames_until_it_arrives()
    {
        using var fade = new Fade(Easing.Linear);
        Assert.DoesNotContain("animation", fade.UI.Window.DescribeFrameRequests(), StringComparison.Ordinal);
        fade.Shown.Value = false;
        fade.Step();
        Assert.Contains("Animations moving to a target, asking for frames until they arrive:\n  an animation of () => Shown.Value ? 1 : 0",
            fade.UI.Window.DescribeFrameRequests(), StringComparison.Ordinal);
        Assert.True(fade.AsksForFrames);
        Assert.False(fade.UI.Window.IsAnimating);
        fade.UI.Session.Settle();
        Assert.DoesNotContain("animation", fade.UI.Window.DescribeFrameRequests(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_animation_stops_with_the_block_that_made_it_part_way_through()
    {
        var showing = new Signal<bool>(true);
        var shown = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Gone", content: () =>
            Show(() => showing.Value, () => Box(width: 20, height: 20, background: Colors.Red,
                opacity: Animate(() => shown.Value ? 1 : 0, TimeSpan.FromSeconds(10))))));
        ui.Frames();
        shown.Value = false;
        ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
        ui.Platform.RenderFrames();
        Assert.True(ui.View.IsFrameRequested);

        showing.Value = false;
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested, ui.Window.DescribeFrameRequests());
        Assert.DoesNotContain("animation", ui.Window.DescribeFrameRequests(), StringComparison.Ordinal);
        // The target changing later starts nothing.
        shown.Value = true;
        Assert.False(ui.View.IsFrameRequested);
    }

    [Fact]
    public void A_color_moves_mixed_with_premultiplied_alpha()
    {
        var hot = new Signal<bool>(false);
        Computed<Color>? color = null;
        using var ui = new UIHarness(Window("Color", content: () =>
            Box(width: 20, height: 20, background: color = Animate(() => hot.Value ? s_red : new Color(0, 0, 1, 0), s_duration, Easing.Linear))));
        ui.Frames();
        hot.Value = true;
        for (var i = 0; i < 3; i++)
        {
            ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
            ui.Platform.RenderFrames();
        }
        // Half way from transparent blue to red: red at half strength, no blue in it.
        var half = color!.Value;
        Assert.Equal(1, half.R, 1e-4f);
        Assert.Equal(0, half.B, 1e-4f);
        Assert.Equal(0.5f, half.A, 1e-4f);
        ui.Session.Settle();
        Assert.Equal(s_red, color.Value);
    }

    [Fact]
    public void An_animation_held_by_code_jumps_finishes_and_stops_when_told()
    {
        using var ui = new UIHarness(new Box(), new Size(40, 40));
        ui.Frames();
        using var animation = new Animation<float>(ui.Window, 0, TimeSpan.FromSeconds(1), Easing.Linear, static (a, b, t) => Interpolate.Number(a, b, t), "a test value");
        Assert.Equal("Animation of a test value", animation.ToString());

        animation.Target = 10;
        Assert.True(animation.IsMoving);
        Assert.True(ui.View.IsFrameRequested);
        animation.Finish();
        Assert.False(animation.IsMoving);
        Assert.Equal(10, animation.Value.Value);
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested);

        animation.Duration = TimeSpan.Zero;
        animation.Target = 20;
        Assert.Equal(20, animation.Value.Value);
        Assert.False(animation.IsMoving);

        animation.Duration = TimeSpan.FromSeconds(1);
        animation.Target = 30;
        animation.Dispose();
        Assert.False(animation.IsMoving);
        Assert.Equal(20, animation.Value.Value);
        Assert.Throws<ObjectDisposedException>(() => animation.Target = 40);
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested);
        Assert.Throws<ArgumentOutOfRangeException>(() => animation.Duration = TimeSpan.FromSeconds(-1));
    }

    [Fact]
    public void A_held_animation_jumps_to_a_value_and_tells_each_change_and_each_arrival()
    {
        using var ui = new UIHarness(new Box(), new Size(40, 40));
        ui.Frames();
        using var animation = new Animation<float>(ui.Window, 0, s_duration, Easing.Linear, static (a, b, t) => Interpolate.Number(a, b, t));
        var values = new List<float>();
        var arrivals = 0;
        animation.ValueChanged += values.Add;
        animation.Arrived += () => arrivals++;

        animation.Target = 6;
        for (var i = 0; i < 6; i++) Step(ui);
        Assert.Equal([1, 2, 3, 4, 5, 6], values.Select(v => MathF.Round(v, 3)));
        Assert.Equal(1, arrivals);

        // A jump part way puts the value there and ends the transition, without an arrival: the value is where it was put.
        values.Clear();
        animation.Target = 0;
        Step(ui);
        animation.JumpTo(2.5f);
        Assert.False(animation.IsMoving);
        Assert.Equal(2.5f, animation.Target);
        Assert.Equal([5, 2.5f], values.Select(v => MathF.Round(v, 3)));
        animation.Finish();
        Assert.Equal(1, arrivals);
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested);

        // From there a target goes on as from any other value.
        animation.Target = 4;
        for (var i = 0; i < 6; i++) Step(ui);
        Assert.Equal(4, animation.Value.Value);
        Assert.Equal(2, arrivals);
    }

    [Fact]
    public void Motion_goes_straight_to_its_target_while_the_user_asks_for_less_and_a_fade_still_fades()
    {
        using var ui = new UIHarness(new Box(), new Size(40, 40), new HeadlessOptions { ReducesMotion = true });
        ui.Frames();
        Assert.True(ui.Window.ReducesMotion);
        using var slide = new Animation<float>(ui.Window, 0, s_duration, Easing.Linear, static (a, b, t) => Interpolate.Number(a, b, t)) { IsMotion = true };
        using var fade = new Animation<float>(ui.Window, 0, s_duration, Easing.Linear, static (a, b, t) => Interpolate.Number(a, b, t));
        var arrived = false;
        slide.Arrived += () => arrived = true;

        slide.Target = 100;
        fade.Target = 1;
        Assert.Equal(100, slide.Value.Value);
        Assert.False(slide.IsMoving);
        Assert.True(fade.IsMoving);
        Step(ui);
        Assert.Equal(1 / 6f, fade.Value.Value, 1e-4f);
        Assert.False(arrived);

        // Asking for less motion mid-way: what moves arrives on the next frame.
        ui.View.SetReducesMotion(false);
        Assert.False(ui.Window.ReducesMotion);
        slide.Target = 0;
        Step(ui);
        Assert.Equal(100 - (100 / 6f), slide.Value.Value, 1e-3f);
        ui.View.SetReducesMotion(true);
        Step(ui);
        Assert.Equal(0, slide.Value.Value);
        Assert.False(slide.IsMoving);
        Assert.True(arrived);
        ui.Session.Settle();
        Assert.Equal(1, fade.Value.Value);
    }

    [Fact]
    public void Animate_marks_what_moves_as_motion_and_follows_the_users_setting()
    {
        var open = new Signal<bool>(false);
        Computed<float> offset = null!;
        Computed<float> opacity = null!;
        using var ui = new UIHarness(Window("Motion", content: () =>
        {
            offset = Animate(() => open.Value ? 200 : 0, s_duration, motion: true);
            opacity = Animate(() => open.Value ? 1 : 0, s_duration);
            Box(width: 20, height: 20, opacity: opacity);
        }), new HeadlessOptions { ReducesMotion = true });
        ui.Frames();
        open.Value = true;
        Assert.Equal(200, offset.Value);
        Assert.Equal(0, opacity.Value);
        ui.Session.Settle();
        Assert.Equal(1, opacity.Value);
    }

    [Fact]
    public void A_spring_settles_on_its_target_exactly_and_stops_asking_for_frames()
    {
        foreach (var spring in new[] { Spring.Smooth, Spring.Snappy, Spring.Bouncy, new Spring(TimeSpan.FromSeconds(0.3), -0.5f) })
        {
            using var ui = new UIHarness(new Box(), new Size(40, 40));
            ui.Frames();
            using var animation = new Animation<float>(ui.Window, 0, spring, static v => AnimationVector.FromNumber(v), static v => AnimationVector.ToNumber(v), "a spring");
            var arrivals = 0;
            var highest = 0f;
            var previous = 0f;
            var rising = true;
            var turns = 0;
            animation.Arrived += () => arrivals++;
            animation.ValueChanged += value =>
            {
                highest = MathF.Max(highest, value);
                if (rising && value < previous) turns++;
                rising = value >= previous;
                previous = value;
            };

            animation.Target = 100;
            var frames = 0;
            while (animation.IsMoving && frames++ < 600) Step(ui);
            Assert.False(animation.IsMoving, $"{spring} came to rest");
            Assert.Equal(100, animation.Value.Value);
            Assert.Equal(1, arrivals);
            ui.Frames();
            Assert.False(ui.View.IsFrameRequested);
            // It takes about its duration: no bounce is close by then, and rests within a few times it.
            Assert.InRange(frames / 60.0, spring.Duration.TotalSeconds * 0.5, spring.Duration.TotalSeconds * (spring.Bounce < 0 ? 8 : 4));
            if (spring.Bounce > 0)
            {
                Assert.True(highest > 100.5f, $"{spring} went past its target: at most {highest}");
            }
            else
            {
                Assert.True(highest <= 100, $"{spring} didn't go past its target: at most {highest}");
                Assert.Equal(0, turns);
            }
        }
    }

    [Fact]
    public void A_spring_sent_elsewhere_on_the_way_keeps_its_speed_and_a_timed_animation_starts_again()
    {
        using var ui = new UIHarness(new Box(), new Size(40, 40));
        ui.Frames();
        using var spring = new Animation<float>(ui.Window, 0, Spring.Smooth, static v => AnimationVector.FromNumber(v), static v => AnimationVector.ToNumber(v));
        spring.Target = 100;
        for (var i = 0; i < 6; i++) Step(ui);
        var before = spring.Value.Value;
        Step(ui);
        var speed = spring.Value.Value - before;
        Assert.True(speed > 0);

        // Sent back the other way: on the next frame it still goes on the way it went, slowing, then turns.
        spring.Target = 0;
        var shown = spring.Value.Value;
        Step(ui);
        Assert.True(spring.Value.Value > shown, $"it kept going: {shown} then {spring.Value.Value}");
        Assert.True(spring.Value.Value - shown < speed);
        var frames = 0;
        while (spring.IsMoving && frames++ < 600) Step(ui);
        Assert.Equal(0, spring.Value.Value);
    }

    [Fact]
    public void A_springs_timing_is_its_spring_and_a_timed_ones_its_duration()
    {
        using var ui = new UIHarness(new Box(), new Size(40, 40));
        ui.Frames();
        using var spring = new Animation<Color>(ui.Window, s_red, Spring.Snappy, static c => AnimationVector.FromColor(c), static v => AnimationVector.ToColor(v));
        Assert.Same(Spring.Snappy, spring.Spring);
        Assert.Equal(Spring.Snappy.Duration, spring.Duration);
        Assert.Throws<InvalidOperationException>(() => spring.Duration = TimeSpan.FromSeconds(1));
        Assert.Throws<InvalidOperationException>(() => spring.Easing = Easing.Linear);
        spring.Spring = Spring.Bouncy;
        Assert.Same(Spring.Bouncy, spring.Spring);
        Assert.Throws<ArgumentNullException>(() => spring.Spring = null);

        using var timed = new Animation<float>(ui.Window, 0, s_duration, Easing.Linear, static (a, b, t) => Interpolate.Number(a, b, t));
        Assert.Null(timed.Spring);
        Assert.Throws<InvalidOperationException>(() => timed.Spring = Spring.Smooth);

        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(TimeSpan.FromSeconds(1), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(TimeSpan.FromSeconds(1), -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(TimeSpan.FromSeconds(1), float.NaN));

        // A color carried by a spring keeps in range while it bounces, and comes to the target.
        spring.Target = Colors.Blue;
        var frames = 0;
        while (spring.IsMoving && frames++ < 600)
        {
            Step(ui);
            var c = spring.Value.Value;
            Assert.InRange(c.R, 0, 1);
            Assert.InRange(c.B, 0, 1);
        }
        Assert.Equal(Colors.Blue, spring.Value.Value);
    }

    [Fact]
    public void A_spring_moves_the_same_at_any_frame_rate()
    {
        var spring = Spring.Bouncy;
        // Its standing at a moment is worked out from where it started, not stepped: the same at 0.1 s whether reached
        // in six frames or in twelve.
        var at = spring.At(0.1f);
        Assert.Equal(1, spring.At(0).Displaced, 1e-6f);
        Assert.Equal(0, spring.At(0).Pushed, 1e-6f);
        Assert.Equal(1, spring.At(0).PushedSpeed, 1e-6f);
        Assert.True(at.Displaced is > 0 and < 1);
        foreach (var each in new[] { Spring.Smooth, Spring.Snappy, Spring.Bouncy, new Spring(TimeSpan.FromSeconds(0.4), -0.5f) })
        {
            // The speed is the change of the standing over time.
            const float Step = 1e-3f;
            for (var t = 0.05f; t < 1; t += 0.15f)
            {
                var slope = (each.At(t + Step).Displaced - each.At(t - Step).Displaced) / (2 * Step);
                Assert.Equal(slope, each.At(t).DisplacedSpeed, MathF.Max(0.02f, MathF.Abs(slope) * 0.01f));
                var pushedSlope = (each.At(t + Step).Pushed - each.At(t - Step).Pushed) / (2 * Step);
                Assert.Equal(pushedSlope, each.At(t).PushedSpeed, MathF.Max(0.02f, MathF.Abs(pushedSlope) * 0.01f));
            }
        }
    }

    [Fact]
    public void A_spring_moving_allocates_nothing_per_frame()
    {
        var open = new Signal<bool>(false);
        using var ui = new UIHarness(Window("Spring", content: () =>
            Box(width: 20, height: 20, opacity: Animate(() => open.Value ? 1 : 0, Spring.Bouncy))), checkFrames: false);
        ui.Frames();
        open.Value = true;
        for (var i = 0; i < 4; i++) Step(ui);
        void Frames()
        {
            for (var i = 0; i < 2; i++) Step(ui);
        }
        Frames();
        Allocations.SkipUnlessOptimized();
        open.Value = false;
        Assert.Equal(0, Allocations.Measure(Frames));
    }

    private static void Step(UIHarness ui)
    {
        ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
        ui.Platform.RenderFrames();
    }

    [Fact]
    public void Moving_allocates_nothing_per_frame()
    {
        using var fade = new Fade(Easing.Ease, checkFrames: false);
        fade.Shown.Value = false;
        for (var i = 0; i < 40; i++) fade.Step();
        fade.Shown.Value = true;
        void Frames()
        {
            for (var i = 0; i < 2; i++) fade.Step();
        }
        Frames();
        Allocations.SkipUnlessOptimized();
        fade.Shown.Value = false;
        Assert.Equal(0, Allocations.Measure(Frames));
    }
}

/// <summary>The easing curves: CSS's, solved as browsers solve them, exactly at both ends.</summary>
public class EasingTests
{
    [Fact]
    public void Curves_start_at_zero_end_at_one_and_follow_their_control_points()
    {
        foreach (var easing in new[] { Easing.Linear, Easing.Ease, Easing.EaseIn, Easing.EaseOut, Easing.EaseInOut })
        {
            Assert.Equal(0, easing.Apply(0));
            Assert.Equal(1, easing.Apply(1));
            Assert.Equal(0, easing.Apply(-1));
            Assert.Equal(1, easing.Apply(2));
            Assert.Equal(0, easing.Apply(float.NaN));
        }
        Assert.Equal(0.3f, Easing.Linear.Apply(0.3f));
        // CSS's ease at half the time (as browsers compute it), and ease-in-out symmetric about the middle.
        Assert.Equal(0.8024034f, Easing.Ease.Apply(0.5f), 1e-5f);
        Assert.Equal(0.5f, Easing.EaseInOut.Apply(0.5f), 1e-5f);
        Assert.Equal(1 - Easing.EaseIn.Apply(0.25f), Easing.EaseOut.Apply(0.75f), 1e-5f);
    }

    [Fact]
    public void A_cubic_curve_raised_from_a_quadratic_one_gives_the_quadratic()
    {
        // The quadratic ease-out 2x - x² is the cubic curve through (1/3, 2/3) and (2/3, 1).
        var easing = Easing.CubicBezier(1 / 3f, 2 / 3f, 2 / 3f, 1);
        for (var x = 0.05f; x < 1; x += 0.05f) Assert.Equal((2 * x) - (x * x), easing.Apply(x), 1e-6f);
    }

    [Fact]
    public void Control_points_must_keep_the_curve_a_function_of_time()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Easing.CubicBezier(-0.1f, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Easing.CubicBezier(0, 0, 1.1f, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Easing.CubicBezier(0, float.NaN, 1, 1));
        // An overshoot goes past the target and back.
        var back = Easing.CubicBezier(0.3f, 1.6f, 0.7f, 1);
        Assert.True(back.Apply(0.7f) > 1);
        Assert.Equal(1, back.Apply(1));
        Assert.Equal("cubic-bezier(0.3, 1.6, 0.7, 1)", back.ToString());
        Assert.Equal("linear", default(Easing).ToString());
        Assert.Equal(Easing.Linear, default);
        Assert.NotEqual(Easing.Ease, Easing.EaseIn);
    }

    [Fact]
    public void Colors_mix_with_premultiplied_alpha()
    {
        Assert.Equal(new Color(0.5f, 0, 0.5f, 1), Interpolate.Color(new Color(1, 0, 0), new Color(0, 0, 1), 0.5f));
        // From transparent, the color keeps its own channels while its alpha rises.
        var mixed = Interpolate.Color(new Color(0, 0, 0, 0), new Color(0.2f, 0.4f, 0.6f, 1), 0.25f);
        Assert.Equal(0.2f, mixed.R, 1e-5f);
        Assert.Equal(0.4f, mixed.G, 1e-5f);
        Assert.Equal(0.6f, mixed.B, 1e-5f);
        Assert.Equal(0.25f, mixed.A, 1e-5f);
        Assert.Equal(new Color(0, 0, 0, 0), Interpolate.Color(new Color(0, 0, 0, 0), new Color(1, 1, 1, 0), 0.5f));
        // An overshoot keeps channels in range.
        Assert.Equal(new Color(1, 0, 0, 1), Interpolate.Color(new Color(0, 1, 0, 1), new Color(1, 0, 0), 1.5f));
    }
}
