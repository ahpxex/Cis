using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Screen capture, of the script's own windows only, kept in memory: they are listed (as the app's own only when asked)
/// with their frame's bounds; an image of the window shows what its frames drew where they drew it, at its own pixels
/// or shrunk to a size asked; a recording delivers frames of its size at no more than its rate and ends as the app
/// stops it, or as its window closes; and a window closed is a source gone. Nothing of the user's screen is captured.
/// </summary>
internal sealed partial class WindowScript
{
    private static readonly TimeSpan s_capturePatience = TimeSpan.FromSeconds(20);

    private async Task ScreenCapture(WinView view)
    {
        Step("screen capture: what can be captured");
        if (_platform!.ScreenCapture is not { } capture)
        {
            Check(!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362), "from Windows 10 1903, the platform captures the screen");
            return;
        }
        Check(capture.IsAllowed, "a desktop app is allowed to capture the screens: Windows asks the user nothing");
        var listingStarted = Stopwatch.GetTimestamp();
        var listing = capture.GetSourcesAsync(includeOwnWindows: true);
        var listingTook = Stopwatch.GetElapsedTime(listingStarted);
        if (await Captured(listing, "listing what can be captured") is not { } sources) return;
        var screens = _platform.Screens;
        Check(sources.Displays.Count == screens.Count && sources.Displays[0].IsMain && sources.Displays.Count(d => d.IsMain) == 1,
            $"the displays are the screens, the main one first: {string.Join("; ", sources.Displays)} (listed with {sources.Windows.Count} windows in {listingTook.TotalMilliseconds:F1} ms: " +
            $"{string.Join("; ", sources.Windows.Select(w => $"\"{w.Title}\" of {w.AppName} ({w.AppIdentifier}, {w.ProcessId})"))})");
        Check(sources.Displays[0].Bounds == screens.First(s => s.IsMain).Bounds, $"the main display's bounds are its screen's: {sources.Displays[0].Bounds}");
        var id = ((long)Hwnd).ToString(CultureInfo.InvariantCulture);
        var own = sources.Windows.FirstOrDefault(w => w.Id == id);
        Check(own is { IsOwn: true, Title: "Cis window tests" } && own.ProcessId == Environment.ProcessId, $"the script's window is listed as its own: {own}");
        if (own is null) return;
        var frame = FrameBounds(Hwnd);
        Check(Near(own.Bounds, new Rect(frame.Left / Scale, frame.Top / Scale, frame.Width / Scale, frame.Height / Scale)) && own.Scale == Scale,
            $"its bounds are its frame's, without the shadow: {own.Bounds} at {own.Scale}, the frame {frame.Left}, {frame.Top}, {frame.Width}×{frame.Height} pixels");
        if (await Captured(capture.GetSourcesAsync(), "listing without the app's own windows") is { } others)
            Check(others.Windows.All(w => !w.IsOwn && w.Id != id), "unless asked, the app's own windows aren't listed");

        Step("screen capture: an image of the window");
        _continuous = false;
        _pattern = true;
        await Frames(2);
        view.WaitUntilRendered();
        var captureStarted = Stopwatch.GetTimestamp();
        var taking = capture.CaptureAsync(own);
        var startTook = Stopwatch.GetElapsedTime(captureStarted);
        var image = await Captured(taking, "capturing the script's window");
        if (image is not null)
        {
            Check(Math.Abs(image.Bitmap.Width - frame.Width) <= 2 && Math.Abs(image.Bitmap.Height - frame.Height) <= 2,
                $"the image is the window's frame in pixels: {image.Bitmap.Width}×{image.Bitmap.Height}, the frame {frame.Width}×{frame.Height}");
            Check(MathF.Abs(image.Scale - Scale) < 0.02f, $"at the window's scale: {image.Scale}, {Scale} (the capture started in {startTook.TotalMilliseconds:F1} ms)");
            var size = view.Metrics.Size;
            CheckCaptured(image.Bitmap, frame, new Point(40, 40), 1, s_red, "the red square the frame drew at the top left");
            CheckCaptured(image.Bitmap, frame, new Point(size.Width - 40, size.Height - 40), 1, s_green, "the green square at the bottom right");
            CheckCaptured(image.Bitmap, frame, new Point(size.Width / 2, size.Height / 2), 1, s_background, "the background between them");
        }
        if (await Captured(capture.CaptureAsync(own, new CaptureOptions { MaxWidth = 200 }), "capturing the window shrunk") is { } small)
        {
            var height = (int)Math.Round(frame.Height * 200.0 / frame.Width);
            Check(small.Bitmap.Width == 200 && Math.Abs(small.Bitmap.Height - height) <= 1, $"shrunk to the width asked, its proportions kept: {small.Bitmap.Width}×{small.Bitmap.Height}");
            Check(small.Size == image?.Size || image is null, $"showing the same logical size: {small.Size}");
            var factor = 200f / frame.Width;
            CheckCaptured(small.Bitmap, frame, new Point(40, 40), factor, s_red, "the red square, shrunk");
            CheckCaptured(small.Bitmap, frame, new Point(view.Metrics.Size.Width - 40, view.Metrics.Size.Height - 40), factor, s_green, "the green square, shrunk");
        }
        _pattern = false;

        Step("screen capture: a recording of the window");
        // Drawing on every frame again, a frame asked for to start it: the system sends a frame as the window changes.
        _continuous = true;
        await Frames(1);
        var frames = new List<ScreenFrame>();
        var endedTimes = 0;
        var started = capture.StartRecordingAsync(own, new RecordingOptions { FramesPerSecond = 10, MaxWidth = 300 }, frames.Add, _ => endedTimes++);
        if (await Captured(started, "starting a recording of the window") is { } recording)
        {
            Check(recording.FrameWidth == 300 && recording.IsRecording, $"its frames are of the size asked: {recording.FrameWidth}×{recording.FrameHeight}");
            await Until(() => frames.Count >= 5, s_capturePatience);
            Check(frames.Count >= 5, $"frames come as the window draws: {frames.Count} in {s_capturePatience.TotalSeconds:0} s, {recording.FramesDropped} dropped");
            Check(frames.All(f => f.Bitmap.Width == recording.FrameWidth && f.Bitmap.Height == recording.FrameHeight), "each of the recording's size");
            // Frames come at the display's refreshes, and the pacer takes the first at or after each due time, due times an
            // interval apart: so frames k apart span more than k - 1 intervals (less the jitter allowed), however late each came.
            var crowded = (i: -1, j: -1);
            for (var i = 0; i < frames.Count && crowded.i < 0; i++)
            {
                for (var j = i + 1; j < frames.Count; j++)
                {
                    if (frames[j].Time - frames[i].Time > TimeSpan.FromMilliseconds(((j - i - 1) * 100) - 2)) continue;
                    crowded = (i, j);
                    break;
                }
            }
            Check(crowded.i < 0, $"no more than 10 a second, though the window draws at its display's rate: frames {crowded.i} and {crowded.j} of {frames.Count} too close, " +
                $"the times {string.Join(", ", frames.Select(f => $"{f.Time.TotalMilliseconds:F0}"))} ms");
            Check(frames.Zip(frames.Skip(1), (a, b) => b.Number > a.Number).All(b => b), "numbered in order");
            recording.Dispose();
            Check(recording.EndReason == RecordingEndReason.Stopped && endedTimes == 1, $"stopped by the app, it ends: {recording.EndReason}, told {endedTimes} times");
            var count = frames.Count;
            await Frames(10);
            Check(frames.Count == count, $"no frame comes after: {frames.Count - count}");
        }
        _continuous = false;

        Step("screen capture: the window recorded closes");
        var other = OpenOther("Cis window tests (recorded)");
        await Frames(2);
        var otherSource = new CaptureWindow(((long)other.Handle).ToString(CultureInfo.InvariantCulture), new Rect(0, 0, 240, 160), Scale, "", "", "", Environment.ProcessId, IsOwn: true);
        ScreenRecording? ended = null;
        if (await Captured(capture.StartRecordingAsync(otherSource, null, _ => { }, r => ended = r), "recording another window") is { } closing)
        {
            other.Dispose();
            await Until(() => ended is not null, s_capturePatience);
            Check(ended == closing && closing.EndReason == RecordingEndReason.SourceClosed, $"it ends as its window closes: {closing.EndReason}");
        }
        else
        {
            other.Dispose();
        }
        var gone = capture.CaptureAsync(otherSource);
        await Until(() => gone.IsCompleted, s_capturePatience);
        Check(gone.IsFaulted && gone.Exception!.InnerException is CaptureSourceGoneException, $"a window closed is a source gone: {gone.Status} {gone.Exception?.InnerException?.GetType().Name}");
        var goneRecording = capture.StartRecordingAsync(otherSource, null, _ => { });
        await Until(() => goneRecording.IsCompleted, s_capturePatience);
        Check(goneRecording.IsFaulted && goneRecording.Exception!.InnerException is CaptureSourceGoneException, $"and recording it fails so: {goneRecording.Status}");
        _continuous = true;
        await Frames(1);
    }

    /// <summary>What <paramref name="task"/> gave once complete; null (and a failure) if it failed or took too long.</summary>
    private async Task<T?> Captured<T>(Task<T> task, string what, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) where T : class
    {
        await Until(() => task.IsCompleted, s_capturePatience, file, line);
        if (task.IsCompletedSuccessfully) return task.Result;
        Fail($"{what}: {(task.IsCompleted ? task.Exception!.InnerException!.ToString() : $"not done in {s_capturePatience.TotalSeconds:0} s")}");
        return null;
    }

    /// <summary>
    /// Checks the pixel of an image of the window, at <paramref name="factor"/> of its frame's pixels, where the client
    /// area's point <paramref name="at"/> lies, is <paramref name="expected"/>.
    /// </summary>
    private unsafe void CheckCaptured(Bitmap image, RECT frame, Point at, float factor, Color expected, string what)
    {
        var point = new POINT { X = (int)MathF.Round(at.X * Scale), Y = (int)MathF.Round(at.Y * Scale) };
        _ = ClientToScreen(Hwnd, &point);
        var x = (int)((point.X - frame.Left) * factor);
        var y = (int)((point.Y - frame.Top) * factor);
        if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
        {
            Fail($"{what}: ({x}, {y}) is outside the image, {image.Width}×{image.Height}");
            return;
        }
        var pixels = image.Pixels;
        var i = ((y * image.Width) + x) * 4;
        var (r, g, b, a) = (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
        var near = Close(r, expected.R) && Close(g, expected.G) && Close(b, expected.B) && a == 255;
        Check(near, $"{what}: ({r}, {g}, {b}, {a}) at ({x}, {y}), {expected} expected");
    }

    private static bool Close(byte channel, float expected) => Math.Abs(channel - (expected * 255)) <= 6;

    private static unsafe RECT FrameBounds(nint window)
    {
        RECT frame;
        if (Dwm.DwmGetWindowAttribute(window, Dwm.DWMWA_EXTENDED_FRAME_BOUNDS, &frame, (uint)sizeof(RECT)) < 0) _ = GetWindowRect(window, &frame);
        return frame;
    }
}
