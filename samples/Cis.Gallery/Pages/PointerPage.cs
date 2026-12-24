using System.Text;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The mouse pointer: every shape the system has for it, one made from an image of the app's and none at all; and the
/// pointer held, locked while a number is dragged further than the screen is wide, or kept inside the window.
/// </summary>
public static class PointerPage
{
    /// <summary>The name of the number the page's drag changes, which the walk and the tests find it by.</summary>
    public const string NumberName = "Exposure";

    /// <summary>How many points of the mouse's motion change the number by one.</summary>
    private const float PointsPerStep = 4;

    // One cursor for as long as the app runs: each made from an image is another.
    private static readonly PointerCursor s_ring = PointerCursor.FromImage(Ring(), new Point(16, 16), scale: 2);

    public static void Build() =>
        Page(GalleryPage.Cursor, () =>
        {
            Example("Shapes", () =>
            {
                Note("Move the mouse over a tile. A system without one of these shows the nearest it has.");
                Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                {
                    foreach (var cursor in PointerCursor.Shapes) Tile(Words(cursor.Shape.ToString()), cursor);
                });
            });
            Example("One of the app's own", () => Tile("Ring", s_ring));
            Held();
            Keyboard(("Up, Down", $"Change the number, as dragging “{NumberName}” does."));
            ScreenReader("The pointer's shape isn't read: a control says what a press does by its role, its name and its help. " +
                "What a drag alone changes needs a control as well, as the number here is.");
        });

    private static void Tile(string name, PointerCursor cursor) =>
        Box(width: 148, minHeight: 52, cornerRadius: 8, background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1, cursor: cursor,
            padding: new Thickness(8, 6), horizontalAlignment: Alignment.Start,
            content: () => Label(name, fontSize: 12, textAlignment: TextAlignment.Center, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));

    /// <summary>A number dragged by its name with the pointer locked, as design tools have it, and the pointer kept in the window.</summary>
    private static void Held()
    {
        Example("Holding the pointer", () =>
        {
            var window = UseWindow();
            var number = new Signal<double>(0);
            var confined = new Signal<bool>(false);
            var refused = new Signal<bool>(false);
            // What is left of the motion that didn't make a whole step.
            var rest = 0f;
            OnCleanup(() =>
            {
                if (window.PointerLock != PointerLock.None) window.ReleasePointer();
            });
            // The system may take the pointer back (another app comes forward): the switch follows the window.
            Reactive.Reactive.Follow(() => window.PointerLock == PointerLock.Confined, value => confined.Value = value, initially: false);

            StackPanel(spacing: 12, content: () =>
            {
                Flex(spacing: 10, alignItems: Alignment.Center, content: () =>
                {
                    Element? handle = null;
                    handle = Label(NumberName, fontWeight: 600, cursor: PointerCursor.ResizeColumn,
                        onPointerDown: e =>
                        {
                            if (e.ChangedButton != PointerButtons.Primary) return;
                            rest = 0;
                            refused.Value = !e.LockPointer(handle!);
                            e.Handled = true;
                        },
                        onPointerMotion: e =>
                        {
                            rest += e.Delta.X;
                            var steps = MathF.Truncate(rest / PointsPerStep);
                            rest -= steps * PointsPerStep;
                            if (steps != 0) number.Value = Math.Clamp(number.Value + steps, -1000, 1000);
                        },
                        onPointerUp: e => e.ReleasePointer());
                    NumberBox(number, minimum: -1000, maximum: 1000, width: 110, accessibilityLabel: NumberName);
                });
                Note($"Drag “{NumberName}” sideways: the pointer stays where it is, out of sight, and the drag goes on past the edge of the screen.");
                CheckBox(confined, text: "Keep the pointer in the window", style: CheckBoxStyle.Switch, onCheckedChanged: on =>
                {
                    // The switch following the window isn't the user's asking.
                    if (on == (window.PointerLock == PointerLock.Confined)) return;
                    refused.Value = on && !window.ConfinePointer();
                    if (!on) window.ReleasePointer();
                    if (refused.Value) window.Dispatcher.Post(() => confined.Value = false);
                });
                Note("It is the user's again when the window loses the keyboard.");
                Show(() => refused.Value, () => Note("The system didn't give the window the pointer: it needs the keyboard first, and a system that lets apps hold the pointer."));
            });
        });
    }

    /// <summary>“ResizeTopLeft” as “Resize top left”.</summary>
    private static string Words(string name)
    {
        var words = new StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && words.Length > 0) words.Append(' ').Append(char.ToLowerInvariant(c));
            else words.Append(c);
        }
        return words.ToString();
    }

    /// <summary>A ring with a dot in its middle, 32 points across at two pixels a point, white around it to show on any color.</summary>
    private static Bitmap Ring()
    {
        const int Side = 64;
        var pixels = new byte[Side * Side * 4];
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                var distance = MathF.Sqrt(((x + 0.5f - 32) * (x + 0.5f - 32)) + ((y + 0.5f - 32) * (y + 0.5f - 32)));
                var ink = Math.Max(Covered(MathF.Abs(distance - 24) - 3), Covered(distance - 4));
                var halo = Math.Max(Covered(MathF.Abs(distance - 24) - 6), Covered(distance - 7));
                var alpha = Math.Max(ink, halo);
                if (alpha == 0) continue;
                // The ink over the halo, straight alpha.
                var at = ((y * Side) + x) * 4;
                pixels[at] = Mixed(255, 214, ink);
                pixels[at + 1] = Mixed(255, 51, ink);
                pixels[at + 2] = Mixed(255, 108, ink);
                pixels[at + 3] = (byte)MathF.Round(alpha * 255);
            }
        }
        return Bitmap.FromStraightRgba(Side, Side, pixels);

        // How much of a pixel a shape covers whose edge is a distance away (within it when negative).
        static float Covered(float outside) => Math.Clamp(0.5f - outside, 0, 1);
        static byte Mixed(float from, float to, float amount) => (byte)MathF.Round(from + ((to - from) * amount));
    }
}
