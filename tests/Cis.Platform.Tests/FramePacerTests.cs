namespace Cis.Platform.Tests;

/// <summary>The rate a recording holds whatever the system sends (<see cref="FramePacer"/>), shared by the backends.</summary>
public class FramePacerTests
{
    [Fact]
    public void A_recording_takes_frames_at_its_rate_from_a_faster_display()
    {
        // At 30 a second from a display at 60 (frames 166 667 units apart, the interval 333 333): every other one.
        var pacer = new FramePacer(30);
        var taken = Enumerable.Range(0, 12).Where(n => pacer.Take(n * 166_667L)).ToArray();
        Assert.Equal([0, 2, 4, 6, 8, 10], taken);
    }

    [Fact]
    public void A_frame_a_little_early_for_the_display_jitter_is_still_taken_and_the_rate_holds()
    {
        var pacer = new FramePacer(10);
        Assert.True(pacer.Take(0));
        // 1 ms early of the 100 ms due: taken, and the next is due at 200 ms, not 199.
        Assert.True(pacer.Take(990_000));
        Assert.False(pacer.Take(1_960_000));
        Assert.True(pacer.Take(1_985_000));
    }

    [Fact]
    public void After_a_pause_the_next_frame_is_taken_at_once_and_the_ones_after_at_the_rate()
    {
        var pacer = new FramePacer(10);
        Assert.True(pacer.Take(0));
        // A still screen sent nothing for 5 s.
        Assert.True(pacer.Take(50_000_000));
        Assert.False(pacer.Take(50_500_000));
        Assert.True(pacer.Take(51_000_000));
    }
}
