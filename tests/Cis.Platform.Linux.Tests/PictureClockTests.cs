using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>When a stream's pictures were taken, whatever their stamps count from (<see cref="PictureClock"/>).</summary>
public class PictureClockTests
{
    private const long Millisecond = TimeSpan.TicksPerMillisecond;
    // The computer has been on for a day; the stream's stamps count from its own start.
    private const long Now = TimeSpan.TicksPerDay;

    [Fact]
    public void Pictures_are_as_far_apart_as_their_stamps_say_however_they_arrive()
    {
        var clock = new PictureClock();
        Assert.Equal(Now, clock.TimeOf(Stamp(3000), Now));
        Assert.Equal(Now + (33 * Millisecond), clock.TimeOf(Stamp(3033), Now + (60 * Millisecond)));
        Assert.Equal(Now + (66 * Millisecond), clock.TimeOf(Stamp(3066), Now + (70 * Millisecond)));
    }

    [Fact]
    public void A_recording_goes_on_after_a_picture_without_a_stamp()
    {
        var clock = new PictureClock();
        var pacer = new FramePacer(10);
        Assert.True(pacer.Take(clock.TimeOf(GStreamer.ClockTimeNone, Now)));
        Assert.True(pacer.Take(clock.TimeOf(Stamp(3000), Now + (100 * Millisecond))));
        Assert.False(pacer.Take(clock.TimeOf(Stamp(3033), Now + (133 * Millisecond))));
        Assert.True(pacer.Take(clock.TimeOf(GStreamer.ClockTimeNone, Now + (200 * Millisecond))));
        Assert.True(pacer.Take(clock.TimeOf(Stamp(3200), Now + (300 * Millisecond))));
    }

    [Fact]
    public void A_source_that_begins_again_is_placed_by_its_arrival_and_time_never_goes_back()
    {
        var clock = new PictureClock();
        // A first picture nobody filled, stamped 0, and the source's own after it.
        Assert.Equal(Now, clock.TimeOf(0, Now));
        Assert.Equal(Now + (40 * Millisecond), clock.TimeOf(Stamp(3000), Now + (40 * Millisecond)));
        // It begins again.
        Assert.Equal(Now + (80 * Millisecond), clock.TimeOf(Stamp(5), Now + (80 * Millisecond)));
        // An older stamp than the last.
        Assert.Equal(Now + (80 * Millisecond), clock.TimeOf(Stamp(1), Now + (90 * Millisecond)));
    }

    private static ulong Stamp(long milliseconds) => (ulong)milliseconds * 1_000_000;
}
