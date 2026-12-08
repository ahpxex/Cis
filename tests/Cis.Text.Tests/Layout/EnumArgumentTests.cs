using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Enum arguments are checked against their ranges, not with Enum.IsDefined, which reads the enum's metadata through a
/// cache the runtime may drop at any collection: a setter called every frame (a label sets its layout's alignment
/// each time it draws) would then allocate after one.
/// </summary>
public class EnumArgumentTests
{
    [Fact]
    public void Every_defined_value_is_accepted_and_its_neighbours_are_not()
    {
        var layout = new TextLayout(LayoutFonts.Library);
        Check<TextAlignment>(value => layout.Alignment = value);
        Check<ParagraphDirection>(value => layout.Direction = value);
        Check<FontStyle>(value => _ = new FontDescription(style: value));

        static void Check<T>(Action<T> set) where T : struct, Enum
        {
            var values = Enum.GetValues<T>();
            foreach (var value in values) set(value);
            var low = values.Min(v => Convert.ToInt32(v, null)) - 1;
            var high = values.Max(v => Convert.ToInt32(v, null)) + 1;
            // The values run without gaps, so the range check accepts exactly them.
            Assert.Equal(values.Length, high - low - 1);
            Assert.Throws<ArgumentOutOfRangeException>(() => set((T)Enum.ToObject(typeof(T), low)));
            Assert.Throws<ArgumentOutOfRangeException>(() => set((T)Enum.ToObject(typeof(T), high)));
        }
    }

    [Fact]
    public void Setting_a_layouts_alignment_and_direction_allocates_nothing_even_after_a_collection()
    {
        var layout = new TextLayout(LayoutFonts.Library);
        var bytes = Allocations.Measure(
            () =>
            {
                layout.Alignment = TextAlignment.Center;
                layout.Alignment = TextAlignment.Start;
                layout.Direction = ParagraphDirection.RightToLeft;
                layout.Direction = ParagraphDirection.Auto;
            },
            setup: () =>
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
            });
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void Unknown_is_the_last_script()
    {
        // ScriptTags sizes its table from it.
        Assert.Equal((int)Script.Unknown + 1, Enum.GetValues<Script>().Length);
        Assert.Equal(Script.Unknown, Enum.GetValues<Script>().Max());
    }
}
