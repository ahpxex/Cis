using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Screen capture, read only: without the permission it is refused before ScreenCaptureKit is asked (checked with a
    /// capture that reads the permission as not granted, whatever this Mac's is), and the permission reads as it did
    /// (nothing prompted the user). With it, the script's own window is captured once, kept in memory only, and checked
    /// to be drawn and of its size: nothing of the user's screen is captured or kept.
    /// </summary>
    private async Task ScreenCapture(MacView view)
    {
        Step("screen capture");
        if (_platform!.ScreenCapture is not { } capture)
        {
            Check(!OperatingSystem.IsMacOSVersionAtLeast(14), "from macOS 14, the platform captures the screen");
            return;
        }
        var permissions = _platform.Permissions!;
        var before = permissions.Status(PermissionKind.ScreenRecording);
        Check(capture.IsAllowed == (before == PermissionStatus.Granted), $"capture is allowed as the permission reads: {capture.IsAllowed}, {before}");

        // Refused without the permission, whatever this Mac's says: a capture that reads it as not granted.
        var refusing = new MacScreenCapture((MacPlatform)_platform, readsAllowed: () => false);
        var display = new CaptureDisplay("1", new Rect(0, 0, 100, 100), 1, "1", IsMain: true);
        Check(Refused(refusing.GetSourcesAsync()), "without the permission, listing what can be captured is refused at once");
        Check(Refused(refusing.CaptureAsync(display)), "and so is capturing an image");
        Check(Refused(refusing.StartRecordingAsync(display, null, _ => { })), "and recording");
        if (!capture.IsAllowed)
        {
            Check(Refused(capture.GetSourcesAsync()), "as this Mac's permission isn't granted, the platform's capture refuses too");
            Check(Refused(capture.CaptureAsync(display)), "an image too");
        }
        Check(permissions.Status(PermissionKind.ScreenRecording) == before,
            $"none of them asked the user: the permission still reads {permissions.Status(PermissionKind.ScreenRecording)}");
        // Not granted (as on a test machine), there is nothing more to check: what follows needs it.
        if (!capture.IsAllowed) return;

        // Only the script's own window, which is on screen only while it isn't covered or hidden.
        if (_hidden)
        {
            NotChecked("capturing the script's own window: it is hidden");
            return;
        }
        var listing = capture.GetSourcesAsync(includeOwnWindows: true);
        if (await Within(listing, "listing what can be captured") is not { } sources) return;
        Check(sources.Displays.Count > 0 && sources.Displays[0].IsMain, $"the main display is listed first: {sources.Displays.Count} displays");
        var number = ((uint)WindowNumber).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var own = sources.Windows.FirstOrDefault(w => w.Id == number);
        Check(own is { IsOwn: true, ProcessId: var pid } && pid == Environment.ProcessId, $"the script's window is listed as its own: {own}");
        if (own is null) return;
        var others = capture.GetSourcesAsync();
        if (await Within(others, "listing without the app's own windows") is { } withoutOwn)
            Check(withoutOwn.Windows.All(w => !w.IsOwn && w.Id != number), "unless asked, the app's own windows aren't listed");

        var frame = Msg.SendRect(view.Window, Sel.Get("frame"));
        Check(Math.Abs(own.Bounds.Width - frame.Width) < 1 && Math.Abs(own.Bounds.Height - frame.Height) < 1,
            $"its bounds are the window's frame: {own.Bounds}, {frame.Width}×{frame.Height}");
        var taken = capture.CaptureAsync(own);
        if (await Within(taken, "capturing the script's window") is not { } image) return;
        var scale = (float)Msg.SendDouble(view.Window, Sel.Get("backingScaleFactor"));
        var expectedWidth = (int)Math.Round(frame.Width * scale);
        var expectedHeight = (int)Math.Round(frame.Height * scale);
        Check(Math.Abs(image.Bitmap.Width - expectedWidth) <= 2 && Math.Abs(image.Bitmap.Height - expectedHeight) <= 2,
            $"the image is the window's size in pixels: {image.Bitmap.Width}×{image.Bitmap.Height}, {expectedWidth}×{expectedHeight}");
        Check(image.Scale == scale, $"at the window's scale: {image.Scale}, {scale}");
        Check(Drawn(image.Bitmap), "the image has the window's content, not nothing");
    }

    // A task the capture refused before anything was asked: already faulted, for the screen recording permission.
    private static bool Refused<T>(Task<T> task) =>
        task.IsFaulted && task.Exception!.InnerException is PermissionRequiredException { Permission: PermissionKind.ScreenRecording };

    // Whether any pixel is opaque.
    private static bool Drawn(Bitmap bitmap)
    {
        var pixels = bitmap.Pixels;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0) return true;
        }
        return false;
    }
}
