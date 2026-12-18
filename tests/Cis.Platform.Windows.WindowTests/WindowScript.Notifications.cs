using Cis.Interop.Windows;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Notifications as toasts: none from the platform under the dotnet host (no user model id of the app's); toasts shown,
/// scheduled, replaced and removed under an app id of the test's own, which nothing registers (so they show under the
/// id itself, and pressing one starts nothing); the activator a response comes through, served on the UI thread and
/// called by COM from another apartment, as the notification platform calls it, the response reaching the app there;
/// and none of the test's toasts left once the run is over.
/// </summary>
internal sealed partial class WindowScript
{
    private const string ToastAppId = "Cis.WindowTests.Toasts";

    private readonly List<(NotificationResponse Response, bool OnUiThread)> _notificationResponses = [];

    private async Task ToastNotifications()
    {
        Step("notifications");
        var platform = (WinPlatform)_platform!;
        Check(platform.Notifications is null, "the dotnet host's run has no notifications: Windows would show them under the host's id, and no response could come back");

        var toasts = new WinNotifications(ToastAppId, action => platform.Dispatcher.Post(action));
        try
        {
            var access = await toasts.GetAccessAsync();
            Check(access is NotificationAccess.Granted or NotificationAccess.Denied, $"access is what the user's settings say, never undetermined: {access}");
            Check(await toasts.RequestAccessAsync() == access, "asking gives what it is, as Windows never asks");
            if (access != NotificationAccess.Granted) NotChecked($"toasts showing: the user's settings don't let them ({access})");

            var shown = new Notification("now & <then>", "Window tests") { Body = "A toast of the window tests", Actions = [new("done", "Done"), new("delete", "Delete", IsDestructive: true)] };
            var shownTag = WinNotifications.TagOf(shown.Id);
            var posted = await Posted(toasts, shown);
            if (posted is { } refused)
            {
                NotChecked($"toasts: the notification platform refused one here ({refused})");
            }
            else if (access == NotificationAccess.Granted)
            {
                await UntilTags(toasts, shownTag, 1);
                var tags = await toasts.ShownTags();
                Check(tags.Count(t => t == shownTag) == 1, $"the toast shown is in the notification center, once: {string.Join(", ", tags)}");
                // Posted again with a time already past: shown at once, replacing the first.
                Check(await Posted(toasts, shown with { DeliverAt = DateTimeOffset.Now.AddMinutes(-5) }) is null, "one for a time past is posted");
                tags = await toasts.ShownTags();
                Check(tags.Count(t => t == shownTag) == 1, $"and shows at once, in the first's place: {string.Join(", ", tags)}");
                toasts.Remove(shown.Id);
                tags = await toasts.ShownTags();
                Check(!tags.Contains(shownTag), $"removed, it is gone from the notification center: {string.Join(", ", tags)}");
            }

            if (posted is null)
            {
                var later = new Notification("later", "Window tests later") { DeliverAt = DateTimeOffset.Now.AddHours(2), PlaysSound = true };
                var laterTag = WinNotifications.TagOf(later.Id);
                Check(await Posted(toasts, later) is null, "a toast for later is scheduled");
                Check(await Posted(toasts, later with { Body = "Later still", DeliverAt = DateTimeOffset.Now.AddHours(3) }) is null, "and again with the same id");
                var scheduled = await toasts.ScheduledTags();
                Check(scheduled.Count(t => t == laterTag) == 1, $"the second replaced the first on the schedule: {string.Join(", ", scheduled)}");
                toasts.Remove(later.Id);
                scheduled = await toasts.ScheduledTags();
                Check(!scheduled.Contains(laterTag), $"removed, it is off the schedule: {string.Join(", ", scheduled)}");
                Check(toasts.LastFailure is null, $"the removals failed nowhere: {toasts.LastFailure}");
            }
        }
        finally
        {
            await toasts.Clear();
            toasts.Stop();
        }
        Check(await Refused(toasts), "a stopped center posts nothing, saying why");

        await Activator(platform);
    }

    /// <summary>Null once <paramref name="notification"/> is posted; else what refused it.</summary>
    private static async Task<string?> Posted(WinNotifications toasts, Notification notification)
    {
        try
        {
            await toasts.PostAsync(notification);
            return null;
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    private static async Task<bool> Refused(WinNotifications toasts)
    {
        try
        {
            await toasts.PostAsync(new Notification("stopped", "Stopped"));
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>Waits a few seconds for the notification center to hold <paramref name="count"/> toasts of <paramref name="tag"/>.</summary>
    private static async Task UntilTags(WinNotifications toasts, string tag, int count)
    {
        for (var i = 0; i < 30; i++)
        {
            if ((await toasts.ShownTags()).Count(t => t == tag) == count) return;
            await Task.Delay(100);
        }
    }

    /// <summary>
    /// The activator: served on the UI thread, called through COM from a thread of another apartment with a toast's
    /// arguments and a button's; the responses reach the app on the UI thread, arguments that aren't the app's none,
    /// and once revoked COM has no such class.
    /// </summary>
    private async Task Activator(WinPlatform platform)
    {
        Step("notification activator");
        var classId = WinNotificationActivator.ClassIdOf(ToastAppId);
        Check(classId == WinNotificationActivator.ClassIdOf(ToastAppId) && classId != WinNotificationActivator.ClassIdOf(ToastAppId + ".Other"),
            $"the class id is the app id's, the same each time: {classId}");
        _notificationResponses.Clear();
        var served = WinNotificationActivator.Register(classId, platform.OnNotificationResponse);
        Check(served is not null, "the activator is served");
        if (served is null) return;
        try
        {
            var calls = await Task.Run(() => CallActivator(classId,
                [WinNotifications.ArgumentsOf("a & b", null), WinNotifications.ArgumentsOf("a & b", "done ✓"), "someone else's"]));
            Check(calls == "0, 0, 0", $"COM called the activator for each: {calls}");
            await Until(() => _notificationResponses.Count >= 2);
            await Frames(2);
            Check(_notificationResponses.Select(r => r.Response).SequenceEqual([new NotificationResponse("a & b", null), new NotificationResponse("a & b", "done ✓")]),
                $"the toast's and the button's responses reached the app, and nothing for arguments not its own: {string.Join(", ", _notificationResponses)}");
            Check(_notificationResponses.TrueForAll(r => r.OnUiThread), "on the UI thread");
        }
        finally
        {
            served.Dispose();
        }
        var after = await Task.Run(() => CallActivator(classId, [WinNotifications.ArgumentsOf("x", null)]));
        Check(after.StartsWith("no object", StringComparison.Ordinal), $"revoked, COM has no activator to call: {after}");
    }

    /// <summary>Makes the activator of <paramref name="classId"/> through COM, as the notification platform does, and calls it with each of <paramref name="arguments"/>; the results, or why there was no object.</summary>
    private static unsafe string CallActivator(Guid classId, string[] arguments)
    {
        var iid = Toasts.ActivationCallbackIid;
        void* callback;
        var hr = Ole32.CoCreateInstance(&classId, null, Toasts.CLSCTX_LOCAL_SERVER, &iid, &callback);
        if (hr < 0) return $"no object: 0x{hr:X8}";
        try
        {
            var results = new List<string>();
            foreach (var argument in arguments)
            {
                fixed (char* appId = ToastAppId, text = argument)
                {
                    var activate = (delegate* unmanaged[Stdcall, MemberFunction]<void*, char*, char*, NOTIFICATION_USER_INPUT_DATA*, uint, int>)(*(void***)callback)[3];
                    results.Add($"{activate(callback, appId, text, null, 0):X}");
                }
            }
            return string.Join(", ", results);
        }
        finally
        {
            _ = ((IUnknown*)callback)->Release();
        }
    }

    /// <summary>Checks, after the run, that none of the test's toasts is left shown or scheduled, and clears them if one is.</summary>
    private void CheckToastsGone()
    {
        var toasts = new WinNotifications(ToastAppId, action => action());
        try
        {
            var shown = toasts.ShownTags().GetAwaiter().GetResult();
            var scheduled = toasts.ScheduledTags().GetAwaiter().GetResult();
            Check(shown.Count == 0 && scheduled.Count == 0, $"no toast of the test's is left: {shown.Count} shown, {scheduled.Count} scheduled");
            if (shown.Count > 0 || scheduled.Count > 0) toasts.Clear().GetAwaiter().GetResult();
        }
        catch (InvalidOperationException e)
        {
            NotChecked($"no toast of the test's left: the notification platform refused ({e.Message})");
        }
        finally
        {
            toasts.Stop();
        }
    }
}
