using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The Windows Runtime's toast notifications (<c>Windows.UI.Notifications</c>) and the XML document a toast is made
/// from, the COM activation that brings the user's response to an unpackaged app, and the executable's icon resources a
/// toast's icon file is made of. Slots as <c>Windows.UI.winmd</c> and <c>Windows.Data.winmd</c> order the methods
/// (overloads in their declared order), after <c>IInspectable</c>'s six.
/// </summary>
internal static unsafe partial class Toasts
{
    /// <summary>The runtime class whose statics make notifiers and give the notification history.</summary>
    public const string ManagerClass = "Windows.UI.Notifications.ToastNotificationManager";

    /// <summary>The runtime class of a toast shown now.</summary>
    public const string ToastClass = "Windows.UI.Notifications.ToastNotification";

    /// <summary>The runtime class of a toast shown at a time.</summary>
    public const string ScheduledToastClass = "Windows.UI.Notifications.ScheduledToastNotification";

    /// <summary>The runtime class of the XML document a toast is made from.</summary>
    public const string XmlDocumentClass = "Windows.Data.Xml.Dom.XmlDocument";

    /// <summary>Whether the user lets the app's toasts show (<c>NotificationSetting</c>): only this value does.</summary>
    public const int NotificationSettingEnabled = 0;

    /// <summary>The user turned the app's notifications off in Settings (<c>NotificationSetting.DisabledForApplication</c>).</summary>
    public const int NotificationSettingDisabledForApplication = 1;

    /// <summary>The user turned all notifications off (<c>DisabledForUser</c>).</summary>
    public const int NotificationSettingDisabledForUser = 2;

    /// <summary>A policy turned them off (<c>DisabledByGroupPolicy</c>).</summary>
    public const int NotificationSettingDisabledByGroupPolicy = 3;

    /// <summary>The app's manifest says it shows none (<c>DisabledByManifest</c>; a packaged app's).</summary>
    public const int NotificationSettingDisabledByManifest = 4;

    /// <summary>
    /// The activation factory of the runtime class named <paramref name="classId"/>, queried for <paramref name="iid"/>
    /// (a factory or statics interface), which the caller owns. The thread must be in a COM apartment.
    /// </summary>
    [LibraryImport("combase.dll")]
    public static partial int RoGetActivationFactory(nint classId, Guid* iid, void** factory);

    /// <summary>The characters of <paramref name="hstring"/> and their count; the runtime keeps them while the string lives.</summary>
    [LibraryImport("combase.dll")]
    public static partial char* WindowsGetStringRawBuffer(nint hstring, uint* length);

    /// <summary>The factory or statics <typeparamref name="T"/> (its <paramref name="iid"/>) of runtime class <paramref name="name"/>, which the caller owns.</summary>
    /// <exception cref="WindowsException">The system has no such class or interface.</exception>
    public static T* Factory<T>(string name, Guid iid)
        where T : unmanaged
    {
        using var classId = new HString(name);
        void* factory;
        Com.ThrowIfFailed(RoGetActivationFactory(classId.Handle, &iid, &factory), $"RoGetActivationFactory ({name})");
        return (T*)factory;
    }

    /// <summary>The text of <paramref name="hstring"/> (null: the empty string), and deletes it: an out HSTRING is the caller's.</summary>
    public static string TakeString(nint hstring)
    {
        if (hstring == 0) return "";
        try
        {
            uint length;
            var text = WindowsGetStringRawBuffer(hstring, &length);
            return new string(text, 0, (int)length);
        }
        finally
        {
            _ = Combase.WindowsDeleteString(hstring);
        }
    }

    /// <summary>A Windows Runtime <c>DateTime</c>: 100-nanosecond intervals since 1601-01-01 UTC, as a file time.</summary>
    public static long DateTimeOf(DateTimeOffset time) => time.UtcDateTime.ToFileTimeUtc();

    // ---- the user's response, by COM activation --------------------------------------------------------------

    /// <summary>
    /// The interface of the object COM asks for the user's response to a toast (<c>INotificationActivationCallback</c>,
    /// <c>NotificationActivationCallback.h</c>), on the class the app registers as its activator.
    /// </summary>
    public static Guid ActivationCallbackIid => new(0x53E31837, 0x6600, 0x4A81, 0x93, 0x95, 0x75, 0xCF, 0xFE, 0x74, 0x6F, 0x94);

    /// <summary>A class served by a process of its own (<c>CLSCTX_LOCAL_SERVER</c>), as the activator is.</summary>
    public const uint CLSCTX_LOCAL_SERVER = 0x4;

    /// <summary>One registration serves every client (<c>REGCLS_MULTIPLEUSE</c>).</summary>
    public const uint REGCLS_MULTIPLEUSE = 0x1;

    /// <summary>
    /// Makes <paramref name="factory"/> (an <c>IClassFactory</c>, which COM holds a reference to) the one COM asks for
    /// objects of <paramref name="clsid"/> in this process, until <see cref="CoRevokeClassObject"/> with the cookie.
    /// </summary>
    [LibraryImport("ole32.dll")]
    public static partial int CoRegisterClassObject(Guid* clsid, void* factory, uint context, uint flags, uint* cookie);

    [LibraryImport("ole32.dll")]
    public static partial int CoRevokeClassObject(uint cookie);

    // ---- an executable's icon --------------------------------------------------------------------------------

    /// <summary>Loads a file's resources only, running none of its code (<c>LOAD_LIBRARY_AS_DATAFILE</c>), and only for this (<c>LOAD_LIBRARY_AS_IMAGE_RESOURCE</c>).</summary>
    public const uint LOAD_LIBRARY_AS_DATAFILE = 0x2;

    public const uint LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;

    /// <summary>An icon's image (<c>RT_ICON</c>).</summary>
    public const nint RT_ICON = 3;

    /// <summary>An icon's directory of images (<c>RT_GROUP_ICON</c>).</summary>
    public const nint RT_GROUP_ICON = 14;

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint LoadLibraryExW(string fileName, nint reserved, uint flags);

    [LibraryImport("kernel32.dll")]
    public static partial int FreeLibrary(nint module);

    /// <summary>The names of <paramref name="module"/>'s resources of <paramref name="type"/>, in order, each given to <paramref name="callback"/> until it answers FALSE.</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "EnumResourceNamesW")]
    public static partial int EnumResourceNamesW(nint module, nint type, delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int> callback, nint param);

    [LibraryImport("kernel32.dll", EntryPoint = "FindResourceW")]
    public static partial nint FindResourceW(nint module, nint name, nint type);

    [LibraryImport("kernel32.dll")]
    public static partial nint LoadResource(nint module, nint resource);

    [LibraryImport("kernel32.dll")]
    public static partial void* LockResource(nint loaded);

    [LibraryImport("kernel32.dll")]
    public static partial uint SizeofResource(nint module, nint resource);
}

/// <summary>A key and value of what the user typed into a toast (<c>NOTIFICATION_USER_INPUT_DATA</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NOTIFICATION_USER_INPUT_DATA
{
    public char* Key;
    public char* Value;
}

/// <summary>A Windows Runtime string (HSTRING) made from a .NET one, deleted on dispose.</summary>
internal readonly unsafe struct HString : IDisposable
{
    public HString(string text)
    {
        nint handle;
        fixed (char* chars = text)
        {
            Com.ThrowIfFailed(Combase.WindowsCreateString(chars, (uint)text.Length, &handle), "WindowsCreateString");
        }
        Handle = handle;
    }

    public nint Handle { get; }

    public void Dispose()
    {
        if (Handle != 0) _ = Combase.WindowsDeleteString(Handle);
    }
}

/// <summary>The toast manager's statics (<c>IToastNotificationManagerStatics</c>).</summary>
internal unsafe struct IToastNotificationManagerStatics
{
    public static Guid Iid => new(0x50AC103F, 0xD235, 0x4598, 0xBB, 0xEF, 0x98, 0xFE, 0x4D, 0x1A, 0x3A, 0xD4);

    /// <summary>The notifier of the app whose user model id is <paramref name="appId"/>. Slot 7 (<c>CreateToastNotifierWithId</c>).</summary>
    public int CreateToastNotifier(nint appId, IToastNotifier** notifier) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotificationManagerStatics*, nint, IToastNotifier**, int>)Com.Slot(ref this, 7))(Com.This(ref this), appId, notifier);
}

/// <summary>The toast manager's statics, second version (<c>IToastNotificationManagerStatics2</c>).</summary>
internal unsafe struct IToastNotificationManagerStatics2
{
    public static Guid Iid => new(0x7AB93C52, 0x0E48, 0x4750, 0xBA, 0x9D, 0x1A, 0x41, 0x13, 0x98, 0x18, 0x47);

    /// <summary>The toasts the notification center keeps. Slot 6.</summary>
    public int GetHistory(IToastNotificationHistory** history) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotificationManagerStatics2*, IToastNotificationHistory**, int>)Com.Slot(ref this, 6))(Com.This(ref this), history);
}

/// <summary>An app's notifier (<c>IToastNotifier</c>).</summary>
internal unsafe struct IToastNotifier
{
    /// <summary>Shows a toast now. Slot 6.</summary>
    public int Show(IToastNotification* toast) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotifier*, IToastNotification*, int>)Com.Slot(ref this, 6))(Com.This(ref this), toast);

    /// <summary>Whether the user lets the app's toasts show (<c>NotificationSetting</c>, <see cref="Toasts.NotificationSettingEnabled"/>). Slot 8.</summary>
    public int GetSetting(int* setting) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotifier*, int*, int>)Com.Slot(ref this, 8))(Com.This(ref this), setting);

    /// <summary>Has the system show a toast at its time. Slot 9.</summary>
    public int AddToSchedule(IScheduledToastNotification* toast) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotifier*, IScheduledToastNotification*, int>)Com.Slot(ref this, 9))(Com.This(ref this), toast);

    /// <summary>Takes a toast off the schedule. Slot 10.</summary>
    public int RemoveFromSchedule(IScheduledToastNotification* toast) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotifier*, IScheduledToastNotification*, int>)Com.Slot(ref this, 10))(Com.This(ref this), toast);

    /// <summary>The app's toasts still to show, an <c>IVectorView</c> of <see cref="IScheduledToastNotification"/>. Slot 11.</summary>
    public int GetScheduledToastNotifications(IVectorView** toasts) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotifier*, IVectorView**, int>)Com.Slot(ref this, 11))(Com.This(ref this), toasts);
}

/// <summary>Makes toasts (<c>IToastNotificationFactory</c>).</summary>
internal unsafe struct IToastNotificationFactory
{
    public static Guid Iid => new(0x04124B20, 0x82C6, 0x4229, 0xB1, 0x09, 0xFD, 0x9E, 0xD4, 0x66, 0x2B, 0x53);

    /// <summary>A toast of <paramref name="content"/>. Slot 6.</summary>
    public int CreateToastNotification(IXmlDocument* content, IToastNotification** toast) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotificationFactory*, IXmlDocument*, IToastNotification**, int>)Com.Slot(ref this, 6))(Com.This(ref this), content, toast);
}

/// <summary>A toast (<c>IToastNotification</c>, its default interface); its tag and group are on <see cref="IToastNotification2"/>.</summary>
internal unsafe struct IToastNotification
{
    /// <summary><c>TypedEventHandler&lt;ToastNotification, ToastDismissedEventArgs&gt;</c>, the handler <see cref="AddDismissed"/> takes.</summary>
    public const string DismissedHandlerIid = "61C2402F-0ED0-5A18-AB69-59F4AA99A368";

    /// <summary>Hears the toast go without being pressed (<see cref="DismissedHandlerIid"/>): why is its <see cref="IToastDismissedEventArgs"/>. Slot 9.</summary>
    public int AddDismissed(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotification*, void*, long*, int>)Com.Slot(ref this, 9))(Com.This(ref this), handler, token);
}

/// <summary>Why a toast went (<c>IToastDismissedEventArgs</c>).</summary>
internal unsafe struct IToastDismissedEventArgs
{
    public static Guid Iid => new(0x3F89D935, 0xD9CB, 0x4538, 0xA0, 0xF0, 0xFF, 0xE7, 0x65, 0x99, 0x38, 0xF8);

    /// <summary>The user closed it (<c>ToastDismissalReason.UserCanceled</c>), rather than the app hiding it (1) or its time running out (2).</summary>
    public const int UserCanceled = 0;

    /// <summary>Slot 6.</summary>
    public int GetReason(int* reason) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastDismissedEventArgs*, int*, int>)Com.Slot(ref this, 6))(Com.This(ref this), reason);
}

/// <summary>A toast's tag and group, which say which it is (<c>IToastNotification2</c>).</summary>
internal unsafe struct IToastNotification2
{
    public static Guid Iid => new(0x9DFB9FD1, 0x143A, 0x490E, 0x90, 0xBF, 0xB9, 0xFB, 0xA7, 0x13, 0x2D, 0xE7);

    /// <summary>Slot 6; at most 64 characters.</summary>
    public int SetTag(nint tag) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotification2*, nint, int>)Com.Slot(ref this, 6))(Com.This(ref this), tag);

    /// <summary>Slot 7: an HSTRING the caller deletes.</summary>
    public int GetTag(nint* tag) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotification2*, nint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), tag);

    /// <summary>Slot 8; at most 64 characters.</summary>
    public int SetGroup(nint group) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotification2*, nint, int>)Com.Slot(ref this, 8))(Com.This(ref this), group);

    /// <summary>Slot 9: an HSTRING the caller deletes.</summary>
    public int GetGroup(nint* group) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotification2*, nint*, int>)Com.Slot(ref this, 9))(Com.This(ref this), group);

    /// <summary>Whether it goes to the notification center without a banner. Slot 10.</summary>
    public int SetSuppressPopup(byte suppress) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotification2*, byte, int>)Com.Slot(ref this, 10))(Com.This(ref this), suppress);
}

/// <summary>Makes toasts shown at a time (<c>IScheduledToastNotificationFactory</c>).</summary>
internal unsafe struct IScheduledToastNotificationFactory
{
    public static Guid Iid => new(0xE7BED191, 0x0BB9, 0x4189, 0x83, 0x94, 0x31, 0x76, 0x1B, 0x47, 0x6F, 0xD7);

    /// <summary>A toast of <paramref name="content"/> shown at <paramref name="deliveryTime"/> (<see cref="Toasts.DateTimeOf"/>; one past is refused). Slot 6.</summary>
    public int CreateScheduledToastNotification(IXmlDocument* content, long deliveryTime, IScheduledToastNotification** toast) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IScheduledToastNotificationFactory*, IXmlDocument*, long, IScheduledToastNotification**, int>)Com.Slot(ref this, 6))(Com.This(ref this), content, deliveryTime, toast);
}

/// <summary>A toast shown at a time (<c>IScheduledToastNotification</c>, its default interface); its tag and group are on <see cref="IScheduledToastNotification2"/>.</summary>
internal unsafe struct IScheduledToastNotification
{
}

/// <summary>A scheduled toast's tag and group (<c>IScheduledToastNotification2</c>).</summary>
internal unsafe struct IScheduledToastNotification2
{
    public static Guid Iid => new(0xA66EA09C, 0x31B4, 0x43B0, 0xB5, 0xDD, 0x7A, 0x40, 0xE8, 0x53, 0x63, 0xB1);

    /// <summary>Slot 6; at most 63 characters (one fewer than a shown toast's, as the system says on Windows 11).</summary>
    public int SetTag(nint tag) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IScheduledToastNotification2*, nint, int>)Com.Slot(ref this, 6))(Com.This(ref this), tag);

    /// <summary>Slot 7: an HSTRING the caller deletes.</summary>
    public int GetTag(nint* tag) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IScheduledToastNotification2*, nint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), tag);

    /// <summary>Slot 8; at most 63 characters.</summary>
    public int SetGroup(nint group) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IScheduledToastNotification2*, nint, int>)Com.Slot(ref this, 8))(Com.This(ref this), group);

    /// <summary>Whether it goes to the notification center without a banner. Slot 10.</summary>
    public int SetSuppressPopup(byte suppress) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IScheduledToastNotification2*, byte, int>)Com.Slot(ref this, 10))(Com.This(ref this), suppress);
}

/// <summary>The toasts the notification center keeps (<c>IToastNotificationHistory</c>).</summary>
internal unsafe struct IToastNotificationHistory
{
    /// <summary>Removes the app <paramref name="appId"/>'s toast of <paramref name="tag"/> in <paramref name="group"/>. Slot 8.</summary>
    public int Remove(nint tag, nint group, nint appId) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotificationHistory*, nint, nint, nint, int>)Com.Slot(ref this, 8))(Com.This(ref this), tag, group, appId);

    /// <summary>Removes every toast of the app <paramref name="appId"/>. Slot 12.</summary>
    public int Clear(nint appId) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotificationHistory*, nint, int>)Com.Slot(ref this, 12))(Com.This(ref this), appId);
}

/// <summary>The toasts the notification center keeps, second version (<c>IToastNotificationHistory2</c>).</summary>
internal unsafe struct IToastNotificationHistory2
{
    public static Guid Iid => new(0x3BC3D253, 0x2F31, 0x4092, 0x91, 0x29, 0x8A, 0xD5, 0xAB, 0xF0, 0x67, 0xDA);

    /// <summary>The app <paramref name="appId"/>'s toasts it keeps, an <c>IVectorView</c> of <see cref="IToastNotification"/>. Slot 7.</summary>
    public int GetHistory(nint appId, IVectorView** toasts) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IToastNotificationHistory2*, nint, IVectorView**, int>)Com.Slot(ref this, 7))(Com.This(ref this), appId, toasts);
}

/// <summary>
/// A read-only list of runtime objects (<c>IVectorView&lt;T&gt;</c> for an interface <c>T</c>), as a method that returns
/// one gives it: its slots are the same for every <c>T</c>, so it is called without the instance's own IID.
/// </summary>
internal unsafe struct IVectorView
{
    /// <summary>The item at <paramref name="index"/>, as <c>T</c>'s pointer, which the caller owns. Slot 6.</summary>
    public int GetAt(uint index, void** item) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IVectorView*, uint, void**, int>)Com.Slot(ref this, 6))(Com.This(ref this), index, item);

    /// <summary>Slot 7.</summary>
    public int GetSize(uint* size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IVectorView*, uint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), size);
}

/// <summary>An XML document (<c>IXmlDocument</c>, its default interface), as a toast is made from.</summary>
internal unsafe struct IXmlDocument
{
    public static Guid Iid => new(0xF7F3A506, 0x1E87, 0x42D6, 0xBC, 0xFB, 0xB8, 0xC8, 0x09, 0xFA, 0x54, 0x94);
}

/// <summary>Loading an XML document from text (<c>IXmlDocumentIO</c>).</summary>
internal unsafe struct IXmlDocumentIO
{
    public static Guid Iid => new(0x6CD0E74E, 0xEE65, 0x4489, 0x9E, 0xBF, 0xCA, 0x43, 0xE8, 0x7B, 0xA6, 0x37);

    /// <summary>Slot 6.</summary>
    public int LoadXml(nint xml) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IXmlDocumentIO*, nint, int>)Com.Slot(ref this, 6))(Com.This(ref this), xml);
}
