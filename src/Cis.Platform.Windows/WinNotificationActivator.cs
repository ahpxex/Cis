using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Cryptography;
using System.Text;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// The class Windows asks for the user's response to one of the app's toasts: its COM activator (the
/// <c>CustomActivator</c> of the app's user model id, <see cref="WinNotificationRegistration"/>). The running app serves
/// it (<see cref="Register"/>), so a response comes to it on its UI thread; with no run serving it, COM starts the
/// executable (the activator's <c>LocalServer32</c> command, which adds <c>-Embedding</c>), and that run serves it once
/// its platform starts and gets the response then.
/// </summary>
/// <remarks>
/// Its class id is made from the app's user model id (<see cref="ClassIdOf"/>), so every run of the app, and every
/// version, serves the same one, as responses to a toast an ended run posted must reach a later one.
/// </remarks>
internal static unsafe partial class WinNotificationActivator
{
    // The name-based namespace the class ids are made in (a random one, fixed here).
    private static readonly Guid s_namespace = new("6f2c9b5e-3a41-4d8e-9c1f-7b0d2e4a5c63");

    /// <summary>
    /// The activator's class id for the app <paramref name="appId"/>: a name-based UUID of the id in the framework's
    /// namespace, the same in every run (version 8, as RFC 9562 makes one from SHA-256, which version 5's SHA-1 is not).
    /// </summary>
    internal static Guid ClassIdOf(string appId)
    {
        Span<byte> name = stackalloc byte[16 + Encoding.UTF8.GetByteCount(appId)];
        _ = s_namespace.TryWriteBytes(name[..16], bigEndian: true, out _);
        _ = Encoding.UTF8.GetBytes(appId, name[16..]);
        Span<byte> hash = stackalloc byte[32];
        _ = SHA256.HashData(name, hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16], bigEndian: true);
    }

    /// <summary>
    /// Serves the activator of <paramref name="classId"/> in this process, on the calling thread (the UI thread, a
    /// single-threaded apartment: COM brings the calls to it), giving each response the user's arguments say to
    /// <paramref name="responded"/>; dispose the result to stop. Null if COM refused it.
    /// </summary>
    internal static IDisposable? Register(Guid classId, Action<NotificationResponse> responded)
    {
        var factory = new ClassFactory(new ResponseCallback(responded));
        var unknown = ComObjects.InterfaceOf<IClassFactory>(factory);
        try
        {
            uint cookie;
            var hr = Toasts.CoRegisterClassObject(&classId, unknown, Toasts.CLSCTX_LOCAL_SERVER, Toasts.REGCLS_MULTIPLEUSE, &cookie);
            if (hr < 0)
            {
                Console.Error.WriteLine($"cis: the notifications' activator wasn't registered: 0x{hr:X8}; the app hears no responses to them.");
                return null;
            }
            return new Registration(cookie);
        }
        finally
        {
            _ = ((IUnknown*)unknown)->Release();
        }
    }

    private sealed class Registration(uint cookie) : IDisposable
    {
        private bool _revoked;

        public void Dispose()
        {
            if (_revoked) return;
            _revoked = true;
            _ = Toasts.CoRevokeClassObject(cookie);
        }
    }

    /// <summary>The object COM asks: the arguments of what the user pressed, read as the app's response.</summary>
    [GeneratedComClass]
    internal sealed partial class ResponseCallback(Action<NotificationResponse> responded) : INotificationActivationCallback
    {
        public int Activate(char* appUserModelId, char* invokedArgs, NOTIFICATION_USER_INPUT_DATA* data, uint count)
        {
            var arguments = invokedArgs is null ? null : new string(invokedArgs);
            // Arguments the app's toasts didn't carry (another program's activation of the class) answer nothing.
            if (WinNotifications.ResponseOf(arguments, Typed(data, count)) is { } response) responded(response);
            return 0;
        }

        /// <summary>What the toast's field held (<see cref="WinNotifications.ReplyInput"/>); null for a toast without one.</summary>
        private static string? Typed(NOTIFICATION_USER_INPUT_DATA* data, uint count)
        {
            if (data is null) return null;
            for (var i = 0u; i < count; i++)
            {
                if (data[i].Key is null || new string(data[i].Key) != WinNotifications.ReplyInput) continue;
                return data[i].Value is null ? "" : new string(data[i].Value);
            }
            return null;
        }
    }

    /// <summary>The class's factory, which COM holds while the class is served: each object it makes is the one callback.</summary>
    [GeneratedComClass]
    internal sealed partial class ClassFactory(ResponseCallback callback) : IClassFactory
    {
        private const int ClassNoAggregation = unchecked((int)0x80040110);

        public int CreateInstance(void* outer, Guid* iid, void** obj)
        {
            *obj = null;
            if (outer is not null) return ClassNoAggregation;
            var unknown = ComObjects.InterfaceOf<INotificationActivationCallback>(callback);
            try
            {
                return ((IUnknown*)unknown)->QueryInterface(iid, obj);
            }
            finally
            {
                _ = ((IUnknown*)unknown)->Release();
            }
        }

        public int LockServer(int locked) => 0;
    }
}

/// <summary>What COM asks for the user's response to a toast (<c>INotificationActivationCallback</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("53E31837-6600-4A81-9395-75CFFE746F94")]
internal unsafe partial interface INotificationActivationCallback
{
    [PreserveSig]
    int Activate(char* appUserModelId, char* invokedArgs, NOTIFICATION_USER_INPUT_DATA* data, uint count);
}

/// <summary>Makes a class's objects for COM (<c>IClassFactory</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("00000001-0000-0000-C000-000000000046")]
internal unsafe partial interface IClassFactory
{
    [PreserveSig]
    int CreateInstance(void* outer, Guid* iid, void** obj);

    [PreserveSig]
    int LockServer(int locked);
}
