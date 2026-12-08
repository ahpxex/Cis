using System.Runtime.CompilerServices;

namespace Cis.Text.Tests;

/// <summary>
/// What layout keeps between uses. Measured as the process's heap after a full collection, so these run apart from
/// other tests (in the Timed collection).
/// </summary>
[Collection(nameof(Timed))]
public class LayoutMemoryTests
{
    /// <summary>
    /// A layout given a huge text, then a small one, gives up the buffers the huge one grew, its own and those its thread
    /// shares (a million characters kept about 230 MB before), while a layout that stays small keeps its buffers.
    /// </summary>
    [Fact]
    public void Laying_out_a_small_text_after_a_huge_one_gives_up_the_buffers_the_huge_one_grew()
    {
        var layout = new TextLayout(LayoutFonts.Library) { MaxWidth = 300 };
        layout.SetText("small", LayoutFonts.Style());
        _ = layout.Lines;
        var before = Heap();
        var during = LayOutHugeText(layout);
        layout.SetText("small again", LayoutFonts.Style());
        _ = layout.Lines;
        var after = Heap();
        GC.KeepAlive(layout);
        Assert.True(during - before > 40_000_000, $"The huge text kept only {(during - before) / 1e6:F1} MB: it is not huge enough to tell");
        Assert.True(after - before < 3_000_000, $"{(after - before) / 1e6:F1} MB stayed after the small text (the huge one kept {(during - before) / 1e6:F1} MB)");
    }

    /// <summary>
    /// Lays out 300,000 characters in many lines, as a paragraph of one script (one item, shaped at once) and one of
    /// two scripts by turns (many items); returns the heap while they are laid out.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long LayOutHugeText(TextLayout layout)
    {
        var text = string.Concat(Enumerable.Repeat("lorem ipsum dolor ", 150_000 / 18)) + "\n" +
            string.Concat(Enumerable.Repeat("lorem ipsum dolor بسم ", 150_000 / 22));
        layout.SetText(text, LayoutFonts.Style());
        _ = layout.Lines;
        return Heap();
    }

    private static long Heap()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        return GC.GetTotalMemory(forceFullCollection: true);
    }
}
