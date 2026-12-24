using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Cryptography;
using System.Text;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Toasts;

namespace Cis.Platform.Windows;

/// <summary>
/// The app's notifications as Windows toasts (<c>Windows.UI.Notifications</c>), under its user model id, made and
/// removed on a thread of its own in the order they are asked: the notification platform is a service each call goes to,
/// which is no frame's to wait for. Tasks complete on the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// A toast is identified by a tag made from the notification's id (<see cref="TagOf"/>: a hash, as an id may be longer
/// than the 63 characters a scheduled toast's tag holds) in one group of the app's (<see cref="ToastGroup"/>): posting
/// another with the same id first takes the earlier off the schedule and out of the notification center, which a toast
/// of the same tag doesn't do to a scheduled one, and <see cref="Remove"/> does both. <see cref="Notification.Group"/>
/// isn't the toast's group: Windows doesn't stack a group's toasts, and removing by id from a later run couldn't know it.
/// </para>
/// <para>
/// The notification's id and the button's travel in the toast's arguments (<see cref="ArgumentsOf"/>), which Windows
/// gives the app's activator when the user responds (<see cref="WinNotificationActivator"/>), even in a later run.
/// That the user closed one is told only by the toast itself, so each shown at once is held until it is dismissed,
/// removed or replaced (<see cref="_showing"/>); Windows has nothing to say of one cleared from the notification center.
/// </para>
/// <para>
/// Windows never asks the user: the app's toasts show unless the user (or a policy) turned them off, so access is never
/// <see cref="NotificationAccess.NotDetermined"/> and asking for it gives what it is.
/// </para>
/// </remarks>
internal sealed unsafe class WinNotifications : INotifications
{
    /// <summary>The group every toast of the app is in (a toast's identity is its tag and group).</summary>
    internal const string ToastGroup = "cis";

    /// <summary>What the arguments of the app's toasts start with.</summary>
    internal const string ArgumentsPrefix = "cis-notification:";

    /// <summary>The most buttons a toast shows.</summary>
    internal const int MaxActions = 5;

    private readonly string _appId;
    private readonly Action<Action> _post;
    // The work asked, in order, and whether the worker should end once it is done: guarded by the queue's monitor.
    private readonly Queue<Action> _work = new();
    private bool _stopping;
    private readonly Thread _thread;
    // The worker's own; made on its thread at first use.
    private IToastNotifier* _notifier;
    private IToastNotificationHistory* _history;
    private IToastNotificationHistory2* _history2;
    private IToastNotificationFactory* _toastFactory;
    private IScheduledToastNotificationFactory* _scheduledFactory;
    private volatile string? _lastFailure;
    // The toasts shown whose dismissal is still to hear, by tag: the worker's own, each a reference it holds.
    private readonly Dictionary<string, nint> _showing = new(StringComparer.Ordinal);
    private readonly Action<string>? _dismissed;

    /// <param name="appId">The app's user model id, whose toasts these are.</param>
    /// <param name="post">Runs an action on the UI thread, where the tasks complete.</param>
    /// <param name="dismissed">Told on the UI thread the id of a notification the user closed.</param>
    internal WinNotifications(string appId, Action<Action> post, Action<string>? dismissed = null)
    {
        _appId = appId;
        _post = post;
        _dismissed = dismissed;
        _thread = new Thread(Work) { IsBackground = true, Name = "Cis notifications" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>The app's user model id.</summary>
    internal string AppId => _appId;

    /// <summary>The last failure of a call to the notification platform that no task carried (a removal), for the tests and the log; null while none failed.</summary>
    internal string? LastFailure => _lastFailure;

    public Task<NotificationAccess> GetAccessAsync() => Run(ReadAccess);

    /// <inheritdoc/>
    /// <remarks>Windows doesn't ask: what the user's settings say now.</remarks>
    public Task<NotificationAccess> RequestAccessAsync() => Run(ReadAccess);

    public Task PostAsync(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        notification.Validate();
        var xml = XmlOf(notification, HasUrgentToasts);
        var id = notification.Id;
        var quiet = notification.Urgency == NotificationUrgency.Low;
        var tag = TagOf(notification.Id);
        var at = notification.DeliverAt;
        return Run(() =>
        {
            RemoveTag(tag);
            // A time past (or about to be by the time the service has it) shows at once: the schedule refuses one past.
            if (at is { } time && time > DateTimeOffset.Now.AddSeconds(1)) Schedule(xml, tag, time, quiet);
            else Show(xml, tag, id, quiet);
            return true;
        });
    }

    public void Remove(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        var tag = TagOf(id);
        Enqueue(() =>
        {
            try
            {
                RemoveTag(tag);
            }
            catch (WindowsException e)
            {
                _lastFailure = e.Message;
            }
        });
    }

    /// <summary>The tags of the app's toasts still to show (for the tests).</summary>
    internal Task<IReadOnlyList<string>> ScheduledTags() => Run(() => (IReadOnlyList<string>)[.. Scheduled().Select(s => s.Tag)]);

    /// <summary>The tags of the app's toasts the notification center shows (for the tests).</summary>
    internal Task<IReadOnlyList<string>> ShownTags() => Run(() => (IReadOnlyList<string>)[.. Shown()]);

    /// <summary>Takes every toast of the app off the schedule and out of the notification center (for the tests, which leave none behind).</summary>
    internal Task Clear() => Run(() =>
    {
        foreach (var (toast, _) in Scheduled()) RemoveScheduled(toast);
        using var appId = new HString(_appId);
        Com.ThrowIfFailed(History->Clear(appId.Handle), "IToastNotificationHistory::Clear");
        return true;
    });

    /// <summary>Finishes what it was asked, then ends its thread (waiting at most a few seconds for the service); what is asked later fails.</summary>
    internal void Stop()
    {
        lock (_work)
        {
            if (_stopping) return;
            _stopping = true;
            Monitor.PulseAll(_work);
        }
        _ = _thread.Join(TimeSpan.FromSeconds(5));
    }

    // ---- what a toast is ---------------------------------------------------------------------------------------

    /// <summary>The tag of the toast of the notification <paramref name="id"/>: 16 hexadecimal digits of its SHA-256.</summary>
    internal static string TagOf(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)), 0, 8);

    /// <summary>Whether this Windows has urgent toasts, which show through Do Not Disturb where the user lets them (Windows 11 from build 22546).</summary>
    private static bool HasUrgentToasts => Environment.OSVersion.Version.Build >= 22546;

    /// <summary>The id of a toast's field, by which Windows gives what was typed in it.</summary>
    internal const string ReplyInput = "reply";

    /// <summary>The arguments of the button that sends what is typed in a notification's field: its own, marked as the answer's.</summary>
    internal static string ReplyArgumentsOf(string id, NotificationReply reply) => ArgumentsOf(id, reply.Id) + "&r=1";

    /// <summary>The arguments a toast (or its button <paramref name="actionId"/>) gives the app's activator when the user presses it.</summary>
    internal static string ArgumentsOf(string id, string? actionId) =>
        actionId is null ? $"{ArgumentsPrefix}n={Uri.EscapeDataString(id)}" : $"{ArgumentsPrefix}n={Uri.EscapeDataString(id)}&a={Uri.EscapeDataString(actionId)}";

    /// <summary>
    /// The response the arguments of one of the app's toasts say (<see cref="ArgumentsOf"/>); null for arguments that
    /// aren't such. <paramref name="typed"/> is what the toast's field held, given with whichever button was pressed: it
    /// is the response's text only for the one that sends it.
    /// </summary>
    internal static NotificationResponse? ResponseOf(string? arguments, string? typed = null)
    {
        if (arguments is null || !arguments.StartsWith(ArgumentsPrefix, StringComparison.Ordinal)) return null;
        string? id = null;
        string? action = null;
        var replies = false;
        foreach (var part in arguments[ArgumentsPrefix.Length..].Split('&'))
        {
            if (part.StartsWith("n=", StringComparison.Ordinal)) id = Uri.UnescapeDataString(part[2..]);
            else if (part.StartsWith("a=", StringComparison.Ordinal)) action = Uri.UnescapeDataString(part[2..]);
            else if (part == "r=1") replies = true;
            else return null;
        }
        return string.IsNullOrEmpty(id) ? null : new NotificationResponse(id, action, replies ? typed ?? "" : null);
    }

    /// <summary>
    /// The toast of <paramref name="notification"/> as Windows reads it: the generic template's lines (title, subtitle,
    /// body) and picture, its field with the button beside it that sends what is typed, its first buttons (a destructive
    /// one in the system's critical style; <see cref="MaxActions"/> in all), and silence unless it plays a sound, as a
    /// toast plays the default one otherwise. One of high urgency is urgent where <paramref name="hasUrgent"/> says Windows
    /// has such.
    /// </summary>
    internal static string XmlOf(Notification notification, bool hasUrgent = false)
    {
        var reply = notification.Reply;
        var actions = notification.Actions.Take(reply is null ? MaxActions : MaxActions - 1).ToList();
        var xml = new StringBuilder();
        xml.Append("<toast launch=\"").Append(Escape(ArgumentsOf(notification.Id, null))).Append('"');
        if (actions.Exists(a => a.IsDestructive)) xml.Append(" useButtonStyle=\"true\"");
        if (hasUrgent && notification.Urgency == NotificationUrgency.High) xml.Append(" scenario=\"urgent\"");
        xml.Append("><visual><binding template=\"ToastGeneric\">");
        xml.Append("<text>").Append(Escape(notification.Title)).Append("</text>");
        if (notification.Subtitle.Length > 0) xml.Append("<text>").Append(Escape(notification.Subtitle)).Append("</text>");
        if (notification.Body.Length > 0) xml.Append("<text>").Append(Escape(notification.Body)).Append("</text>");
        if (notification.ImagePath is { } image) xml.Append("<image src=\"").Append(Escape(new Uri(image).AbsoluteUri)).Append("\"/>");
        xml.Append("</binding></visual>");
        if (actions.Count > 0 || reply is not null)
        {
            xml.Append("<actions>");
            if (reply is not null)
            {
                xml.Append("<input id=\"").Append(ReplyInput).Append("\" type=\"text\"");
                if (reply.Placeholder.Length > 0) xml.Append(" placeHolderContent=\"").Append(Escape(reply.Placeholder)).Append('"');
                xml.Append("/><action content=\"").Append(Escape(reply.Title)).Append("\" arguments=\"")
                    .Append(Escape(ReplyArgumentsOf(notification.Id, reply))).Append("\" activationType=\"foreground\" hint-inputId=\"").Append(ReplyInput).Append("\"/>");
            }
            foreach (var action in actions)
            {
                xml.Append("<action content=\"").Append(Escape(action.Title)).Append("\" arguments=\"")
                    .Append(Escape(ArgumentsOf(notification.Id, action.Id))).Append("\" activationType=\"foreground\"");
                if (action.IsDestructive) xml.Append(" hint-buttonStyle=\"Critical\"");
                xml.Append("/>");
            }
            xml.Append("</actions>");
        }
        if (!notification.PlaysSound || notification.Urgency == NotificationUrgency.Low) xml.Append("<audio silent=\"true\"/>");
        return xml.Append("</toast>").ToString();
    }

    /// <summary><paramref name="text"/> as XML text or an attribute's value (in quotation marks).</summary>
    private static string Escape(string text)
    {
        if (text.AsSpan().IndexOfAny("&<>\"'") < 0 && !HasControl(text)) return text;
        var escaped = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            _ = c switch
            {
                '&' => escaped.Append("&amp;"),
                '<' => escaped.Append("&lt;"),
                '>' => escaped.Append("&gt;"),
                '"' => escaped.Append("&quot;"),
                '\'' => escaped.Append("&apos;"),
                // XML 1.0 has no other control characters; a line break or tab stays as a character reference.
                '\n' or '\r' or '\t' => escaped.Append("&#").Append((int)c).Append(';'),
                < ' ' => escaped,
                _ => escaped.Append(c),
            };
        }
        return escaped.ToString();
    }

    private static bool HasControl(string text)
    {
        foreach (var c in text)
        {
            if (c < ' ') return true;
        }
        return false;
    }

    // ---- the worker --------------------------------------------------------------------------------------------

    private Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = Enqueue(() =>
        {
            T result;
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                var failure = e is WindowsException ? new InvalidOperationException($"Windows refused the notification: {e.Message}", e) : e;
                _post(() => done.SetException(failure));
                return;
            }
            _post(() => done.SetResult(result));
        });
        if (!queued) done.SetException(new InvalidOperationException("The platform stopped: notifications are no longer posted."));
        return done.Task;
    }

    private bool Enqueue(Action work)
    {
        lock (_work)
        {
            if (_stopping) return false;
            _work.Enqueue(work);
            Monitor.PulseAll(_work);
            return true;
        }
    }

    /// <summary>The next work asked; null once stopping with none left.</summary>
    private Action? Next()
    {
        lock (_work)
        {
            while (_work.Count == 0 && !_stopping) Monitor.Wait(_work);
            return _work.Count > 0 ? _work.Dequeue() : null;
        }
    }

    private void Work()
    {
        try
        {
            while (Next() is { } work) work();
        }
        finally
        {
            foreach (var toast in _showing.Values) _ = ((IUnknown*)toast)->Release();
            _showing.Clear();
            Com.Release(ref _notifier);
            Com.Release(ref _history);
            Com.Release(ref _history2);
            Com.Release(ref _toastFactory);
            Com.Release(ref _scheduledFactory);
        }
    }

    private IToastNotifier* Notifier
    {
        get
        {
            if (_notifier is not null) return _notifier;
            var statics = Factory<IToastNotificationManagerStatics>(ManagerClass, IToastNotificationManagerStatics.Iid);
            try
            {
                using var appId = new HString(_appId);
                IToastNotifier* notifier;
                Com.ThrowIfFailed(statics->CreateToastNotifier(appId.Handle, &notifier), "IToastNotificationManagerStatics::CreateToastNotifier");
                return _notifier = notifier;
            }
            finally
            {
                Com.Release(ref statics);
            }
        }
    }

    private IToastNotificationHistory* History
    {
        get
        {
            if (_history is not null) return _history;
            var statics = Factory<IToastNotificationManagerStatics2>(ManagerClass, IToastNotificationManagerStatics2.Iid);
            try
            {
                IToastNotificationHistory* history;
                Com.ThrowIfFailed(statics->GetHistory(&history), "IToastNotificationManagerStatics2::get_History");
                _history = history;
                var iid = IToastNotificationHistory2.Iid;
                IToastNotificationHistory2* history2;
                Com.ThrowIfFailed(((IUnknown*)history)->QueryInterface(&iid, (void**)&history2), "QueryInterface (IToastNotificationHistory2)");
                _history2 = history2;
                return history;
            }
            finally
            {
                Com.Release(ref statics);
            }
        }
    }

    /// <summary>
    /// What the user's settings say of the app's toasts. Windows records the app's setting once it has shown one of its
    /// toasts: before that (registered or not) it answers ERROR_NOT_FOUND, and the toasts show, as every app's do until the
    /// user turns them off, so that is <see cref="NotificationAccess.Granted"/>.
    /// </summary>
    private NotificationAccess ReadAccess()
    {
        int setting;
        var hr = Notifier->GetSetting(&setting);
        if (hr == ErrorNotFound) return NotificationAccess.Granted;
        Com.ThrowIfFailed(hr, "IToastNotifier::get_Setting");
        return setting == NotificationSettingEnabled ? NotificationAccess.Granted : NotificationAccess.Denied;
    }

    /// <summary>HRESULT_FROM_WIN32(ERROR_NOT_FOUND).</summary>
    private const int ErrorNotFound = unchecked((int)0x80070490);

    /// <summary>An XML document of <paramref name="xml"/>, which the caller releases.</summary>
    private static IXmlDocument* Document(string xml)
    {
        var io = (IXmlDocumentIO*)Combase.Activate(XmlDocumentClass, IXmlDocumentIO.Iid);
        if (io is null) throw new WindowsException("The system has no XML document for a toast.", 0);
        try
        {
            using (var text = new HString(xml)) Com.ThrowIfFailed(io->LoadXml(text.Handle), "IXmlDocumentIO::LoadXml");
            var iid = IXmlDocument.Iid;
            IXmlDocument* document;
            Com.ThrowIfFailed(((IUnknown*)io)->QueryInterface(&iid, (void**)&document), "QueryInterface (IXmlDocument)");
            return document;
        }
        finally
        {
            Com.Release(ref io);
        }
    }

    private void Show(string xml, string tag, string id, bool quiet)
    {
        _toastFactory = _toastFactory is not null ? _toastFactory : Factory<IToastNotificationFactory>(ToastClass, IToastNotificationFactory.Iid);
        var document = Document(xml);
        IToastNotification* toast = null;
        IToastNotification2* identity = null;
        try
        {
            Com.ThrowIfFailed(_toastFactory->CreateToastNotification(document, &toast), "IToastNotificationFactory::CreateToastNotification");
            var iid = IToastNotification2.Iid;
            Com.ThrowIfFailed(((IUnknown*)toast)->QueryInterface(&iid, (void**)&identity), "QueryInterface (IToastNotification2)");
            using (var tagText = new HString(tag)) Com.ThrowIfFailed(identity->SetTag(tagText.Handle), "IToastNotification2::put_Tag");
            using (var group = new HString(ToastGroup)) Com.ThrowIfFailed(identity->SetGroup(group.Handle), "IToastNotification2::put_Group");
            if (quiet) Com.ThrowIfFailed(identity->SetSuppressPopup(1), "IToastNotification2::put_SuppressPopup");
            if (_dismissed is not null) HearDismissed(toast, tag, id);
            Com.ThrowIfFailed(Notifier->Show(toast), "IToastNotifier::Show");
            _ = ((IUnknown*)toast)->AddRef();
            _showing[tag] = (nint)toast;
        }
        finally
        {
            Com.Release(ref identity);
            Com.Release(ref toast);
            Com.Release(ref document);
        }
    }

    /// <summary>
    /// Has <paramref name="toast"/> say when it goes: the user closing it is told, and however it goes, the worker lets it
    /// go. Windows calls on a thread of its own.
    /// </summary>
    private void HearDismissed(IToastNotification* toast, string tag, string id)
    {
        var shown = (nint)toast;
        var handler = ComObjects.InterfaceOf<IToastDismissedHandler>(new ToastDismissedHandler(byUser =>
        {
            _ = Enqueue(() =>
            {
                // Another may show under the tag by now.
                if (_showing.TryGetValue(tag, out var showing) && showing == shown) LetGo(tag);
            });
            if (byUser) _post(() => _dismissed!(id));
        }));
        try
        {
            long token;
            Com.ThrowIfFailed(toast->AddDismissed(handler, &token), "IToastNotification::add_Dismissed");
        }
        finally
        {
            _ = ((IUnknown*)handler)->Release();
        }
    }

    private void LetGo(string tag)
    {
        if (_showing.Remove(tag, out var toast)) _ = ((IUnknown*)toast)->Release();
    }

    private void Schedule(string xml, string tag, DateTimeOffset at, bool quiet)
    {
        _scheduledFactory = _scheduledFactory is not null ? _scheduledFactory : Factory<IScheduledToastNotificationFactory>(ScheduledToastClass, IScheduledToastNotificationFactory.Iid);
        var document = Document(xml);
        IScheduledToastNotification* toast = null;
        IScheduledToastNotification2* identity = null;
        try
        {
            Com.ThrowIfFailed(_scheduledFactory->CreateScheduledToastNotification(document, DateTimeOf(at), &toast), "IScheduledToastNotificationFactory::CreateScheduledToastNotification");
            var iid = IScheduledToastNotification2.Iid;
            Com.ThrowIfFailed(((IUnknown*)toast)->QueryInterface(&iid, (void**)&identity), "QueryInterface (IScheduledToastNotification2)");
            using (var tagText = new HString(tag)) Com.ThrowIfFailed(identity->SetTag(tagText.Handle), "IScheduledToastNotification2::put_Tag");
            using (var group = new HString(ToastGroup)) Com.ThrowIfFailed(identity->SetGroup(group.Handle), "IScheduledToastNotification2::put_Group");
            if (quiet) Com.ThrowIfFailed(identity->SetSuppressPopup(1), "IScheduledToastNotification2::put_SuppressPopup");
            Com.ThrowIfFailed(Notifier->AddToSchedule(toast), "IToastNotifier::AddToSchedule");
        }
        finally
        {
            Com.Release(ref identity);
            Com.Release(ref toast);
            Com.Release(ref document);
        }
    }

    /// <summary>Takes the app's toasts of <paramref name="tag"/> off the schedule and out of the notification center.</summary>
    private void RemoveTag(string tag)
    {
        LetGo(tag);
        foreach (var (toast, scheduledTag) in Scheduled())
        {
            if (scheduledTag == tag) RemoveScheduled(toast);
            else _ = ((IUnknown*)toast)->Release();
        }
        using var tagText = new HString(tag);
        using var group = new HString(ToastGroup);
        using var appId = new HString(_appId);
        Com.ThrowIfFailed(History->Remove(tagText.Handle, group.Handle, appId.Handle), "IToastNotificationHistory::Remove");
    }

    /// <summary>Takes <paramref name="toast"/> off the schedule and releases it.</summary>
    private void RemoveScheduled(nint toast)
    {
        var scheduled = (IScheduledToastNotification*)toast;
        try
        {
            Com.ThrowIfFailed(Notifier->RemoveFromSchedule(scheduled), "IToastNotifier::RemoveFromSchedule");
        }
        finally
        {
            Com.Release(ref scheduled);
        }
    }

    /// <summary>The app's toasts still to show, each a reference the caller releases (or removes), with its tag.</summary>
    private List<(nint Toast, string Tag)> Scheduled()
    {
        IVectorView* list;
        Com.ThrowIfFailed(Notifier->GetScheduledToastNotifications(&list), "IToastNotifier::GetScheduledToastNotifications");
        var scheduled = new List<(nint, string)>();
        try
        {
            uint count;
            Com.ThrowIfFailed(list->GetSize(&count), "IVectorView::get_Size");
            var iid = IScheduledToastNotification2.Iid;
            for (var i = 0u; i < count; i++)
            {
                void* item;
                Com.ThrowIfFailed(list->GetAt(i, &item), "IVectorView::GetAt");
                IScheduledToastNotification2* identity = null;
                nint tag = 0;
                if (((IUnknown*)item)->QueryInterface(&iid, (void**)&identity) >= 0) _ = identity->GetTag(&tag);
                Com.Release(ref identity);
                scheduled.Add(((nint)item, TakeString(tag)));
            }
        }
        finally
        {
            Com.Release(ref list);
        }
        return scheduled;
    }

    /// <summary>The tags of the app's toasts the notification center shows.</summary>
    private List<string> Shown()
    {
        _ = History;
        IVectorView* list;
        using (var appId = new HString(_appId)) Com.ThrowIfFailed(_history2->GetHistory(appId.Handle, &list), "IToastNotificationHistory2::GetHistory");
        var tags = new List<string>();
        try
        {
            uint count;
            Com.ThrowIfFailed(list->GetSize(&count), "IVectorView::get_Size");
            var iid = IToastNotification2.Iid;
            for (var i = 0u; i < count; i++)
            {
                void* item;
                Com.ThrowIfFailed(list->GetAt(i, &item), "IVectorView::GetAt");
                IToastNotification2* identity = null;
                nint tag = 0;
                if (((IUnknown*)item)->QueryInterface(&iid, (void**)&identity) >= 0) _ = identity->GetTag(&tag);
                Com.Release(ref identity);
                _ = ((IUnknown*)item)->Release();
                tags.Add(TakeString(tag));
            }
        }
        finally
        {
            Com.Release(ref list);
        }
        return tags;
    }
}

/// <summary>Hears a toast go (<c>TypedEventHandler&lt;ToastNotification, ToastDismissedEventArgs&gt;</c>, <see cref="IToastNotification.DismissedHandlerIid"/>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid(IToastNotification.DismissedHandlerIid)]
internal unsafe partial interface IToastDismissedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

/// <summary>Says a toast went, and whether the user closed it, on the thread the system tells it on.</summary>
[GeneratedComClass]
internal sealed unsafe partial class ToastDismissedHandler(Action<bool> dismissed) : IToastDismissedHandler, IAgileObject
{
    public int Invoke(void* sender, void* args)
    {
        var reason = -1;
        if (args is not null) _ = ((IToastDismissedEventArgs*)args)->GetReason(&reason);
        dismissed(reason == IToastDismissedEventArgs.UserCanceled);
        return Ole32.NOERROR;
    }
}
