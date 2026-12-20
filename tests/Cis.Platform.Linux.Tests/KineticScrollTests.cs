using System.Numerics;

namespace Cis.Platform.Linux.Tests;

/// <summary>A touchpad scroll's momentum after the fingers lift: the speed it starts at and how it slows (<see cref="ScrollVelocity"/>, <see cref="KineticScroll"/>).</summary>
public sealed class KineticScrollTests
{
    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>Fingers moving <paramref name="step"/> every <paramref name="interval"/> ms, <paramref name="count"/> times from time zero.</summary>
    private static ScrollVelocity Moving(Vector2 step, double interval, int count)
    {
        var velocity = new ScrollVelocity();
        for (var i = 0; i < count; i++) velocity.Add(Ms(i * interval), step);
        return velocity;
    }

    [Fact]
    public void Fingers_lifted_while_moving_throw_at_the_speed_they_moved()
    {
        var velocity = Moving(new Vector2(-5, 20), 10, 12);
        var thrown = velocity.Release(Ms(115));
        Assert.Equal(2000, thrown.Y, 0.5f);
        Assert.Equal(-500, thrown.X, 0.5f);
    }

    [Fact]
    public void Only_the_last_tenth_of_a_second_counts()
    {
        var velocity = new ScrollVelocity();
        // Fast at first, then slower for longer than the window.
        for (var i = 0; i < 10; i++) velocity.Add(Ms(i * 10), new Vector2(0, 100));
        for (var i = 10; i < 30; i++) velocity.Add(Ms(i * 10), new Vector2(0, 10));
        Assert.Equal(1000, velocity.Release(Ms(295)).Y, 0.5f);
    }

    [Fact]
    public void Fingers_that_rested_before_lifting_throw_nothing()
    {
        var velocity = Moving(new Vector2(0, 20), 10, 12);
        Assert.Equal(Vector2.Zero, velocity.Release(Ms(110 + ScrollVelocity.RestTime.TotalMilliseconds + 1)));
    }

    [Fact]
    public void A_slow_placed_scroll_throws_nothing_and_a_flick_is_held_to_the_fastest()
    {
        Assert.Equal(Vector2.Zero, Moving(new Vector2(0, 1), 10, 12).Release(Ms(115)));
        var flick = Moving(new Vector2(0, 500), 10, 12).Release(Ms(115));
        Assert.Equal(ScrollVelocity.MaximumSpeed, flick.Length(), 0.5f);
        Assert.True(flick.Y > 0);
    }

    [Fact]
    public void Too_little_motion_to_time_throws_nothing_and_is_forgotten_once_released()
    {
        var velocity = new ScrollVelocity();
        velocity.Add(Ms(0), new Vector2(0, 50));
        Assert.Equal(Vector2.Zero, velocity.Release(Ms(1)));
        // Several at the same moment: no time to divide by.
        velocity.Add(Ms(10), new Vector2(0, 50));
        velocity.Add(Ms(10), new Vector2(0, 50));
        Assert.Equal(Vector2.Zero, velocity.Release(Ms(11)));
        // Released, the motion is gone: a lone sample after it throws nothing.
        var thrown = Moving(new Vector2(0, 20), 10, 12);
        Assert.NotEqual(Vector2.Zero, thrown.Release(Ms(115)));
        thrown.Add(Ms(200), new Vector2(0, 20));
        Assert.Equal(Vector2.Zero, thrown.Release(Ms(201)));
    }

    [Fact]
    public void The_samples_wrap_around_without_losing_the_latest()
    {
        var velocity = Moving(new Vector2(0, 30), 10, 100);
        Assert.Equal(3000, velocity.Release(Ms(995)).Y, 0.5f);
    }

    /// <summary>Steps <paramref name="momentum"/> every <paramref name="interval"/> seconds until it ends: the distance covered and how long it took.</summary>
    private static (Vector2 Covered, double Seconds) Run(KineticScroll momentum, double interval)
    {
        var covered = Vector2.Zero;
        for (var step = 1; step < 100_000; step++)
        {
            covered += momentum.Step(TimeSpan.FromSeconds(step * interval), out var ended);
            if (ended) return (covered, step * interval);
        }
        throw new InvalidOperationException("The momentum never ended.");
    }

    [Fact]
    public void Momentum_coasts_as_far_as_its_friction_allows_and_stops()
    {
        var momentum = new KineticScroll();
        momentum.Start(new Vector2(0, 2000), TimeSpan.Zero);
        Assert.True(momentum.IsActive);
        var (covered, seconds) = Run(momentum, 1.0 / 60);
        Assert.False(momentum.IsActive);
        // v₀·τ, short of the tail below the stopping speed.
        Assert.InRange(covered.Y, 2000 * KineticScroll.TimeConstant * 0.98, 2000 * KineticScroll.TimeConstant);
        Assert.Equal(0, covered.X);
        // From 2000 to 20 a second takes τ·ln(100), a little over a second.
        Assert.InRange(seconds, KineticScroll.TimeConstant * Math.Log(100), KineticScroll.TimeConstant * Math.Log(100) + 1.0 / 60);
    }

    [Fact]
    public void Momentum_moves_by_time_not_by_how_often_it_is_stepped()
    {
        var slow = new KineticScroll();
        var fast = new KineticScroll();
        slow.Start(new Vector2(300, -1500), TimeSpan.Zero);
        fast.Start(new Vector2(300, -1500), TimeSpan.Zero);
        var slowCovered = Vector2.Zero;
        var fastCovered = Vector2.Zero;
        for (var frame = 1; frame <= 18; frame++)
        {
            slowCovered += slow.Step(TimeSpan.FromSeconds(frame / 60.0), out _);
            fastCovered += fast.Step(TimeSpan.FromSeconds((2 * frame - 1) / 120.0), out _);
            fastCovered += fast.Step(TimeSpan.FromSeconds(2 * frame / 120.0), out _);
            Assert.Equal(slowCovered.X, fastCovered.X, 0.01f);
            Assert.Equal(slowCovered.Y, fastCovered.Y, 0.01f);
        }
    }

    [Fact]
    public void Momentum_too_slow_to_move_never_starts_and_a_stopped_one_moves_no_more()
    {
        var momentum = new KineticScroll();
        momentum.Start(new Vector2(0, KineticScroll.StopSpeed / 2), TimeSpan.Zero);
        Assert.False(momentum.IsActive);
        Assert.Equal(Vector2.Zero, momentum.Step(TimeSpan.FromSeconds(0.1), out var ended));
        Assert.True(ended);

        momentum.Start(new Vector2(0, 1000), TimeSpan.Zero);
        Assert.NotEqual(Vector2.Zero, momentum.Step(TimeSpan.FromSeconds(0.016), out _));
        momentum.Stop();
        Assert.False(momentum.IsActive);
        Assert.Equal(Vector2.Zero, momentum.Step(TimeSpan.FromSeconds(0.032), out ended));
        Assert.True(ended);
    }
}
