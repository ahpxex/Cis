using System.Globalization;
using System.Runtime.ExceptionServices;
using Cis.Graphics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// How the UI thread waits for a view's render thread (<see cref="SentMessageWait"/>), on an STA thread with a window of
/// the backend's class, as <c>WinPlatform.Run</c> has: what other threads send the window is answered meanwhile (here
/// the render thread itself sends it a message from each frame and as its surface is released, as a swap chain or a
/// driver could), and nothing else runs: a message posted, and a paint the window needs, wait for the message loop.
/// The runtime's own waits on such a thread handle paints too: the window procedure ran in the middle of a frame. A
/// message sent from elsewhere may close the view in the middle of such a wait; the waits come apart cleanly.
/// </summary>
public sealed unsafe class RenderThreadWaitTests
{
    private const uint Sent = WM_APP + 1;
    private const uint Posted = WM_APP + 2;
    private const uint Close = WM_APP + 3;

    private static readonly uint s_sendTimeout = (uint)(10_000 * (double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), CultureInfo.InvariantCulture, out var scale) && scale > 0 ? scale : 1));

    /// <summary>A window that writes down the messages it handles, and whether the test was waiting when it did.</summary>
    private sealed class Window : WindowTarget
    {
        public List<(uint Message, bool Waiting)> Handled { get; } = [];
        public bool Waiting { get; set; }
        public Action? OnClose { get; set; }

        protected internal override nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam)
        {
            if (message is not (Sent or Posted or Close or WM_PAINT)) return DefWindowProcW(hwnd, message, wParam, lParam);
            Handled.Add((message, Waiting));
            if (message == WM_PAINT)
            {
                PAINTSTRUCT paint;
                _ = BeginPaint(hwnd, &paint);
                _ = EndPaint(hwnd, &paint);
            }
            if (message == Close) OnClose?.Invoke();
            return 0;
        }

        public bool HandledWhileWaiting(uint message) => Handled.Contains((message, true));
        public bool HandledAfter(uint message) => Handled.Contains((message, false));
    }

    /// <summary>A surface that does on the render thread what the test tells it to, for each frame and as it is released.</summary>
    private sealed class Surface(Action render, Action dispose) : IRenderSurface
    {
        public string Name => "Test";
        public long GpuMemory => 0;
        public RendererCaches Caches => default;
        public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
        {
            render();
            return RenderResult.Presented;
        }
        public void ShowScheduled()
        {
        }
        public void WaitUntilScheduled()
        {
        }
        public CapturedFrame? Capture(float scale) => null;
        public void Dispose() => dispose();
    }

    [Fact]
    public void Waiting_for_the_render_thread_answers_what_it_sends_and_runs_nothing_else()
    {
        OnUiThread(() =>
        {
            var window = new Window();
            var hwnd = Open(window);
            try
            {
                var answered = 0;
                void Send()
                {
                    if (Answer(hwnd, Sent)) Interlocked.Increment(ref answered);
                }
                Exception? failure = null;
                var loop = new RenderLoop(() => new Surface(Send, Send), () => { }, e => failure = e, "Cis render: test", SentMessageWait.Wait);
                _ = PostMessageW(hwnd, Posted, 0, 0);
                _ = InvalidateRect(hwnd, null, 0);

                window.Waiting = true;
                Assert.True(loop.TryGetFreeScene(out var scene));
                loop.Submit(scene, new Size(64, 64), 1, null, synchronous: true);
                loop.WaitIdle();
                window.Waiting = false;
                Assert.Equal(1, Volatile.Read(ref answered));
                Assert.True(window.HandledWhileWaiting(Sent), "The render thread's message was answered while the UI thread waited for its frame.");

                window.Waiting = true;
                loop.Dispose();
                window.Waiting = false;
                Assert.Equal(2, Volatile.Read(ref answered));
                Assert.Null(failure);

                Assert.False(window.HandledWhileWaiting(Posted), "A posted message waits for the message loop.");
                Assert.False(window.HandledWhileWaiting(WM_PAINT), "A paint waits for the message loop.");
                PumpMessages();
                Assert.True(window.HandledAfter(Posted), "The posted message came with the message loop.");
                // A window that can't be shown (in a session without a desktop) is never asked to paint.
                if (!window.HandledAfter(WM_PAINT)) Assert.Skip("Everything else held, but the window was never asked to paint here: no desktop to show it.");
            }
            finally
            {
                _ = DestroyWindow(hwnd);
            }
        });
    }

    [Fact]
    public void A_view_closed_while_the_ui_thread_waits_for_its_frame_stops_its_render_thread_once()
    {
        OnUiThread(() =>
        {
            var window = new Window();
            var hwnd = Open(window);
            try
            {
                using var drawing = new ManualResetEventSlim();
                using var mayFinish = new ManualResetEventSlim();
                var released = 0;
                var loop = new RenderLoop(
                    () => new Surface(() =>
                    {
                        drawing.Set();
                        mayFinish.Wait();
                    }, () => Interlocked.Increment(ref released)),
                    () => { }, _ => { }, "Cis render: test", SentMessageWait.Wait);
                // Something of another thread's closes the window while its frame is drawn: the view is torn down
                // inside the UI thread's wait for that frame.
                window.OnClose = () =>
                {
                    mayFinish.Set();
                    loop.Dispose();
                };
                var closed = false;
                var closer = new Thread(() => closed = Answer(hwnd, Close));

                window.Waiting = true;
                Assert.True(loop.TryGetFreeScene(out var scene));
                loop.Submit(scene, new Size(64, 64), 1, null, synchronous: true);
                // Closed before the render thread took the frame, the loop would stop without drawing it or making a surface.
                drawing.Wait();
                closer.Start();
                loop.WaitIdle();
                window.Waiting = false;
                closer.Join();

                Assert.True(closed, "The message that closed the view was answered.");
                Assert.True(window.HandledWhileWaiting(Close));
                Assert.Equal(1, Volatile.Read(ref released));
                Assert.False(loop.TryGetFreeScene(out _));
                // Waiting again, and closing again, return at once.
                loop.WaitIdle();
                loop.Dispose();
                Assert.Equal(1, Volatile.Read(ref released));
            }
            finally
            {
                _ = DestroyWindow(hwnd);
            }
        });
    }

    /// <summary>Runs <paramref name="test"/> on an STA thread, as the platform's UI thread is.</summary>
    private static void OnUiThread(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    /// <summary>A small window that doesn't take the keyboard, with the messages that come as it opens handled.</summary>
    private static nint Open(Window window)
    {
        WindowClass.Register();
        var hwnd = WindowClass.Create(window, "Cis render thread wait test", WS_POPUP | WS_VISIBLE, WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, 0, 0, 64, 64, 0);
        PumpMessages();
        window.Handled.Clear();
        return hwnd;
    }

    /// <summary>Handles every message in the thread's queue, and the paints its windows need.</summary>
    private static void PumpMessages()
    {
        MSG message;
        while (PeekMessageW(&message, 0, 0, 0, PM_REMOVE) != 0)
        {
            _ = TranslateMessage(&message);
            _ = DispatchMessageW(&message);
        }
    }

    /// <summary>Sends <paramref name="message"/> to the window from another thread; whether it was answered in time.</summary>
    private static bool Answer(nint hwnd, uint message)
    {
        nuint result;
        return SendMessageTimeoutW(hwnd, message, 0, 0, 0, s_sendTimeout, &result) != 0;
    }
}
