using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.ObjC;
using Cis.Rendering.Metal;

namespace Cis.Platform.MacOS.Tests;

/// <summary>The system services the backend builds on, exercised without the main thread or a window.</summary>
public class ServiceTests
{
    [Fact]
    public void A_signal_from_any_thread_runs_the_callback_on_the_run_loop_thread()
    {
        var ran = new List<int>();
        var failures = new List<Exception>();
        // Asking for a throw is taken by one run, whichever it is: the second signal below may run again after the
        // first run, as late as after the ask.
        var throwNext = 0;
        RunLoopSource? source = null;
        using var ready = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        var loopThread = new Thread(() =>
        {
            source = new RunLoopSource(CoreFoundation.CFRunLoopGetCurrent(), () =>
            {
                ran.Add(Environment.CurrentManagedThreadId);
                if (Interlocked.Exchange(ref throwNext, 0) == 1) throw new InvalidTimeZoneException();
            }, failures.Add);
            ready.Set();
            while (!stop.IsSet) _ = CoreFoundation.CFRunLoopRunInMode(CoreFoundation.DefaultMode, 0.05, 1);
            source.Dispose();
        });
        loopThread.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        source!.Signal();
        source.Signal(); // coalesces with the first, or runs again: either way on the loop thread
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref ran).Count > 0, TimeSpan.FromSeconds(5)));
        _ = Interlocked.Exchange(ref throwNext, 1);
        source.Signal();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref throwNext) == 0, TimeSpan.FromSeconds(5)));
        stop.Set();
        loopThread.Join();

        Assert.All(ran, id => Assert.Equal(loopThread.ManagedThreadId, id));
        // The exception went to the failure handler instead of unwinding into CoreFoundation.
        Assert.IsType<InvalidTimeZoneException>(Assert.Single(failures));
    }

    [Fact]
    public void Signals_after_disposal_are_ignored_from_any_thread()
    {
        var ran = 0;
        var source = new RunLoopSource(CoreFoundation.CFRunLoopGetCurrent(), () => ran++, _ => { });
        using var start = new Barrier(3);
        // Posts racing the end of the event loop: none may reach the released source.
        var signalers = Enumerable.Range(0, 2).Select(_ => new Thread(() =>
        {
            start.SignalAndWait();
            for (var i = 0; i < 10_000; i++) source.Signal();
        })).ToArray();
        foreach (var thread in signalers) thread.Start();
        start.SignalAndWait(TestContext.Current.CancellationToken);
        source.Dispose();
        foreach (var thread in signalers) thread.Join();
        source.Signal();
        source.Dispose();
        _ = CoreFoundation.CFRunLoopRunInMode(CoreFoundation.DefaultMode, 0.01, 1);
        Assert.Equal(0, ran);
    }

    [Fact]
    public async Task The_clipboard_round_trips_text()
    {
        Frameworks.EnsureAppKitLoaded();
        nint pasteboard;
        using (AutoreleasePool.Push())
        {
            // A private pasteboard: the test must not touch the user's clipboard.
            pasteboard = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("pasteboardWithUniqueName")));
        }
        try
        {
            using var clipboard = new MacClipboard(pasteboard);
            Assert.Null(await clipboard.GetTextAsync());
            clipboard.SetText("Cis 剪贴板 ✓ \U0001F600");
            Assert.Equal("Cis 剪贴板 ✓ \U0001F600", await clipboard.GetTextAsync());
            clipboard.SetText("");
            Assert.Equal("", await clipboard.GetTextAsync());
        }
        finally
        {
            Msg.SendVoid(pasteboard, Sel.Get("releaseGlobally"));
            ObjCRuntime.objc_release(pasteboard);
        }
    }

    [Fact]
    public void Memory_pressure_monitoring_starts_and_stops()
    {
        // The events are delivered on the main queue, which only an app's event loop drains; this checks the source
        // is created from the right system symbols and cancelled cleanly.
        var monitor = new MemoryPressure(() => { }, _ => { });
        monitor.Dispose();
        monitor.Dispose();
    }

    [Fact]
    public void Run_refuses_any_thread_but_the_main_one()
    {
        var error = Assert.Throws<InvalidOperationException>(() => MacPlatform.Run(new NullApplication()));
        Assert.Contains("main thread", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Frames_reach_a_metal_layer_asynchronously_or_through_the_UI_thread()
    {
        RequireMetal();
        Frameworks.EnsureQuartzCoreLoaded();
        nint layer;
        using (AutoreleasePool.Push())
        {
            layer = Msg.Send(ObjCRuntime.GetClass("CAMetalLayer"), Sel.Get("new"));
            Msg.SendVoid(layer, Sel.Get("setPixelFormat:"), NS.PixelFormatBGRA8Unorm);
        }
        using var presenter = new MetalLayerPresenter(layer);
        using var renderer = MetalRenderer.TryCreate(presenter, new MaskAtlas())!;
        var context = new DrawingContext();
        context.FillRectangle(new Rect(2, 2, 20, 10), Colors.Red);
        var scene = new Scene();
        context.FinishScene(scene, Colors.White);

        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(30, 20), 2, null));
        Assert.Equal(new CGSize(60, 40), DrawableSize(layer));
        Assert.Equal(renderer.Device, Msg.Send(layer, Sel.Get("device")));
        Assert.False(presenter.PresentScheduled());

        // Synchronous: the drawable waits for the UI thread, once.
        presenter.Synchronous = true;
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(25, 20), 2, null));
        Assert.Equal(new CGSize(50, 40), DrawableSize(layer));
        Assert.True(presenter.PresentScheduled());
        Assert.False(presenter.PresentScheduled());

        presenter.Synchronous = false;
        for (var i = 0; i < 10; i++) Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(25, 20), 2, null));
        ObjCRuntime.objc_release(layer);
    }

    private static CGSize DrawableSize(nint layer) => Msg.SendSize(layer, Sel.Get("drawableSize"));

    private static void RequireMetal()
    {
        if (MetalRenderer.IsSupported) return;
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_METAL") == "1") Assert.Fail("No Metal device, and CIS_REQUIRE_METAL=1 requires one.");
        Assert.Skip("No Metal device on this machine.");
    }

    private sealed class NullApplication : IApplication
    {
        public void OnLaunched(IPlatform platform)
        {
        }

        public void OnSuspended()
        {
        }

        public void OnResumed()
        {
        }

        public void OnLowMemory()
        {
        }

        public void OnExiting()
        {
        }

        public void OnNotificationResponse(NotificationResponse response)
        {
        }

        public void OnNotificationDismissed(string notificationId)
        {
        }

        public void OnOpenFiles(IReadOnlyList<PickedFile> files)
        {
        }

        public void OnOpenUrls(IReadOnlyList<Uri> urls)
        {
        }

        public void OnSecondInstance(SecondInstance instance)
        {
        }

        public void OnSystemEvent(SystemEvent e)
        {
        }

        public void OnUnhandledException(Exception exception)
        {
        }
    }

    [Fact]
    public void The_files_an_open_panel_chose_are_its_file_urls_paths_with_their_escapes_decoded()
    {
        Frameworks.EnsureAppKitLoaded();
        using var pool = AutoreleasePool.Push();
        var urls = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        var nsUrl = ObjCRuntime.GetClass("NSURL");
        Msg.SendVoid(urls, Sel.Get("addObject:"), Msg.Send(nsUrl, Sel.Get("fileURLWithPath:"), NSString.Create("/Users/someone/My Books/西游记 (第一回).epub")));
        Msg.SendVoid(urls, Sel.Get("addObject:"), Msg.Send(nsUrl, Sel.Get("URLWithString:"), NSString.Create("https://example.com/book.epub")));
        Msg.SendVoid(urls, Sel.Get("addObject:"), Msg.Send(nsUrl, Sel.Get("URLWithString:"), NSString.Create("file:///tmp/a%20b%25.epub")));

        var files = MacFilePanel.FilesAt(urls);
        Assert.Equal(["/Users/someone/My Books/西游记 (第一回).epub", "/tmp/a b%.epub"], files.Select(file => file.Path));
        Assert.Equal(["西游记 (第一回).epub", "a b%.epub"], files.Select(file => file.Name));
        Assert.Empty(MacFilePanel.FilesAt(0));
    }
}
