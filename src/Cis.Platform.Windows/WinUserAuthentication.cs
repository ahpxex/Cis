using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Principal;
using Cis.Interop.Windows;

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
/// The availability check is a Windows Runtime operation, started from a thread-pool thread (in the multithreaded
/// apartment, so its end needs nothing of the UI thread's) and waited for at most <see cref="CheckTimeout"/>; the
/// operations' handlers are agile and post what they hear to the UI thread.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinUserAuthentication(WinPlatform platform) : IUserAuthentication
{
    /// <summary>How long a read of <see cref="CanAuthenticate"/> waits for Windows Hello to say (it answers in milliseconds).</summary>
    internal static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc/>
    public Biometry Biometry => CanAuthenticate ? ReadBiometry() : Biometry.None;

    /// <summary>The biometry the user enrolled with the biometric service, a face first; asks nothing, on any thread.</summary>
    internal static Biometry ReadBiometry() => BiometryOf(EnrolledFactors());

    /// <summary>The biometry <paramref name="factors"/> (<c>WINBIO_TYPE_*</c> flags) offer, a face first.</summary>
    internal static Biometry BiometryOf(uint factors) =>
        (factors & UserConsent.WINBIO_TYPE_FACIAL_FEATURES) != 0 ? Biometry.WindowsHelloFace
        : (factors & UserConsent.WINBIO_TYPE_FINGERPRINT) != 0 ? Biometry.WindowsHelloFingerprint
        : Biometry.None;

    /// <inheritdoc/>
    public bool CanAuthenticate => ReadAvailability() == UserConsent.Available;

    /// <summary>
    /// Windows Hello's availability for the user (<c>UserConsentVerifierAvailability</c>), or null where it couldn't
    /// say in time or at all; asks nothing, on any thread.
    /// </summary>
    internal static int? ReadAvailability()
    {
        var check = Task.Run(StartAvailabilityCheck);
        try
        {
            return check.Wait(CheckTimeout) ? check.Result : null;
        }
        catch (AggregateException)
        {
            return null;
        }
    }

    // On a thread-pool thread: starts the check, whose end completes the task.
    private static Task<int?> StartAvailabilityCheck()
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
    /// Unavailable for biometry only, which Windows Hello can't ask for.
    /// </remarks>
    public Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        platform.Dispatcher.VerifyAccess();
        if (biometricsOnly || !CanAuthenticate) return Task.FromResult(AuthenticationResult.Unavailable);
        if (platform.PromptOwner() is not { } owner) return Task.FromResult(AuthenticationResult.Unavailable);
        var answer = new TaskCompletionSource<AuthenticationResult>();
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
            var dispatcher = platform.Dispatcher;
            Await(operation, (result, hr) => dispatcher.Post(() => answer.TrySetResult(hr < 0 ? AuthenticationResult.Unavailable : ResultOf(result))), availability: false);
        }
        finally
        {
            Com.Release(ref operation);
            Com.Release(ref interop);
        }
        return answer.Task;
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
    private static uint EnrolledFactors()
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
    private static void Await(IAsyncOperationOfInt* operation, Action<int, int> ended, bool availability)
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
    private sealed partial class CompletedHandler(Action<int, int> ended) : IAvailabilityCompletedHandler, IVerificationCompletedHandler, IAgileObject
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
