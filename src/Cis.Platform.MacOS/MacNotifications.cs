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
/// Buttons and the reply field are offered through categories, which the center keeps for the whole app: each set of
/// them a notification has is a category named after it, registered the first time a notification has it. One without
/// any has a category too, as the center tells of a dismissal only where the category asks for it.
/// </para>
/// <para>
/// A picture is an attachment of a copy of the file: the center moves an attachment's file into its own store.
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

    // UNNotificationCategoryOptionCustomDismissAction: the delegate is told of a dismissal too.
    private const nuint TellsDismissals = 1;

    private const string DismissActionIdentifier = "com.apple.UNNotificationDismissActionIdentifier";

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
        notification.Validate();
        Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var content = Msg.Send(Msg.Send(ObjCRuntime.GetClass("UNMutableNotificationContent"), Sel.Get("alloc")), Sel.Get("init"));
        try
        {
            Msg.SendVoid(content, Sel.Get("setTitle:"), NSString.Create(notification.Title));
            if (notification.Subtitle.Length > 0) Msg.SendVoid(content, Sel.Get("setSubtitle:"), NSString.Create(notification.Subtitle));
            Msg.SendVoid(content, Sel.Get("setBody:"), NSString.Create(notification.Body));
            if (notification.Group.Length > 0) Msg.SendVoid(content, Sel.Get("setThreadIdentifier:"), NSString.Create(notification.Group));
            // UNNotificationInterruptionLevelPassive and TimeSensitive; active is a content's own.
            if (notification.Urgency != NotificationUrgency.Normal)
                Msg.SendVoid(content, Sel.Get("setInterruptionLevel:"), notification.Urgency == NotificationUrgency.Low ? 0 : 2);
            if (notification.PlaysSound && notification.Urgency != NotificationUrgency.Low)
            {
                Msg.SendVoid(content, Sel.Get("setSound:"), Msg.Send(ObjCRuntime.GetClass("UNNotificationSound"), Sel.Get("defaultSound")));
            }
            Msg.SendVoid(content, Sel.Get("setCategoryIdentifier:"), NSString.Create(CategoryFor(notification.Actions, notification.Reply)));
            var copy = notification.ImagePath is { } image ? AttachImage(content, image) : null;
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
            var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Added, new Adding(pending, copy));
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
    /// Attaches a copy of the picture at <paramref name="path"/> to <paramref name="content"/>, as the center moves the file it is
    /// given into its own store; the folder the copy is in, a new one only the user can open, or null when there is no
    /// picture the center takes there (said in the log).
    /// </summary>
    private static string? AttachImage(nint content, string path)
    {
        string? folder = null;
        string copy;
        try
        {
            folder = Directory.CreateTempSubdirectory("cis-notification-").FullName;
            // The center goes by the file's extension.
            copy = Path.Combine(folder, "picture" + Path.GetExtension(path));
            File.Copy(path, copy);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"cis: a notification's picture can't be read: {e.Message}");
            if (folder is not null) DeleteCopy(folder);
            return null;
        }
        nint error = 0;
        var url = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(copy));
        var attachment = ((delegate* unmanaged<nint, nint, nint, nint, nint, nint*, nint>)Msg.Handle)(ObjCRuntime.GetClass("UNNotificationAttachment"),
            Sel.Get("attachmentWithIdentifier:URL:options:error:"), NSString.Create(""), url, 0, &error);
        if (attachment == 0)
        {
            var why = error == 0 ? "" : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));
            Console.Error.WriteLine($"cis: the system doesn't take a notification's picture (\"{path}\"): {why}");
            DeleteCopy(folder);
            return null;
        }
        Msg.SendVoid(content, Sel.Get("setAttachments:"), Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), attachment));
        return folder;
    }

    private static void DeleteCopy(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In the temporary folder, which the system clears.
        }
    }

    /// <summary>A request the center was given: what waits for its answer, and the copy of its picture, which the center moves away if it takes the request.</summary>
    private sealed record Adding(Pending<bool> Pending, string? ImageFolder);

    /// <summary>
    /// The category offering <paramref name="reply"/> and <paramref name="actions"/>, named after them, registered with the
    /// center the first time: every button brings the app forward (the app is told of it as it is of a press on the
    /// notification), and an answer typed doesn't.
    /// </summary>
    private string CategoryFor(IReadOnlyList<NotificationAction> actions, NotificationReply? reply)
    {
        var name = new StringBuilder("cis");
        foreach (var action in actions) name.Append('|').Append(action.Id).Append('=').Append(action.Title).Append(action.IsDestructive ? "!" : "");
        if (reply is not null) name.Append("|reply|").Append(reply.Id).Append('=').Append(reply.Title).Append('=').Append(reply.Placeholder);
        var key = name.ToString();
        if (_categories.ContainsKey(key)) return key;
        using var pool = AutoreleasePool.Push();
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        if (reply is not null)
        {
            var field = ((delegate* unmanaged<nint, nint, nint, nint, nuint, nint, nint, nint>)Msg.Handle)(ObjCRuntime.GetClass("UNTextInputNotificationAction"),
                Sel.Get("actionWithIdentifier:title:options:textInputButtonTitle:textInputPlaceholder:"),
                NSString.Create(reply.Id), NSString.Create(reply.Title), 0, NSString.Create(reply.Title), NSString.Create(reply.Placeholder));
            Msg.SendVoid(array, Sel.Get("addObject:"), field);
        }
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
            Sel.Get("categoryWithIdentifier:actions:intentIdentifiers:options:"), NSString.Create(key), array, empty, TellsDismissals);
        _categories[key] = ObjCRuntime.objc_retain(category);
        var set = Msg.Send(ObjCRuntime.GetClass("NSMutableSet"), Sel.Get("set"));
        foreach (var registered in _categories.Values) Msg.SendVoid(set, Sel.Get("addObject:"), registered);
        Msg.SendVoid(_center, Sel.Get("setNotificationCategories:"), set);
        return key;
    }

    /// <summary>An answer the center gives on a thread of its own, completed on the UI thread.</summary>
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
            var (pending, imageFolder) = (Adding)EscapingBlock.GetTarget(block);
            if (imageFolder is not null) DeleteCopy(imageFolder);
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

    /// <summary>The user pressed a notification of the app's or one of its buttons, answered it, or dismissed it: the app is told on the UI thread.</summary>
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
                if (action == DismissActionIdentifier)
                {
                    notifications._platform.PostNotificationDismissed(id);
                }
                else
                {
                    var text = Msg.SendBool(response, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("UNTextInputNotificationResponse"))
                        ? NSString.ToManaged(Msg.Send(response, Sel.Get("userText"))) : null;
                    notifications._platform.PostNotificationResponse(new NotificationResponse(id, action == DefaultActionIdentifier ? null : action, text));
                }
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
