using System.Runtime.Versioning;
using Cis.Graphics;
using Cis.Platform.Headless;

namespace Cis.UI.Tests;

/// <summary>
/// What a window draws and the damage it reports. Every frame here is also drawn in full by the harness, which fails
/// the test when the damaged redraw differs anywhere.
/// </summary>
public class RenderingTests
{
    private static Rect? Damage(UIHarness ui)
    {
        Assert.Equal(1, ui.Frames());
        return ui.View.LastDamage;
    }

    [Fact]
    public void The_first_frame_a_resize_and_a_new_theme_redraw_everything()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red), firstFrames: false);
        Assert.Equal(1, ui.Frames());
        Assert.Null(ui.View.LastDamage);
        ui.View.Resize(new Size(220, 150));
        Assert.Null(Damage(ui));
        ui.Window.Theme = Theme.Dark;
        Assert.Null(Damage(ui));
    }

    [Fact]
    public void An_idle_window_produces_no_frames_and_a_frame_with_nothing_changed_damages_nothing()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        ui.Frames();
        Assert.Equal(0, ui.Frames());
        ui.Window.RequestFrame();
        Assert.Equal(Rect.Empty, Damage(ui));
    }

    [Fact]
    public void A_change_damages_what_the_element_drew_before_and_draws_now_and_nothing_else()
    {
        var box = new TestBox(20, 10, Colors.Red) { Margin = new Thickness(30, 40, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var other = new TestBox(10, 10, Colors.Blue) { Margin = new Thickness(100, 100, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var root = new TestBox();
        root.AddChild(box);
        root.AddChild(other);
        using var ui = new UIHarness(root);
        ui.Frames();

        box.Fill = Colors.Green;
        Assert.Equal(new Rect(30, 40, 20, 10), Damage(ui));
        Assert.Equal(1, other.Renders);

        // Moving: where it was and where it is, without drawing it again.
        box.Margin = new Thickness(35, 40, 0, 0);
        Assert.Equal(new Rect(30, 40, 25, 10), Damage(ui));
        Assert.Equal(2, box.Renders);

        // Hiding: where it was.
        box.IsVisible = false;
        Assert.Equal(new Rect(35, 40, 20, 10), Damage(ui));
        box.IsVisible = true;
        Assert.Equal(new Rect(35, 40, 20, 10), Damage(ui));

        // Removing: where it was. What is drawn after it keeps its order relative to the rest, so isn't repainted.
        root.RemoveChild(box);
        Assert.Equal(new Rect(35, 40, 20, 10), Damage(ui));
        // Inserting it first, under its sibling: where it is.
        root.InsertChild(0, box);
        Assert.Equal(new Rect(35, 40, 20, 10), Damage(ui));
        // Moving it after its sibling, in the same spot: it draws over different things, so where it is.
        root.RemoveChild(box);
        root.AddChild(box);
        Assert.Equal(new Rect(35, 40, 20, 10), Damage(ui));
        Assert.Equal(1, other.Renders);
    }

    [Fact]
    public void An_element_moved_to_another_window_leaves_nothing_behind_in_either()
    {
        var box = new TestBox(30, 20, Colors.Red) { Margin = new Thickness(10), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var child = new TestBox(10, 10, Colors.Blue) { Margin = new Thickness(5), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        box.AddChild(child);
        var first = new TestBox();
        first.AddChild(box);
        using var ui = new UIHarness(first);
        var second = new TestBox();
        var other = new Window(second) { InitialSize = new Size(200, 150) };
        other.Open(ui.Platform, ui.Fonts);
        ui.Frames();

        for (var i = 0; i < 4; i++)
        {
            // Back and forth: the first window composes first, so half the time the one the element joins does.
            var (from, to, toWindow) = i % 2 == 0 ? (first, second, other) : (second, first, ui.Window);
            from.RemoveChild(box);
            to.AddChild(box);
            ui.Frames();
            Assert.Same(toWindow, box.Window);
        }
        Assert.Equal(0, ui.Frames());
    }

    private static readonly float[] s_snappingFontSizes = [9, 11, 14, 17];

    [Fact]
    public void Text_just_past_the_bottom_of_the_view_repaints_the_last_row_its_glyphs_snap_into_as_it_moves()
    {
        // Glyphs snap to whole device pixels, so text whose glyphs' bounds begin at or just past the view's bottom edge
        // can still put ink in its last row, which moving the text away must repaint (the harness compares every frame
        // with a full redraw). Swept over positions and sizes so some glyph lands that way whatever the font's metrics;
        // the first fuzz run that found it had " 274" at 14 points, 73.33 down a view 77.75 high at scale 1.5.
        var spacer = new TestBox(10, 0);
        var label = new Label(" 274");
        // The label is pushed past the view's bottom on purpose: the layout audit would report that.
        using var ui = new UIHarness(new StackPanel { spacer, label }, new Size(155.79291f, 77.7497f), auditLayout: false);
        ui.View.SetMetrics(ui.Window.Metrics with { Scale = 1.5f });
        foreach (var size in s_snappingFontSizes)
        {
            label.FontSize = size;
            for (var y = 56f; y < 78; y += 1 / 1.5f)
            {
                spacer.ContentSize = new Size(10, y);
                ui.Frames();
                spacer.ContentSize = new Size(10, 0);
                ui.Frames();
            }
        }
    }

    [Fact]
    public void Opacity_clipping_and_rounded_clips_damage_the_subtree_they_change()
    {
        // The child hangs past its parent's corner on purpose, for the parent's clip to cut.
        var child = new TestBox(40, 40, Colors.Blue) { Margin = new Thickness(-10, -10, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start, MayOverflow = true };
        var parent = new TestBox(30, 30, Colors.Red) { Margin = new Thickness(50, 50, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        parent.AddChild(child);
        var root = new TestBox();
        root.AddChild(parent);
        using var ui = new UIHarness(root);
        ui.Frames();

        parent.Opacity = 0.5f;
        Assert.Equal(new Rect(40, 40, 40, 40), Damage(ui));
        parent.ClipToBounds = true;
        Assert.Equal(new Rect(40, 40, 40, 40), Damage(ui));
        parent.CornerRadius = 8;
        Assert.Equal(new Rect(50, 50, 30, 30), Damage(ui));
        parent.Opacity = 0;
        Assert.Equal(new Rect(50, 50, 30, 30), Damage(ui));
        parent.Opacity = 1;
        Assert.Equal(new Rect(50, 50, 30, 30), Damage(ui));
    }

    [Fact]
    public void A_faded_group_that_starts_or_stops_needing_a_layer_is_drawn_anew_whole()
    {
        // One primitive is faded in place; a second overlapping it needs an offscreen layer, which rounds differently.
        var parent = new TestBox(40, 30, Colors.Red) { Opacity = 0.5f, Margin = new Thickness(10), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var child = new TestBox(10, 10, Colors.Blue) { Margin = new Thickness(5), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(parent);
        ui.Frames();
        parent.AddChild(child);
        Assert.Equal(new Rect(10, 10, 40, 30), Damage(ui));
        parent.RemoveChild(child);
        Assert.Equal(new Rect(10, 10, 40, 30), Damage(ui));
    }

    [Fact]
    public void Content_that_meets_a_clip_only_inside_a_device_pixel_still_damages_that_pixel()
    {
        // At scale 1.5 the clip's top edge, at 13, falls in the middle of device row 19; the child ends right there,
        // outside the clip, yet both antialiased edges reach into the row.
        var child = new TestBox(20, 7, Colors.Red) { Margin = new Thickness(5, -7, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var parent = new TestBox(40, 30) { Margin = new Thickness(10, 13, 0, 0), ClipToBounds = true, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        parent.AddChild(child);
        using var ui = new UIHarness(parent, options: new HeadlessOptions { Scale = 1.5f });
        ui.Frames();
        child.Fill = Colors.Blue;
        Assert.NotEqual(Rect.Empty, Damage(ui));
    }

    [Fact]
    public void Background_border_and_corner_radius_are_drawn_around_what_the_element_draws()
    {
        var box = new TestBox(20, 20) { Background = Colors.Red, BorderBrush = Colors.Black, BorderWidth = 2, CornerRadius = 4, Margin = new Thickness(10), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(box, new Size(40, 40));
        ui.Frames();
        Assert.Equal(Bgra(Colors.Red), At(ui, 20, 20));
        Assert.Equal(Bgra(Colors.Black), At(ui, 20, 10));
        Assert.Equal(Bgra(Colors.Black), At(ui, 11, 20));
        // The corner is cut away: the window's background shows.
        Assert.Equal(Bgra(Theme.Light.Background), At(ui, 10, 10));
    }

    [Fact]
    public void A_shadow_is_drawn_outside_the_bounds_only_with_their_corners_grown_by_the_spread()
    {
        var box = new TestBox(20, 20) { CornerRadius = 8, Shadow = new BoxShadow(Colors.Black, 0, 0, 0, 4), Margin = new Thickness(20), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(box, new Size(60, 60));
        ui.Frames();
        Assert.Equal(Bgra(Colors.Black), At(ui, 30, 17));
        Assert.Equal(Bgra(Colors.Black), At(ui, 41, 30));
        // Inside the bounds there is no shadow, as in CSS: with no background the window's shows.
        Assert.Equal(Bgra(Theme.Light.Background), At(ui, 30, 30));
        // The corners are rounded by the element's radius grown by the spread (12, centered at 28, 28).
        Assert.Equal(Bgra(Theme.Light.Background), At(ui, 16, 16));

        // Under a translucent background, what shows inside is that background over the window's, not the shadow.
        box.Background = Color.FromRgba(255, 0, 0, 128);
        ui.Frames();
        // Half red over the window's near-white; over the shadow's black it would be half as red.
        var tinted = At(ui, 30, 30);
        Assert.InRange(tinted.R, 245, 255);
        Assert.InRange(tinted.G, 115, 130);
    }

    [Fact]
    public void Setting_changing_and_removing_a_shadow_damages_its_extent_and_moving_damages_both()
    {
        var box = new TestBox(20, 10, Colors.Red) { Margin = new Thickness(30, 40, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var root = new TestBox();
        root.AddChild(box);
        using var ui = new UIHarness(root);
        ui.Frames();

        // Moved by (2, 3), grown by the spread and three standard deviations: 1 + 6.
        var shadow = new BoxShadow(Color.FromRgba(0, 0, 0, 120), 2, 3, 4, 1);
        box.Shadow = shadow;
        Assert.Equal(new Rect(25, 36, 34, 24), Damage(ui));
        box.Shadow = shadow with { OffsetX = -2 };
        Assert.Equal(new Rect(21, 36, 38, 24), Damage(ui));
        box.Margin = new Thickness(35, 40, 0, 0);
        Assert.Equal(new Rect(21, 36, 39, 24), Damage(ui));
        box.Shadow = null;
        Assert.Equal(new Rect(26, 36, 34, 24), Damage(ui));
        // An invisible shadow draws nothing: only the element itself is drawn again.
        box.Shadow = shadow with { Color = Colors.Transparent };
        Assert.Equal(new Rect(35, 40, 20, 10), Damage(ui));
    }

    [Fact]
    public void What_changes_under_a_shadow_alone_damages_only_itself_and_is_redrawn_with_the_shadow_over_it()
    {
        var under = new TestBox(10, 10, Colors.Blue) { Margin = new Thickness(52, 52, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var box = new TestBox(20, 20, Colors.Red) { Shadow = new BoxShadow(Color.FromRgba(0, 0, 0, 120), 4, 4, 10), Margin = new Thickness(30, 30, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var root = new TestBox();
        root.AddChild(under);
        root.AddChild(box);
        using var ui = new UIHarness(root);
        ui.Frames();
        under.Fill = Colors.Green;
        // The harness redraws the whole frame too and fails if the damaged redraw differs.
        Assert.Equal(new Rect(52, 52, 10, 10), Damage(ui));
        Assert.Equal(1, box.Renders);
    }

    [Fact]
    public void A_faded_element_draws_its_shadow_in_its_group_and_redraws_whole_as_the_shadow_comes_and_goes()
    {
        var box = new TestBox(20, 20) { Background = Colors.White, Opacity = 0.5f, Margin = new Thickness(20), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(box, new Size(60, 60));
        ui.Frames();
        // The background alone fades in place; with the shadow there are two primitives, faded through a layer.
        box.Shadow = new BoxShadow(Colors.Black, 0, 0, 0, 4);
        Assert.Equal(new Rect(16, 16, 28, 28), Damage(ui));
        var faded = At(ui, 30, 17);
        Assert.InRange(faded.R, 120, 135);
        box.Shadow = null;
        Assert.Equal(new Rect(16, 16, 28, 28), Damage(ui));
    }

    [Fact]
    public void Clipping_to_bounds_leaves_the_element_s_own_shadow_alone_while_an_ancestor_s_clip_cuts_it()
    {
        var box = new TestBox(20, 20) { ClipToBounds = true, Shadow = new BoxShadow(Colors.Black, 6, 0, 0), Margin = new Thickness(10, 10, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var parent = new TestBox(33, 40) { ClipToBounds = true, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        parent.AddChild(box);
        using var ui = new UIHarness(parent, new Size(60, 60));
        ui.Frames();
        Assert.Equal(Bgra(Colors.Black), At(ui, 32, 15));
        Assert.Equal(Bgra(Theme.Light.Background), At(ui, 34, 15));
    }

    [Fact]
    public void A_clipped_element_out_of_view_still_draws_the_shadow_it_casts_into_view()
    {
        // The box lies left of its parent's clip, and its shadow reaches 5 into it.
        var box = new TestBox(20, 20) { ClipToBounds = true, Shadow = new BoxShadow(Colors.Black, 10, 0, 0), Margin = new Thickness(-25, 10, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var parent = new TestBox { Width = 100, Height = 100, ClipToBounds = true, Margin = new Thickness(20, 0, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        parent.AddChild(box);
        using var ui = new UIHarness(parent, new Size(140, 120));
        ui.Frames();
        Assert.Equal(Bgra(Colors.Black), At(ui, 22, 15));
        Assert.Equal(Bgra(Theme.Light.Background), At(ui, 18, 15));
        box.Shadow = null;
        Assert.Equal(new Rect(20, 10, 5, 20), Damage(ui));
        Assert.Equal(Bgra(Theme.Light.Background), At(ui, 22, 15));
    }

    private static (byte B, byte G, byte R, byte A) At(UIHarness ui, int x, int y)
    {
        var i = (y * ui.View.PixelWidth + x) * 4;
        var pixels = ui.View.Pixels;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    private static (byte B, byte G, byte R, byte A) Bgra(Color opaque) =>
        ((byte)MathF.Round(opaque.B * 255), (byte)MathF.Round(opaque.G * 255), (byte)MathF.Round(opaque.R * 255), 255);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public void Random_changes_to_a_tree_report_damage_that_redraws_it_exactly(int seed) => RandomChanges(seed);

    /// <summary>The same changes drawn by the Metal renderer: redrawing only the damage gives the full redraw's bytes.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Random_changes_to_a_tree_drawn_by_Metal_redraw_the_damage_exactly(int seed)
    {
        if (OperatingSystem.IsMacOS() && MetalDamageCheck.IsSupported)
        {
            WithMetal(seed);
            return;
        }
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_METAL") == "1") Assert.Fail("No Metal device, and CIS_REQUIRE_METAL=1 requires one.");
        Assert.Skip("No Metal device on this machine.");

        [SupportedOSPlatform("macos")]
        static void WithMetal(int seed)
        {
            using var check = new MetalDamageCheck();
            RandomChanges(seed, check.Attach);
            Assert.True(check.Frames > 100, $"Only {check.Frames} frames were checked.");
        }
    }

    /// <summary>Makes random changes to a tree of boxes, a few at a time, each followed by a frame the harness checks.</summary>
    /// <param name="attach">Called with the harness before the first frame.</param>
    private static void RandomChanges(int seed, Action<UIHarness>? attach = null)
    {
        var random = new Random(seed);
        var root = new TestBox { Background = Colors.White };
        var all = new List<TestBox> { root };
        var ids = new Dictionary<TestBox, int> { [root] = 0 };
        var log = new List<string>();
        // Random sizes and margins put boxes outside their parents, which damage has to follow: not a layout to audit.
        using var ui = new UIHarness(root, new Size(160, 120), new HeadlessOptions { Scale = (seed % 4) switch { 0 => 2, 1 => 1.5f, 2 => 1, _ => 1.25f } },
            auditLayout: false);
        attach?.Invoke(ui);
        var colors = new[] { Colors.Red, Colors.Green, Colors.Blue, Colors.Black, Color.FromRgba(255, 128, 0, 128) };

        TestBox NewBox()
        {
            var box = new TestBox(random.Next(4, 60), random.Next(4, 50), random.Next(4) == 0 ? null : colors[random.Next(colors.Length)])
            {
                Margin = new Thickness(random.Next(-10, 80), random.Next(-10, 60), 0, 0),
                HorizontalAlignment = Alignment.Start,
                VerticalAlignment = Alignment.Start,
            };
            all.Add(box);
            ids[box] = ids.Count;
            return box;
        }

        TestBox Pick() => all[random.Next(all.Count)];

        for (var i = 0; i < 6; i++) root.AddChild(NewBox());
        ui.Frames();

        for (var step = 0; step < 300; step++)
        {
            var changes = random.Next(1, 4);
            log.Clear();
            for (var c = 0; c < changes; c++)
            {
                var box = Pick();
                var change = random.Next(16);
                switch (change)
                {
                    case 0 when all.Count < 40:
                        box.InsertChild(random.Next(box.ChildCount + 1), NewBox());
                        break;
                    case 1 when box.Parent is TestBox parent:
                        parent.RemoveChild(box);
                        Removed(box);
                        break;
                    case 2 when box != root && box.Parent is TestBox p && p.ChildCount > 1:
                        // Move it within its parent's drawing order.
                        p.RemoveChild(box);
                        p.InsertChild(random.Next(p.ChildCount + 1), box);
                        break;
                    case 3:
                        box.Fill = colors[random.Next(colors.Length)];
                        break;
                    case 4:
                        box.Margin = new Thickness(random.Next(-10, 80), random.Next(-10, 60), 0, 0);
                        break;
                    case 5:
                        box.ContentSize = new Size(random.Next(0, 60), random.Next(0, 50));
                        break;
                    case 6:
                        box.Opacity = random.Next(4) switch { 0 => 0, 1 => 1, _ => random.Next(1, 10) / 10f };
                        break;
                    case 7:
                        box.ClipToBounds = !box.ClipToBounds;
                        break;
                    case 8:
                        box.CornerRadius = random.Next(3) * 5;
                        break;
                    case 9:
                        box.IsVisible = random.Next(3) != 0;
                        break;
                    case 10:
                        box.Background = random.Next(2) == 0 ? null : colors[random.Next(colors.Length)];
                        break;
                    case 11:
                        box.BorderWidth = random.Next(3);
                        box.BorderBrush = colors[random.Next(colors.Length)];
                        break;
                    case 12:
                        box.Padding = new Thickness(random.Next(0, 8));
                        break;
                    case 13 when box != root:
                        box.HorizontalAlignment = (Alignment)random.Next(4);
                        box.VerticalAlignment = (Alignment)random.Next(4);
                        break;
                    case 15:
                        box.Shadow = random.Next(3) == 0 ? null : new BoxShadow(
                            colors[random.Next(colors.Length)], random.Next(-4, 5), random.Next(-4, 5), random.Next(0, 12), random.Next(-3, 4));
                        break;
                    case 14 when box.Parent is TestBox from && Pick() is var to && !IsWithin(to, box):
                        // Move it to another parent.
                        from.RemoveChild(box);
                        to.InsertChild(random.Next(to.ChildCount + 1), box);
                        break;
                    default:
                        continue;
                }
                log.Add($"change {change} to box {ids[box]}");
            }
            if (random.Next(20) == 0)
            {
                ui.View.Resize(new Size(random.Next(100, 200), random.Next(80, 160)));
                log.Add($"resize to {ui.View.Metrics.Size}");
            }
            try
            {
                ui.Frames();
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidOperationException($"Step {step} ({string.Join(", ", log)}): {e.Message}", e);
            }
        }

        static bool IsWithin(Element element, Element ancestor)
        {
            for (var e = element; e is not null; e = e.Parent)
            {
                if (e == ancestor) return true;
            }
            return false;
        }

        void Removed(TestBox box)
        {
            all.Remove(box);
            RemoveDescendants(box);
        }

        void RemoveDescendants(Element element)
        {
            for (var i = 0; i < element.ChildCount; i++)
            {
                all.Remove((TestBox)element.GetChild(i));
                RemoveDescendants(element.GetChild(i));
            }
        }
    }
}
