using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// The app's notifications through the system's notification center (<see cref="INotifications"/>):
/// <c>UNUserNotificationCenter</c>, which serves only an app bundle with a bundle identifier
/// (<see cref="IsAvailable"/>); elsewhere it raises an Objective-C exception, which would end the process, so it is
/// never touched there.
/// </summary>
/// <remarks>
/// <para>
/// A delegate (<c>CisNotificationDelegate</c>) is the center's from the start of the run, before AppKit finishes
/// launching, so a response that launched the app reaches it; it has the system show the app's notifications while the
/// app is in front too (as a banner, in the list, with their sound), as the app posted them to be seen.
/// </para>
/// <para>
/// Buttons are offered through categories, which the center keeps for the whole app: each set of buttons a
/// notification has is a category named after it, registered the first time a notification has it.
/// </para>
/// <para>
/// The center answers on threads of its own: each answer is posted to the UI thread, where the task completes.
/// </para>
/// </remarks>
internal sealed unsafe class MacNotifications : INotifications
{
    // UNAuthorizationOptionBadge, Sound, Alert.
    private const nuint AuthorizationOptions = 1 | 2 | 4;

    // UNNotificationPresentationOptionSound, List, Banner.
    private const nuint PresentationOptions = (1 << 1) | (1 << 3) | (1 << 4);

    private const string DefaultActionIdentifier = "com.apple.UNNotificationDefaultActionIdentifier";

    private static readonly Lazy<ObjCClass> s_delegateClass = new(RegisterDelegate);

    private readonly MacPlatform _platform;
    private readonly nint _center;
    private nint _delegate;
    // The categories registered, by name (+1 references), all of which the center is given each time one is added.
    private readonly Dictionary<string, nint> _categories = new();

    private MacNotifications(MacPlatform platform, nint center)
    {
        _platform = platform;
        _center = center;
        _delegate = s_delegateClass.Value.CreateInstance(this);
        Msg.SendVoid(center, Sel.Get("setDelegate:"), _delegate);
    }

    /// <summary>
    /// Whether the process is an app bundle with a bundle identifier, which the notification center requires: run from
    /// its <c>.app</c> folder, not as a bare executable (<c>dotnet run</c>), whose bundle has neither.
    /// </summary>
    public static bool IsAvailable()
    {
        using var pool = AutoreleasePool.Push();
        var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle"));
        if (bundle == 0) return false;
        var identifier = Msg.Send(bundle, Sel.Get("bundleIdentifier"));
        if (identifier == 0 || NSString.ToManaged(identifier).Length == 0) return false;
        var path = Msg.Send(bundle, Sel.Get("bundlePath"));
        return path != 0 && NSString.ToManaged(path).EndsWith(".app", StringComparison.Ordinal);
    }

    /// <summary>The app's notifications, with the delegate in place; null where the process can't have any (<see cref="IsAvailable"/>).</summary>
    public static MacNotifications? Start(MacPlatform platform)
    {
        if (!IsAvailable()) return null;
        Frameworks.EnsureUserNotificationsLoaded();
        var center = Msg.Send(ObjCRuntime.GetClass("UNUserNotificationCenter"), Sel.Get("currentNotificationCenter"));
        return center == 0 ? null : new MacNotifications(platform, center);
    }

    /// <summary>The run ended: the center has no delegate of the app's any more, and the categories are let go.</summary>
    public void Stop()
    {
        if (_delegate == 0) return;
        Msg.SendVoid(_center, Sel.Get("setDelegate:"), 0);
        s_delegateClass.Value.ClearPeer(_delegate);
        ObjCRuntime.objc_release(_delegate);
        _delegate = 0;
        foreach (var category in _categories.Values) ObjCRuntime.objc_release(category);
        _categories.Clear();
    }

    private Dispatcher Dispatcher => _platform.Dispatcher;

    public Task<NotificationAccess> GetAccessAsync()
    {
        Dispatcher.VerifyAccess();
        var pending = new Pending<NotificationAccess>(Dispatcher);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&SettingsRead, pending);
        try
        {
            Msg.SendVoid(_center, Sel.Get("getNotificationSettingsWithCompletionHandler:"), block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        return pending.Task;
    }

    public Task<NotificationAccess> RequestAccessAsync()
    {
        Dispatcher.VerifyAccess();
        var pending = new Pending<NotificationAccess>(Dispatcher);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, byte, nint, void>)&AccessAnswered, pending);
        try
        {
            ((delegate* unmanaged<nint, nint, nuint, nint, void>)Msg.Handle)(_center, Sel.Get("requestAuthorizationWithOptions:completionHandler:"),
                AuthorizationOptions, block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        return pending.Task;
    }

    public Task PostAsync(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var content = Msg.Send(Msg.Send(ObjCRuntime.GetClass("UNMutableNotificationContent"), Sel.Get("alloc")), Sel.Get("init"));
        try
        {
            Msg.SendVoid(content, Sel.Get("setTitle:"), NSString.Create(notification.Title));
            if (notification.Subtitle.Length > 0) Msg.SendVoid(content, Sel.Get("setSubtitle:"), NSString.Create(notification.Subtitle));
            Msg.SendVoid(content, Sel.Get("setBody:"), NSString.Create(notification.Body));
            if (notification.Group.Length > 0) Msg.SendVoid(content, Sel.Get("setThreadIdentifier:"), NSString.Create(notification.Group));
            if (notification.PlaysSound)
            {
                Msg.SendVoid(content, Sel.Get("setSound:"), Msg.Send(ObjCRuntime.GetClass("UNNotificationSound"), Sel.Get("defaultSound")));
            }
            if (notification.Actions.Count > 0) Msg.SendVoid(content, Sel.Get("setCategoryIdentifier:"), NSString.Create(CategoryFor(notification.Actions)));
            nint trigger = 0;
            if (notification.DeliverAt is { } at)
            {
                var seconds = (at - Dispatcher.Time.GetUtcNow()).TotalSeconds;
                // A time past, or all but now, shows it at once; the center refuses an interval that isn't positive.
                if (seconds >= 1)
                {
                    trigger = ((delegate* unmanaged<nint, nint, double, byte, nint>)Msg.Handle)(ObjCRuntime.GetClass("UNTimeIntervalNotificationTrigger"),
                        Sel.Get("triggerWithTimeInterval:repeats:"), seconds, 0);
                }
            }
            var request = Msg.Send(ObjCRuntime.GetClass("UNNotificationRequest"), Sel.Get("requestWithIdentifier:content:trigger:"),
                NSString.Create(notification.Id), content, trigger);
            var pending = new Pending<bool>(Dispatcher);
            var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Added, pending);
            try
            {
                Msg.SendVoid(_center, Sel.Get("addNotificationRequest:withCompletionHandler:"), request, block);
            }
            finally
            {
                EscapingBlock.Release(block);
            }
            return pending.Task;
        }
        finally
        {
            ObjCRuntime.objc_release(content);
        }
    }

    public void Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var ids = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), NSString.Create(id));
        Msg.SendVoid(_center, Sel.Get("removePendingNotificationRequestsWithIdentifiers:"), ids);
        Msg.SendVoid(_center, Sel.Get("removeDeliveredNotificationsWithIdentifiers:"), ids);
    }

    /// <summary>
    /// The category offering <paramref name="actions"/>, named after them, registered with the center the first time:
    /// every action brings the app forward (the app is told of it as it is of a press on the notification).
    /// </summary>
    private string CategoryFor(IReadOnlyList<NotificationAction> actions)
    {
        var name = new StringBuilder("cis");
        foreach (var action in actions) name.Append('|').Append(action.Id).Append('=').Append(action.Title).Append(action.IsDestructive ? "!" : "");
        var key = name.ToString();
        if (_categories.ContainsKey(key)) return key;
        using var pool = AutoreleasePool.Push();
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        foreach (var action in actions)
        {
            // UNNotificationActionOptionForeground, and Destructive.
            nuint options = 4 | (action.IsDestructive ? 2u : 0u);
            var made = ((delegate* unmanaged<nint, nint, nint, nint, nuint, nint>)Msg.Handle)(ObjCRuntime.GetClass("UNNotificationAction"),
                Sel.Get("actionWithIdentifier:title:options:"), NSString.Create(action.Id), NSString.Create(action.Title), options);
            Msg.SendVoid(array, Sel.Get("addObject:"), made);
        }
        var empty = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("array"));
        var category = ((delegate* unmanaged<nint, nint, nint, nint, nint, nuint, nint>)Msg.Handle)(ObjCRuntime.GetClass("UNNotificationCategory"),
            Sel.Get("categoryWithIdentifier:actions:intentIdentifiers:options:"), NSString.Create(key), array, empty, 0);
        _categories[key] = ObjCRuntime.objc_retain(category);
        var set = Msg.Send(ObjCRuntime.GetClass("NSMutableSet"), Sel.Get("set"));
        foreach (var registered in _categories.Values) Msg.SendVoid(set, Sel.Get("addObject:"), registered);
        Msg.SendVoid(_center, Sel.Get("setNotificationCategories:"), set);
        return key;
    }

    /// <summary>An answer the center gives on a thread of its own, completed on the UI thread.</summary>
    private sealed class Pending<T>(Dispatcher dispatcher)
    {
        private readonly TaskCompletionSource<T> _source = new();

        public Task<T> Task => _source.Task;

        public void Complete(T value) => dispatcher.Post(() => _source.TrySetResult(value));

        public void Fail(Exception exception) => dispatcher.Post(() => _source.TrySetException(exception));
    }

    private static NotificationAccess AccessOf(nint status) => status switch
    {
        // UNAuthorizationStatusNotDetermined, Denied; Authorized, Provisional and Ephemeral all let the app post.
        0 => NotificationAccess.NotDetermined,
        1 => NotificationAccess.Denied,
        _ => NotificationAccess.Granted,
    };

    [UnmanagedCallersOnly]
    private static void SettingsRead(nint block, nint settings)
    {
        try
        {
            var pending = (Pending<NotificationAccess>)EscapingBlock.GetTarget(block);
            pending.Complete(settings == 0 ? NotificationAccess.NotDetermined : AccessOf(Msg.Send(settings, Sel.Get("authorizationStatus"))));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void AccessAnswered(nint block, byte granted, nint error)
    {
        try
        {
            var pending = (Pending<NotificationAccess>)EscapingBlock.GetTarget(block);
            pending.Complete(granted != 0 ? NotificationAccess.Granted : NotificationAccess.Denied);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Added(nint block, nint error)
    {
        try
        {
            var pending = (Pending<bool>)EscapingBlock.GetTarget(block);
            if (error == 0)
            {
                pending.Complete(true);
                return;
            }
            var description = NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));
            pending.Fail(new InvalidOperationException($"The system didn't take the notification: {description}"));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    // ---- the delegate ---------------------------------------------------------------------------------------

    private static ObjCClass RegisterDelegate()
    {
        Frameworks.EnsureUserNotificationsLoaded();
        return new ObjCClassBuilder("CisNotificationDelegate", "NSObject")
            .AddProtocol("UNUserNotificationCenterDelegate")
            .AddMethod("userNotificationCenter:willPresentNotification:withCompletionHandler:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&WillPresent, "v@:@@@?")
            .AddMethod("userNotificationCenter:didReceiveNotificationResponse:withCompletionHandler:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DidReceive, "v@:@@@?")
            .Register();
    }

    /// <summary>A notification of the app's is to show while the app is in front: it shows as it would otherwise.</summary>
    [UnmanagedCallersOnly]
    private static void WillPresent(nint self, nint cmd, nint center, nint notification, nint completion)
    {
        try
        {
            BlockInvoke.Call(completion, PresentationOptions);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>The user pressed a notification of the app's, or one of its buttons: the app is told on the UI thread.</summary>
    [UnmanagedCallersOnly]
    private static void DidReceive(nint self, nint cmd, nint center, nint response, nint completion)
    {
        try
        {
            if (s_delegateClass.Value.GetPeer<MacNotifications>(self) is { } notifications)
            {
                var request = Msg.Send(Msg.Send(response, Sel.Get("notification")), Sel.Get("request"));
                var id = NSString.ToManaged(Msg.Send(request, Sel.Get("identifier")));
                var action = NSString.ToManaged(Msg.Send(response, Sel.Get("actionIdentifier")));
                notifications._platform.PostNotificationResponse(new NotificationResponse(id, action == DefaultActionIdentifier ? null : action));
            }
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        finally
        {
            BlockInvoke.Call(completion);
        }
    }
}
