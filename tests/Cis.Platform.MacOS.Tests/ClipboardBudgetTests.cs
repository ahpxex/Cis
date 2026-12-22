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
    /// A window's worth at twice the density, what a screenshot copy puts there. The copy has to be on the pasteboard
    /// when the command returns, but its PNG and TIFF are only promised there (<see cref="MacPromisedImage"/>) and
    /// encoded on other threads: the UI thread makes the item alone. Encoded on it, the copy took about 60 ms on the
    /// machine this was written on and over 230 ms on a busy CI runner; promised, 0.3 to 5.5 ms there (the encodings of the copies before it running alongside). The budget is a
    /// frame at 60 Hz, far over that yet far under what encoding takes, so an eager copy fails it.
    /// </summary>
    [Fact]
    public void A_large_image_is_put_on_the_clipboard_within_a_frame()
    {
        var content = new ClipboardContent { Image = Large() };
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
        // What was promised is there for a reader right after, the same pixels.
        Assert.Equal(2400, ImageWidthOnPasteboard());
        SkipUnlessOptimized();
        Assert.True(best < TimeSpan.FromMilliseconds(16), $"Putting a 2400×1600 image on the clipboard took {best.TotalMilliseconds:F1} ms, over 16 ms.");
    }

    /// <summary>
    /// An app that ends hands over what it only promised (the platform calls <see cref="MacPromisedImage.ProvideAll"/>
    /// as its run ends), so the copy stays for other apps; once both kinds are there, the pasteboard is done with the
    /// promise and lets it go, the image with it. A copy that replaces another lets the other's go too.
    /// </summary>
    [Fact]
    public void Promised_images_are_handed_over_as_the_app_ends_and_let_go()
    {
        var before = MacPromisedImage.OpenCount;
        _clipboard.Set(new ClipboardContent { Image = Large() });
        _clipboard.Set(new ClipboardContent { Image = Large(), Text = "A picture" });
        Assert.Equal(before + 1, MacPromisedImage.OpenCount);
        MacPromisedImage.ProvideAll();
        Assert.Equal(before, MacPromisedImage.OpenCount);
        using var pool = AutoreleasePool.Push();
        foreach (var type in new[] { "public.png", "public.tiff" })
        {
            var data = Msg.Send(_pasteboard, Sel.Get("dataForType:"), NSString.Create(type));
            Assert.True(data != 0 && Msg.Send(data, Sel.Get("length")) > 0, $"No {type} on the pasteboard once the promise was kept.");
        }
        Assert.Equal(2400, ImageWidthOnPasteboard());
    }

    private static Bitmap Large() => Bitmap.Create(2400, 1600, 0, static (pixels, _) =>
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(i / 4 % 2400 / 10);
            pixels[i + 1] = (byte)(i / 4 / 2400 / 7);
            pixels[i + 2] = 90;
            pixels[i + 3] = 255;
        }
    });

    /// <summary>The width of the PNG on the pasteboard, read as another app would: a promise is kept to answer it.</summary>
    private int ImageWidthOnPasteboard()
    {
        using var pool = AutoreleasePool.Push();
        var data = Msg.Send(_pasteboard, Sel.Get("dataForType:"), NSString.Create("public.png"));
        Assert.NotEqual(0, data);
        var rep = Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("imageRepWithData:"), data);
        return (int)Msg.Send(rep, Sel.Get("pixelsWide"));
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
