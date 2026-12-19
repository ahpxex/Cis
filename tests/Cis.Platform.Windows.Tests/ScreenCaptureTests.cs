using Cis.Testing;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// What a capture makes of the system's frames, without capturing anything: frames written into images of another size,
/// the rate a recording holds, and the size of an image asked for. The captures themselves run in the window tests.
/// </summary>
public class ScreenCaptureTests
{
    [Fact]
    public unsafe void A_frame_of_the_same_size_is_written_as_rgba_row_by_row_across_its_stride()
    {
        // 2×2 BGRA in rows of 12 bytes: the 4 after each row's pixels are padding, never read.
        byte[] bgra =
        [
            1, 2, 3, 255, 4, 5, 6, 255, 9, 9, 9, 9,
            7, 8, 9, 255, 10, 11, 12, 128, 9, 9, 9, 9,
        ];
        var output = new byte[16];
        fixed (byte* pixels = bgra)
        {
            new WgcFrame((nint)pixels, 12, 2, 2, 0, 1).WriteFitted(output, 2, 2);
        }
        Assert.Equal([3, 2, 1, 255, 6, 5, 4, 255, 9, 8, 7, 255, 12, 11, 10, 128], output);
    }

    [Fact]
    public unsafe void A_frame_smaller_than_the_image_is_centered_and_the_rest_cleared()
    {
        byte[] bgra = [10, 20, 30, 255, 40, 50, 60, 255];
        var output = new byte[4 * 3 * 4];
        Array.Fill(output, (byte)77);
        fixed (byte* pixels = bgra)
        {
            new WgcFrame((nint)pixels, 8, 2, 1, 0, 1).WriteFitted(output, 4, 3);
        }
        var expected = new byte[4 * 3 * 4];
        // Row 1 of 3, columns 1 and 2 of 4.
        new byte[] { 30, 20, 10, 255, 60, 50, 40, 255 }.CopyTo(expected, ((1 * 4) + 1) * 4);
        Assert.Equal(expected, output);
    }

    [Fact]
    public unsafe void A_frame_larger_than_the_image_shrinks_to_fit_by_averaging_its_proportions_kept()
    {
        // 4×2: the left half red, the right half blue (BGRA), shrunk into 4×4 as 2×1 in the middle rows.
        var bgra = new byte[4 * 2 * 4];
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var i = ((y * 4) + x) * 4;
                (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = x < 2 ? ((byte)0, (byte)0, (byte)200, (byte)255) : ((byte)100, (byte)0, (byte)0, (byte)255);
            }
        }
        var output = new byte[2 * 8 * 4];
        fixed (byte* pixels = bgra)
        {
            new WgcFrame((nint)pixels, 16, 4, 2, 0, 1).WriteFitted(output, 2, 8);
        }
        // 2 wide: one pixel of each half, the 2×2 → 2×1 rows centered in 8 rows (row 3 of 8, as (8 - 1) / 2 = 3).
        var expected = new byte[2 * 8 * 4];
        new byte[] { 200, 0, 0, 255, 0, 0, 100, 255 }.CopyTo(expected, 3 * 2 * 4);
        Assert.Equal(expected, output);
    }

    [Fact]
    public unsafe void Writing_a_frame_into_an_image_of_another_size_allocates_nothing()
    {
        var bgra = new byte[64 * 48 * 4];
        var output = new byte[32 * 32 * 4];
        fixed (byte* pixels = bgra)
        {
            var frame = new WgcFrame((nint)pixels, 64 * 4, 64, 48, 0, 1);
            Assert.Equal(0, Allocations.Measure(() => frame.WriteFitted(output, 32, 32)));
        }
    }

    [Fact]
    public void A_wrong_size_of_image_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new WgcFrame(1, 4, 1, 1, 0, 1).WriteFitted(new byte[8], 1, 1));
    }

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

    [Fact]
    public void An_image_is_the_sources_size_or_shrunk_to_the_largest_asked()
    {
        Assert.Equal((1920, 1080), WinCaptureSources.FitWithin(1920, 1080, new CaptureOptions()));
        Assert.Equal((960, 540), WinCaptureSources.FitWithin(1920, 1080, new CaptureOptions { MaxWidth = 960 }));
        Assert.Equal((800, 450), WinCaptureSources.FitWithin(1920, 1080, new CaptureOptions { MaxWidth = 960, MaxHeight = 450 }));
        Assert.Equal((300, 200), WinCaptureSources.FitWithin(300, 200, new CaptureOptions { MaxWidth = 1000 }));
    }

    [Fact]
    public void A_source_is_known_by_its_handle_in_decimal()
    {
        Assert.Equal(131_078, WinCaptureSources.HandleOf(new CaptureWindow("131078", default, 1, "", "", "", 1, IsOwn: false)));
        Assert.Null(WinCaptureSources.HandleOf(new CaptureWindow("0", default, 1, "", "", "", 1, IsOwn: false)));
        Assert.Null(WinCaptureSources.HandleOf(new CaptureWindow("-5", default, 1, "", "", "", 1, IsOwn: false)));
        Assert.Null(WinCaptureSources.HandleOf(new CaptureDisplay("main", default, 1, "", IsMain: true)));
        Assert.False(WinCaptureSources.Exists(new CaptureWindow("1", default, 1, "", "", "", 1, IsOwn: false)));
    }
}
