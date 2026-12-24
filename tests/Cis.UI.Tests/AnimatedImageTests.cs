using System.Buffers.Binary;
using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// An image playing an animated picture: when its frames change, that it plays only where it is seen, rests for a user
/// who asks for less motion, ends as its file says, and that playing asks for no frame in between and allocates nothing.
/// </summary>
public class AnimatedImageTests
{
    private static readonly TimeSpan s_frame = TimeSpan.FromMilliseconds(100);

    private static readonly Color[] s_colors = [Color.FromRgb(255, 0, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 0, 255)];

    /// <summary>
    /// A GIF filling each of <paramref name="frames"/> frames of 8 × 8 pixels with one color (red, green, blue, over and
    /// over) for 100 ms, played <paramref name="plays"/> times (0 for ever); the frame at <paramref name="damaged"/> has
    /// a code there is none of.
    /// </summary>
    private static AnimatedBitmap Animation(int frames = 3, int plays = 0, int damaged = -1)
    {
        var gif = new List<byte>();
        gif.AddRange("GIF89a"u8);
        gif.AddRange([8, 0, 8, 0, 0x81, 0, 0]);
        gif.AddRange([255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255]);
        if (plays != 1)
        {
            gif.AddRange([0x21, 0xFF, 11]);
            gif.AddRange("NETSCAPE2.0"u8);
            var repeats = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(repeats, (ushort)Math.Max(0, plays - 1));
            gif.AddRange([3, 1, repeats[0], repeats[1], 0]);
        }
        for (var i = 0; i < frames; i++)
        {
            gif.AddRange([0x21, 0xF9, 4, 0, 10, 0, 0, 0]);
            gif.AddRange([0x2C, 0, 0, 0, 0, 8, 0, 8, 0, 0, 2]);
            // Codes of three bits: 4 clears the dictionary, so that every pixel's code is its color; 5 ends.
            var data = new List<byte>();
            int bits = 0, count = 0;
            for (var pixel = 0; pixel < 64; pixel++)
            {
                Add(4);
                Add(i % 3);
                if (i == damaged) Add(7);
            }
            Add(5);
            if (count > 0) data.Add((byte)bits);
            gif.Add((byte)data.Count);
            gif.AddRange(data);
            gif.Add(0);

            void Add(int code)
            {
                bits |= code << count;
                count += 3;
                if (count < 8) return;
                data.Add((byte)bits);
                bits >>= 8;
                count -= 8;
            }
        }
        gif.Add(0x3B);
        return AnimatedBitmap.Decode([.. gif]);
    }

    private static Color PixelAt(UIHarness ui, int x, int y)
    {
        var i = ((y * ui.View.PixelWidth) + x) * 4;
        var p = ui.View.Pixels;
        return Color.FromRgba(p[i + 2], p[i + 1], p[i], p[i + 3]);
    }

    /// <summary>Moves the clock on and waits for the frame <paramref name="index"/>, which another thread decodes.</summary>
    private static void Advance(UIHarness ui, Image image, TimeSpan by, int index)
    {
        ui.Platform.AdvanceTime(by);
        ui.Platform.RunUntil(() => image.FrameIndex == index, frames: true);
        ui.Frames();
    }

    /// <summary>Moves the clock on, and gives a frame that shouldn't come the time to.</summary>
    private static void AdvanceUnmoved(UIHarness ui, Image image, TimeSpan by)
    {
        var index = image.FrameIndex;
        ui.Platform.AdvanceTime(by);
        ui.Frames();
        Thread.Sleep(20);
        ui.Frames();
        Assert.Equal(index, image.FrameIndex);
    }

    [Fact]
    public void An_animated_picture_shows_each_frame_for_its_time_and_asks_for_no_frame_in_between()
    {
        var image = new Image { Source = Animation(), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(image, new Size(40, 40));
        ui.Frames();
        Assert.Equal(new Size(8, 8), image.Bounds.Size);
        for (var i = 0; i < 7; i++)
        {
            Assert.Equal(i % 3, image.FrameIndex);
            Assert.Equal(s_colors[i % 3], PixelAt(ui, 3, 3));
            Assert.True(ui.Window.IsSettled);
            Assert.False(ui.Window.IsFrameRequested);
            // Short of the time, nothing: not even a frame of the window.
            ui.Platform.AdvanceTime(s_frame - TimeSpan.FromMilliseconds(1));
            Assert.Equal(0, ui.Platform.RenderFrames());
            Advance(ui, image, TimeSpan.FromMilliseconds(1), (i + 1) % 3);
            Assert.Equal(new Rect(0, 0, 8, 8), ui.View.LastDamage);
        }
    }

    [Fact]
    public void It_plays_as_often_as_its_file_says_and_rests_on_the_last_frame_until_played_again()
    {
        var playback = new Signal<ImagePlayback>(ImagePlayback.Automatic);
        Image? image = null;
        using var ui = new UIHarness(Window("Test", size: new Size(40, 40), content: () => image = Image(Animation(frames: 2, plays: 2), playback: playback)));
        ui.Frames();
        foreach (var index in new[] { 1, 0, 1 }) Advance(ui, image!, s_frame, index);
        Assert.False(image!.MovesAtTimes);
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(5));
        Assert.Null(ui.View.FrameDueAt);

        playback.Value = ImagePlayback.Paused;
        ui.Frames();
        Assert.Equal(1, image.FrameIndex);
        playback.Value = ImagePlayback.Playing;
        ui.Frames();
        Assert.Equal(0, image.FrameIndex);
        Advance(ui, image, s_frame, 1);
    }

    [Fact]
    public void Paused_it_stays_at_its_frame_which_shows_its_whole_time_again_when_it_plays_on()
    {
        var image = new Image { Source = Animation() };
        using var ui = new UIHarness(image, new Size(40, 40));
        ui.Frames();
        Advance(ui, image, s_frame, 1);
        ui.Platform.AdvanceTime(s_frame / 2);
        image.Playback = ImagePlayback.Paused;
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(1));
        image.Playback = ImagePlayback.Playing;
        ui.Frames();
        AdvanceUnmoved(ui, image, s_frame * 0.9);
        Advance(ui, image, s_frame * 0.1, 2);
    }

    [Fact]
    public void A_user_who_asks_for_less_motion_sees_the_first_frame_unless_the_app_plays_it_all_the_same()
    {
        var image = new Image { Source = Animation() };
        using var ui = new UIHarness(image, new Size(40, 40), new HeadlessOptions { ReducesMotion = true });
        ui.Frames();
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(1));
        Assert.Equal(0, image.FrameIndex);

        image.Playback = ImagePlayback.Playing;
        ui.Frames();
        Advance(ui, image, s_frame, 1);
        image.Playback = ImagePlayback.Automatic;
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(1));

        // Asking for motion again plays it on, from where it stopped.
        ui.View.SetReducesMotion(false);
        ui.Frames();
        Advance(ui, image, s_frame, 2);
        ui.View.SetReducesMotion(true);
        ui.Frames();
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Scrolled_away_or_hidden_it_waits_and_plays_on_once_it_is_seen_again()
    {
        var image = new Image { Source = Animation(), Height = 40 };
        var scroller = new ScrollView { Content = new StackPanel { image, new TestBox(40, 400) } };
        using var ui = new UIHarness(scroller, new Size(60, 60), new HeadlessOptions { ScrollBarStyle = ScrollBarStyle.Always });
        ui.Frames();
        Advance(ui, image, s_frame, 1);

        scroller.Offset = new Point(0, 200);
        ui.Frames();
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(3));
        Assert.Null(ui.View.FrameDueAt);

        // Seen again it moves at once, one frame on, and keeps time from there.
        scroller.Offset = default;
        ui.Frames();
        ui.Platform.RunUntil(() => image.FrameIndex == 2, frames: true);
        AdvanceUnmoved(ui, image, s_frame * 0.9);
        Advance(ui, image, s_frame * 0.1, 0);

        image.IsVisible = false;
        ui.Frames();
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void A_damaged_frame_ends_it_at_the_one_before()
    {
        var image = new Image { Source = Animation(frames: 4, damaged: 2) };
        using var ui = new UIHarness(image, new Size(40, 40));
        ui.Frames();
        Advance(ui, image, s_frame, 1);
        ui.Platform.AdvanceTime(s_frame);
        ui.Platform.RunUntil(() => !image.MovesAtTimes, frames: true);
        Assert.Equal(1, image.FrameIndex);
        AdvanceUnmoved(ui, image, TimeSpan.FromSeconds(1));
        Assert.Equal(s_colors[1], PixelAt(ui, 20, 20));
    }

    [Fact]
    public void Another_picture_takes_its_place_and_one_that_joins_another_window_starts_over()
    {
        var source = new Signal<DrawableImage?>(Animation());
        Image? image = null;
        using var ui = new UIHarness(Window("Test", size: new Size(40, 40), content: () => image = Image(source)));
        ui.Frames();
        Advance(ui, image!, s_frame, 1);
        source.Value = new Bitmap(1, 1, [255, 255, 255, 255]);
        ui.Frames();
        Assert.False(image!.MovesAtTimes);
        Assert.Equal(Colors.White, PixelAt(ui, 20, 20));
        source.Value = Animation();
        ui.Frames();
        Assert.Equal(0, image.FrameIndex);
        Advance(ui, image, s_frame, 1);

        ui.Window.Content = null;
        ui.Frames();
        using var other = new UIHarness(image, new Size(40, 40));
        other.Frames();
        Assert.Equal(s_colors[0], PixelAt(other, 20, 20));
        Advance(other, image, s_frame, 1);
    }

    [Fact]
    public void Playing_allocates_nothing_on_the_ui_thread()
    {
        var image = new Image { Source = Animation() };
        using var ui = new UIHarness(image, new Size(40, 40), checkFrames: false);
        ui.Frames();
        void Frame()
        {
            var next = (image.FrameIndex + 1) % 3;
            ui.Platform.AdvanceTime(s_frame);
            while (image.FrameIndex != next)
            {
                ui.Platform.RenderFrames();
                Thread.SpinWait(50);
            }
        }
        for (var i = 0; i < 300; i++) Frame();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 10; i++) Frame();
        }));
    }
}
