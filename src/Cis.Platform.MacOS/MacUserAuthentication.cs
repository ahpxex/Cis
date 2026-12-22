using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// Asking the user to authenticate (<see cref="IUserAuthentication"/>) with LocalAuthentication: a new <c>LAContext</c>
/// per request, evaluating <c>LAPolicyDeviceOwnerAuthentication</c> (Touch ID, or the login password) or, for biometry
/// only, <c>LAPolicyDeviceOwnerAuthenticationWithBiometrics</c> with no fallback button. The system's prompt names the
/// app and the reason.
/// </summary>
/// <remarks>
/// A context says at once what the device can do (<c>canEvaluatePolicy:error:</c> asks nothing of the user), so
/// <see cref="Biometry"/> and <see cref="CanAuthenticate"/> are read as this is made and answer with that. macOS says
/// nothing when they change (the user sets a password or enrolls a finger in System Settings, connects a keyboard with
/// Touch ID, or locks Touch ID out by failing it), so they are read again as the app becomes active
/// (<see cref="Update"/>) and as the app asks (<see cref="AuthenticateAsync"/>); each read that changes what they say
/// is told (the platform's <c>changed</c>, <see cref="SystemEvent.UserAuthenticationChanged"/>).
/// </remarks>
internal sealed unsafe class MacUserAuthentication : IUserAuthentication
{
    // LAPublicDefines.h: kLAPolicyDeviceOwnerAuthenticationWithBiometrics, kLAPolicyDeviceOwnerAuthentication.
    private const nint BiometricsPolicy = 1;
    private const nint OwnerPolicy = 2;

    private readonly Dispatcher _dispatcher;
    private readonly Action _changed;
    private readonly Func<(Biometry Biometry, bool CanAuthenticate)> _read;
    private Biometry _biometry;
    private bool _canAuthenticate;

    /// <param name="dispatcher">The UI thread's dispatcher, which this is used on.</param>
    /// <param name="changed">Called on the UI thread when a read changed what the properties say.</param>
    /// <param name="read">Reads what the device can do: a new context's answers by default, a stand-in's in tests.</param>
    internal MacUserAuthentication(Dispatcher dispatcher, Action changed, Func<(Biometry Biometry, bool CanAuthenticate)>? read = null)
    {
        _dispatcher = dispatcher;
        _changed = changed;
        _read = read ?? (static () => (ReadBiometry(), ReadCanAuthenticate()));
        (_biometry, _canAuthenticate) = _read();
    }

    /// <inheritdoc/>
    /// <remarks>The context's <c>biometryType</c>, which it sets once asked whether it can evaluate the biometric policy, as last read.</remarks>
    public Biometry Biometry
    {
        get
        {
            _dispatcher.VerifyAccess();
            return _biometry;
        }
    }

    /// <inheritdoc/>
    /// <remarks>As last read (see the remarks of the class).</remarks>
    public bool CanAuthenticate
    {
        get
        {
            _dispatcher.VerifyAccess();
            return _canAuthenticate;
        }
    }

    /// <summary>Reads what the device can do again, telling the app if that changed what the properties say.</summary>
    internal void Update()
    {
        _dispatcher.VerifyAccess();
        var (biometry, canAuthenticate) = _read();
        if (biometry == _biometry && canAuthenticate == _canAuthenticate) return;
        _biometry = biometry;
        _canAuthenticate = canAuthenticate;
        _changed();
    }

    /// <summary>The biometry the user has enrolled in, as a new context says; asks nothing, on any thread.</summary>
    internal static Biometry ReadBiometry()
    {
        using var pool = AutoreleasePool.Push();
        var context = NewContext();
        try
        {
            nint error = 0;
            if (!Msg.SendBool(context, Sel.Get("canEvaluatePolicy:error:"), BiometricsPolicy, (nint)(&error))) return Biometry.None;
            return BiometryOf(Msg.Send(context, Sel.Get("biometryType")));
        }
        finally
        {
            ObjCRuntime.objc_release(context);
        }
    }

    /// <summary>Whether the device owner can authenticate at all, as a new context says; asks nothing, on any thread.</summary>
    internal static bool ReadCanAuthenticate()
    {
        using var pool = AutoreleasePool.Push();
        var context = NewContext();
        try
        {
            nint error = 0;
            return Msg.SendBool(context, Sel.Get("canEvaluatePolicy:error:"), OwnerPolicy, (nint)(&error));
        }
        finally
        {
            ObjCRuntime.objc_release(context);
        }
    }

    // A new LAContext (+1); the errors it hands out are autoreleased, into the caller's pool.
    private static nint NewContext()
    {
        Frameworks.EnsureLocalAuthenticationLoaded();
        return Msg.Send(Msg.Send(ObjCRuntime.GetClass("LAContext"), Sel.Get("alloc")), Sel.Get("init"));
    }

    /// <inheritdoc/>
    public Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false)
    {
        // LAContext raises an Objective-C exception for an empty reason, which would end the process.
        ArgumentException.ThrowIfNullOrEmpty(reason);
        _dispatcher.VerifyAccess();
        // What the device can do may have changed since last read: the app hears of it before the answer.
        Update();
        using var pool = AutoreleasePool.Push();
        var policy = biometricsOnly ? BiometricsPolicy : OwnerPolicy;
        var context = NewContext();
        nint error = 0;
        if (!Msg.SendBool(context, Sel.Get("canEvaluatePolicy:error:"), policy, (nint)(&error)))
        {
            ObjCRuntime.objc_release(context);
            return Task.FromResult(AuthenticationResult.Unavailable);
        }
        // Biometry only: no button offering the password instead.
        if (biometricsOnly) Msg.SendVoid(context, Sel.Get("setLocalizedFallbackTitle:"), NSString.Create(""));
        // The context lives until the system answers, then goes with the request.
        var request = new Request(new Pending<AuthenticationResult>(_dispatcher), context);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, byte, nint, void>)&Answered, request);
        try
        {
            Msg.SendVoid(context, Sel.Get("evaluatePolicy:localizedReason:reply:"), policy, NSString.Create(reason), block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        return request.Pending.Task;
    }

    internal static Biometry BiometryOf(nint type) => type switch
    {
        // LABiometryType.h: kLABiometryTypeTouchID, FaceID, OpticID.
        1 => Biometry.TouchId,
        2 => Biometry.FaceId,
        4 => Biometry.OpticId,
        _ => Biometry.None,
    };

    /// <summary>What an <c>LAError</c> code (LAPublicDefines.h) means for the app.</summary>
    internal static AuthenticationResult ResultOf(nint code) => code switch
    {
        // kLAErrorAuthenticationFailed.
        -1 => AuthenticationResult.Failed,
        // kLAErrorUserCancel, UserFallback (the fallback button, hidden when biometry only), SystemCancel, AppCancel.
        -2 or -3 or -4 or -9 => AuthenticationResult.Cancelled,
        // kLAErrorPasscodeNotSet, BiometryNotAvailable, NotEnrolled, Lockout, WatchNotAvailable, BiometryNotPaired,
        // BiometryDisconnected, NotInteractive.
        -5 or -6 or -7 or -8 or -11 or -12 or -13 or -1004 => AuthenticationResult.Unavailable,
        _ => AuthenticationResult.Failed,
    };

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void Answered(nint block, byte success, nint error)
    {
        try
        {
            var request = (Request)EscapingBlock.GetTarget(block);
            var result = success != 0 ? AuthenticationResult.Succeeded : error == 0 ? AuthenticationResult.Failed : ResultOf(Msg.Send(error, Sel.Get("code")));
            ObjCRuntime.objc_release(request.Context);
            request.Pending.Complete(result);
        }
        catch (Exception e)
        {
            MacPlatform.ReportFailure(e);
        }
    }

    private sealed record Request(Pending<AuthenticationResult> Pending, nint Context);
}
