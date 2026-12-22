using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Principal;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// Asking the user to authenticate (<see cref="IUserAuthentication"/>) with Windows Hello: its prompt (Making sure it's
/// you) over the app's window, through <c>IUserConsentVerifierInterop</c>, where the user answers with their face,
/// fingerprint or Windows Hello PIN, whichever they set up.
/// </summary>
/// <remarks>
/// <para>
/// The user can be asked where Windows Hello is set up for them (<c>UserConsentVerifier.CheckAvailabilityAsync</c>
/// answers it available), which takes at least a PIN: Windows' own prompts ask for the PIN where a Mac's ask for the
/// login password. The biometry is what the user enrolled with the biometric service (<c>WinBioGetEnrolledFactors</c>):
/// a face before a fingerprint, as Windows Hello tries the face first.
/// </para>
/// <para>
/// Windows Hello's prompt always offers the PIN beside the biometry, and nothing asks it for the biometry alone, so asking
/// for biometry only is unavailable: the prompt's answer doesn't say which the user gave, and a PIN typed in its place
/// would read as the biometry the app asked for. The prompt sits over the window last active (it needs a window to be
/// modal to); with none shown it can't be asked.
/// </para>
/// <para>
/// Nothing here waits on the UI thread: the availability check is a Windows Runtime operation that asks a service
/// (milliseconds once it runs, longer while it starts), and the biometric service can be as slow. What
/// <see cref="CanAuthenticate"/> and <see cref="Biometry"/> say is read off the UI thread (<see cref="ReadAsync"/>, on a
/// thread-pool thread, in the multithreaded apartment, whose operation's agile handler completes it) as the run starts,
/// which the launch doesn't wait for (the service behind it may still be starting), and they answer at once with what
/// was last read: until the first read answered the user can't be asked and there is no biometry, as on Linux. A read
/// waits for Windows Hello's answer however long its service takes to start (on a cold machine, seconds): nothing
/// waits on it, and giving up would leave the app told the user can't be asked until the next read, as the app next
/// becomes active, when Windows Hello would have said they can a moment later. Each read that changes what they say is told to the
/// app (the platform's <c>changed</c>, <see cref="SystemEvent.UserAuthenticationChanged"/>). Windows says nothing when
/// the user sets up or removes Windows Hello, so it is read again when that may have changed (<see cref="Refresh"/>):
/// as the app becomes active (the user set it up in Settings, or another app, meanwhile), as the session is unlocked (a
/// PIN reset from the lock screen), as a device comes or goes (a fingerprint reader or a face camera,
/// <c>DBT_DEVNODES_CHANGED</c>) and as the group policy is applied (which may turn Windows Hello off,
/// <c>WM_SETTINGCHANGE</c> of <c>Policy</c>). <see cref="AuthenticateAsync"/> reads it again before asking, and only
/// that waits with a bound (<see cref="AskPatience"/>): the user is waiting for the prompt.
/// </para>
/// </remarks>
internal sealed partial class WinUserAuthentication : IUserAuthentication, IDisposable
{
    /// <summary>
    /// How long asking waits for Windows Hello to say whether it can ask before answering that the user can't be (it
    /// answers in milliseconds once its service runs; the user waits for the prompt meanwhile).
    /// </summary>
    internal static readonly TimeSpan AskPatience = TimeSpan.FromSeconds(5);

    private readonly Dispatcher _dispatcher;
    private readonly Func<Task<Reading>> _read;
    private readonly Func<nint?> _promptOwner;
    private readonly Action _changed;
    private readonly TimeSpan _askPatience;
    private bool _canAuthenticate;
    private Biometry _biometry;
    private Task? _reading;
    private bool _readAgain;
    private bool _disposed;

    /// <summary>What a read found: Windows Hello's availability (null where it didn't say) and the factors the user enrolled.</summary>
    internal readonly record struct Reading(int? Availability, uint Factors);

    private WinUserAuthentication(Dispatcher dispatcher, Func<Task<Reading>> read, Func<nint?> promptOwner, Action changed, TimeSpan askPatience)
    {
        _dispatcher = dispatcher;
        _read = read;
        _promptOwner = promptOwner;
        _changed = changed;
        _askPatience = askPatience;
    }

    /// <summary>Starts reading what Windows Hello says, on the UI thread (<paramref name="dispatcher"/>'s).</summary>
    /// <param name="dispatcher">The UI thread's.</param>
    /// <param name="promptOwner">The window the prompt sits over now; null where the app shows none.</param>
    /// <param name="changed">Called on the UI thread when a read changed what the properties say.</param>
    /// <param name="read">Reads Windows Hello off the UI thread: <see cref="ReadAsync"/>, or the tests' stand-in.</param>
    /// <param name="askPatience">How long asking waits for its read: <see cref="AskPatience"/>, or the tests' shorter one.</param>
    internal static WinUserAuthentication Start(Dispatcher dispatcher, Func<nint?> promptOwner, Action changed, Func<Task<Reading>>? read = null, TimeSpan? askPatience = null)
    {
        dispatcher.VerifyAccess();
        var authentication = new WinUserAuthentication(dispatcher, read ?? ReadAsync, promptOwner, changed, askPatience ?? AskPatience);
        authentication.Started = authentication.Refresh();
        return authentication;
    }

    /// <summary>Completes once the first read finished (whatever it found).</summary>
    internal Task Started { get; private set; } = Task.CompletedTask;

    /// <summary>How many reads were made, for the tests.</summary>
    internal int Reads { get; private set; }

    /// <inheritdoc/>
    /// <remarks>What was last read where Windows Hello can ask; <see cref="Biometry.None"/> before it first answered (see the remarks of the class).</remarks>
    public Biometry Biometry
    {
        get
        {
            _dispatcher.VerifyAccess();
            return _canAuthenticate ? _biometry : Biometry.None;
        }
    }

    /// <inheritdoc/>
    /// <remarks>What Windows Hello last said; false before it first answered (see the remarks of the class).</remarks>
    public bool CanAuthenticate
    {
        get
        {
            _dispatcher.VerifyAccess();
            return _canAuthenticate;
        }
    }

    /// <summary>
    /// Reads what Windows Hello says again, off the UI thread, as something that may have changed it happened; a read
    /// under way is followed by another. The task completes, on the UI thread, once the state is what was read.
    /// </summary>
    internal Task Refresh()
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return Task.CompletedTask;
        if (_reading is { IsCompleted: false } reading)
        {
            _readAgain = true;
            return reading;
        }
        return _reading = _dispatcher.Observe(ReadLoopAsync());
    }

    private async Task ReadLoopAsync()
    {
        do
        {
            _readAgain = false;
            Reads++;
            var reading = await _read().ConfigureAwait(true);
            if (_disposed) return;
            var before = (CanAuthenticate, Biometry);
            _canAuthenticate = reading.Availability == UserConsent.Available;
            _biometry = BiometryOf(reading.Factors);
            if ((CanAuthenticate, Biometry) != before) _changed();
        }
        while (_readAgain && !_disposed);
    }

    /// <summary>
    /// Reads Windows Hello's availability and, where it can ask, the factors the user enrolled, on a thread-pool thread;
    /// asks nothing.
    /// </summary>
    internal static Task<Reading> ReadAsync() => Task.Run(async () =>
    {
        var availability = await ReadAvailabilityAsync().ConfigureAwait(false);
        return new Reading(availability, availability == UserConsent.Available ? EnrolledFactors() : 0);
    });

    /// <summary>The biometry the user enrolled with the biometric service, a face first; asks nothing, on any thread.</summary>
    internal static Biometry ReadBiometry() => BiometryOf(EnrolledFactors());

    /// <summary>The biometry <paramref name="factors"/> (<c>WINBIO_TYPE_*</c> flags) offer, a face first.</summary>
    internal static Biometry BiometryOf(uint factors) =>
        (factors & UserConsent.WINBIO_TYPE_FACIAL_FEATURES) != 0 ? Biometry.WindowsHelloFace
        : (factors & UserConsent.WINBIO_TYPE_FINGERPRINT) != 0 ? Biometry.WindowsHelloFingerprint
        : Biometry.None;

    /// <summary>
    /// Windows Hello's availability for the user (<c>UserConsentVerifierAvailability</c>), or null where it can't say
    /// (no verifier, or the check failed); completes when Windows Hello answers, however long its service takes to
    /// start, asks nothing and never waits on the calling thread. The check is started from a thread-pool thread (in the
    /// multithreaded apartment, so its end needs nothing of the caller's).
    /// </summary>
    internal static Task<int?> ReadAvailabilityAsync() => Task.Run(StartAvailabilityCheck);

    // On a thread-pool thread: starts the check, whose end completes the task.
    private static unsafe Task<int?> StartAvailabilityCheck()
    {
        var answer = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        IUserConsentVerifierStatics* statics;
        try
        {
            statics = Toasts.Factory<IUserConsentVerifierStatics>(UserConsent.VerifierClass, IUserConsentVerifierStatics.IID);
        }
        catch (WindowsException)
        {
            return Task.FromResult<int?>(null);
        }
        IAsyncOperationOfInt* operation = null;
        try
        {
            if (statics->CheckAvailabilityAsync(&operation) < 0 || operation is null) return Task.FromResult<int?>(null);
            Await(operation, (result, hr) => answer.TrySetResult(hr < 0 ? null : result), availability: true);
        }
        finally
        {
            Com.Release(ref operation);
            Com.Release(ref statics);
        }
        return answer.Task;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The prompt's message is the reason in a sentence naming the app: "Cis Todo wants to reset all settings."
    /// Unavailable for biometry only, which Windows Hello can't ask for. Reads whether Windows Hello can ask again
    /// first, off the UI thread, and asks only where it can; unavailable where it doesn't say within
    /// <see cref="AskPatience"/> (the read goes on, and what it finds is told as ever).
    /// </remarks>
    public Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        _dispatcher.VerifyAccess();
        if (biometricsOnly || _disposed) return Task.FromResult(AuthenticationResult.Unavailable);
        return AskAsync(reason);
    }

    private async Task<AuthenticationResult> AskAsync(string reason)
    {
        try
        {
            await Refresh().WaitAsync(_askPatience).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            return AuthenticationResult.Unavailable;
        }
        if (_disposed || !_canAuthenticate || _promptOwner() is not { } owner) return AuthenticationResult.Unavailable;
        return await PromptAsync(owner, reason).ConfigureAwait(true);
    }

    // Shows the prompt over the owner; its answer completes the task on whichever thread the operation ends on.
    private static unsafe Task<AuthenticationResult> PromptAsync(nint owner, string reason)
    {
        var answer = new TaskCompletionSource<AuthenticationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        IUserConsentVerifierInterop* interop;
        try
        {
            interop = Toasts.Factory<IUserConsentVerifierInterop>(UserConsent.VerifierClass, IUserConsentVerifierInterop.IID);
        }
        catch (WindowsException)
        {
            return Task.FromResult(AuthenticationResult.Unavailable);
        }
        IAsyncOperationOfInt* operation = null;
        try
        {
            using var message = new HString(MessageOf(WinPlatform.Identity.Name, reason));
            var iid = UserConsent.VerificationOperationIID;
            if (interop->RequestVerificationForWindowAsync(owner, message.Handle, &iid, (void**)&operation) < 0 || operation is null)
                return Task.FromResult(AuthenticationResult.Unavailable);
            Await(operation, (result, hr) => answer.TrySetResult(hr < 0 ? AuthenticationResult.Unavailable : ResultOf(result)), availability: false);
        }
        finally
        {
            Com.Release(ref operation);
            Com.Release(ref interop);
        }
        return answer.Task;
    }

    /// <summary>On the UI thread, as the run ends: stops reading; a read under way is dropped, and the user can't be asked.</summary>
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        _disposed = true;
        _canAuthenticate = false;
        _biometry = Biometry.None;
    }

    /// <summary>The prompt's message: the reason, completing "… wants to", in a sentence naming the app.</summary>
    internal static string MessageOf(string app, string reason)
    {
        var said = reason.Trim().TrimEnd('.');
        return $"{app} wants to {said}.";
    }

    /// <summary>The result a <c>UserConsentVerificationResult</c> says.</summary>
    internal static AuthenticationResult ResultOf(int result) => result switch
    {
        UserConsent.Verified => AuthenticationResult.Succeeded,
        UserConsent.Canceled => AuthenticationResult.Cancelled,
        UserConsent.RetriesExhausted => AuthenticationResult.Failed,
        _ => AuthenticationResult.Unavailable, // Not present, not set up, turned off by policy, busy.
    };

    // The factors the signed-in user enrolled; none where the service can't say (no sensor, older Windows).
    private static unsafe uint EnrolledFactors()
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (user.User is not { } sid) return 0;
            var identity = new WINBIO_IDENTITY { Type = UserConsent.WINBIO_ID_TYPE_SID, SidSize = (uint)sid.BinaryLength };
            var bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            bytes.CopyTo(new Span<byte>(identity.Sid, 68));
            uint factors = 0;
            return UserConsent.WinBioGetEnrolledFactors(&identity, &factors) >= 0 ? factors : 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or System.Security.SecurityException)
        {
            return 0;
        }
    }

    // Sets the operation's completed handler, which hears its result (or the failure's HRESULT) on the thread it ends on.
    private static unsafe void Await(IAsyncOperationOfInt* operation, Action<int, int> ended, bool availability)
    {
        var handler = new CompletedHandler(ended);
        var native = availability
            ? ComObjects.InterfaceOf<IAvailabilityCompletedHandler>(handler)
            : ComObjects.InterfaceOf<IVerificationCompletedHandler>(handler);
        try
        {
            var hr = operation->PutCompleted(native);
            if (hr < 0) ended(0, hr);
        }
        finally
        {
            _ = ((IUnknown*)native)->Release();
        }
    }

    [GeneratedComClass]
    private sealed unsafe partial class CompletedHandler(Action<int, int> ended) : IAvailabilityCompletedHandler, IVerificationCompletedHandler, IAgileObject
    {
        public int Invoke(IAsyncOperationOfInt* operation, int status)
        {
            var result = 0;
            var hr = operation->GetResults(&result);
            if (hr >= 0 && status != Sharing.AsyncStatusCompleted) hr = Ole32.E_FAIL;
            ended(result, hr);
            return Ole32.NOERROR;
        }
    }
}

/// <summary>Windows Hello said whether it can ask (<c>AsyncOperationCompletedHandler&lt;UserConsentVerifierAvailability&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("28988174-ace2-5c15-a0df-580a26d94294")]
internal unsafe partial interface IAvailabilityCompletedHandler
{
    [PreserveSig]
    int Invoke(IAsyncOperationOfInt* operation, int status);
}

/// <summary>The user answered Windows Hello's prompt (<c>AsyncOperationCompletedHandler&lt;UserConsentVerificationResult&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("0cffc6c9-4c2b-5cd4-b38c-7b8df3ff5afb")]
internal unsafe partial interface IVerificationCompletedHandler
{
    [PreserveSig]
    int Invoke(IAsyncOperationOfInt* operation, int status);
}
