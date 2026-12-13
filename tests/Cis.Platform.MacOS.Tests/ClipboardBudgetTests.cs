using System.Diagnostics;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Tests that time work, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too.
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>How long copying an image holds the UI thread, on a private pasteboard (never the user's).</summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public sealed class ClipboardBudgetTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly nint _pasteboard;
    private readonly MacClipboard _clipboard;

    public ClipboardBudgetTests(ITestOutputHelper output)
    {
        _output = output;
        Frameworks.EnsureAppKitLoaded();
        using (AutoreleasePool.Push())
        {
            _pasteboard = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("pasteboardWithUniqueName")));
        }
        _clipboard = new MacClipboard(_pasteboard);
    }

    /// <summary>
    /// A window's worth at twice the density, what a screenshot copy puts there, is encoded as PNG and written as TIFF
    /// on the UI thread (the copy has to be on the pasteboard when the command returns): about 60 ms on the machine this
    /// was written on, most of it the PNG (the encoder took 101 ms alone before its filters ran a loop each). The
    /// budget, two and a half times that, leaves room for slower CI runners.
    /// </summary>
    [Fact]
    public void A_large_image_is_put_on_the_clipboard_within_a_few_frames()
    {
        var large = Bitmap.Create(2400, 1600, 0, static (pixels, _) =>
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = (byte)(i / 4 % 2400 / 10);
                pixels[i + 1] = (byte)(i / 4 / 2400 / 7);
                pixels[i + 2] = 90;
                pixels[i + 3] = 255;
            }
        });
        var content = new ClipboardContent { Image = large };
        // Until the JIT has optimized the encoder's loops (it takes a few calls; a copy in an app is the first).
        for (var i = 0; i < 8; i++) _clipboard.Set(content);
        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            var started = Stopwatch.GetTimestamp();
            _clipboard.Set(content);
            var took = Stopwatch.GetElapsedTime(started);
            if (took < best) best = took;
        }
        _output.WriteLine($"Putting a 2400×1600 image on the clipboard: {best.TotalMilliseconds:F1} ms at best of five");
        SkipUnlessOptimized();
        Assert.True(best < TimeSpan.FromMilliseconds(150), $"Putting a 2400×1600 image on the clipboard took {best.TotalMilliseconds:F1} ms, over 150 ms.");
    }

    private static void SkipUnlessOptimized()
    {
#if DEBUG
        // Unoptimized code takes several times as long: the work is checked, its time only in optimized builds.
        Assert.Skip("Budgets are timed in optimized builds: dotnet test -c Release.");
#endif
    }

    public void Dispose()
    {
        _clipboard.Dispose();
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_pasteboard, Sel.Get("releaseGlobally"));
        ObjCRuntime.objc_release(_pasteboard);
    }
}
