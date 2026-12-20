using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// Asking the user to authenticate (<see cref="IUserAuthentication"/>) through polkit: a check of an action of the
/// app's own whose policy asks the user for their own password (<c>auth_self</c>), which has the desktop's
/// authentication agent (GNOME Shell's dialog, KDE's, polkit-gnome's, lxpolkit...) ask them in the system's own dialog,
/// with fingerprints too where the PAM stack offers them, as password managers on Linux confirm their user.
/// </summary>
/// <remarks>
/// <para>
/// polkit lets an app that isn't root say nothing of its own in the dialog (details given to a check are refused, as
/// they could change what the dialog says): it says the message of the action's policy, installed by the app's package
/// into polkit's actions folder (<c>/usr/share/polkit-1/actions</c>), where nothing but root can write. So the reasons
/// an app asks for are declared with it (<c>CisAuthenticationReason</c> items: build/Cis.targets writes the policy
/// <c>share/polkit-1/actions/&lt;app id&gt;.policy</c> into the app's Linux folder): the app's general action
/// <c>&lt;app id&gt;.authenticate</c>, whose message is that the app wants to confirm it's the user, and one action
/// for each reason, <c>&lt;app id&gt;.authenticate.&lt;name&gt;</c>, annotated with the reason as the app passes it
/// (<see cref="ReasonAnnotation"/>), whose message is "<c>&lt;app&gt; wants to &lt;reason&gt;.</c>". A reason not
/// declared is asked with the general action, which is written once to the standard error.
/// </para>
/// <para>
/// The user can be asked where polkit has the general action registered and would authorize the app once the user
/// authenticated (or authorizes it as it is: a rule of the administrator's, or root): an app run from its folder
/// without its package installed, or in a sandbox, which can't install a policy, can't ask. That the user has a
/// password, and that an agent runs to ask them, polkit doesn't say before asking: a check without an agent answers
/// unavailable, as does one whose action polkit no longer has.
/// </para>
/// <para>
/// The biometry is a fingerprint (<see cref="Biometry.Fingerprint"/>) where fprintd has fingers of the user's enrolled
/// on the default reader and polkit's PAM stack (<c>polkit-1</c>) verifies them (<c>pam_fprintd</c>): the agent's
/// dialog then takes the finger or the password. It never says which the user gave, so asking for biometry only is
/// unavailable, as on Windows.
/// </para>
/// <para>
/// The authority is called on a system bus connection of its own, delivering on its reader thread, so that what the
/// properties read can be waited for on the UI thread (at most <see cref="CheckTimeout"/>); a check's result is posted
/// to the UI thread. A check under way when the run ends is cancelled, its dialog closed.
/// </para>
/// </remarks>
internal sealed class LinuxUserAuthentication : IUserAuthentication, IDisposable
{
    /// <summary>The annotation of a reason's action saying the reason, as the app passes it.</summary>
    internal const string ReasonAnnotation = "dev.cis.reason";

    /// <summary>The PAM service polkit's agents authenticate with.</summary>
    internal const string PamService = "polkit-1";

    /// <summary>The PAM module that verifies fingerprints with fprintd.</summary>
    internal const string FingerprintModule = "pam_fprintd.so";

    /// <summary>How long a read of <see cref="CanAuthenticate"/> or <see cref="Biometry"/> waits for polkit and fprintd to say.</summary>
    internal static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    private readonly Dispatcher _dispatcher;
    private readonly PamStack _pam;
    private readonly Task<DBusConnection?> _bus;
    private readonly Lock _lock = new();
    private readonly HashSet<string> _pending = [];
    private readonly HashSet<string> _undeclared = [];
    private bool _disposed;

    /// <param name="dispatcher">The UI thread's.</param>
    /// <param name="appId">The app's identifier, which its actions are named by.</param>
    /// <param name="connect">Connects to the system bus, delivering on the connection's reader thread.</param>
    /// <param name="pam">The PAM configuration.</param>
    internal LinuxUserAuthentication(Dispatcher dispatcher, string appId, Func<Task<DBusConnection>> connect, PamStack pam)
    {
        _dispatcher = dispatcher;
        _pam = pam;
        GeneralAction = appId + ".authenticate";
        _bus = Task.Run(async () =>
        {
            try
            {
                return await connect().ConfigureAwait(false);
            }
            catch (DBusException)
            {
                return null;
            }
        });
    }

    /// <summary>The app's general action.</summary>
    internal string GeneralAction { get; }

    private bool IsDisposed
    {
        get
        {
            lock (_lock) return _disposed;
        }
    }

    /// <inheritdoc/>
    public Biometry Biometry => CanAuthenticate && _pam.Runs(PamService, "auth", FingerprintModule) && Wait(HasEnrolledFingersAsync()) ? Biometry.Fingerprint : Biometry.None;

    /// <inheritdoc/>
    public bool CanAuthenticate => Wait(CanAuthenticateAsync());

    // Waits on the UI thread for what is read off it; false where it didn't say in time.
    private static bool Wait(Task<bool> read)
    {
        try
        {
            return read.Wait(CheckTimeout) && read.Result;
        }
        catch (AggregateException)
        {
            return false;
        }
    }

    private async Task<bool> CanAuthenticateAsync()
    {
        if (await _bus.ConfigureAwait(false) is not { UniqueName: { } name } bus) return false;
        try
        {
            var answer = await Polkit.CheckAuthorizationAsync(bus, name, GeneralAction, allowUserInteraction: false, "").ConfigureAwait(false);
            return answer.IsAuthorized || answer.IsChallenge;
        }
        catch (DBusException)
        {
            return false;
        }
    }

    private async Task<bool> HasEnrolledFingersAsync()
    {
        if (await _bus.ConfigureAwait(false) is not { } bus) return false;
        try
        {
            var device = await Fprint.GetDefaultDeviceAsync(bus).ConfigureAwait(false);
            return (await Fprint.ListEnrolledFingersAsync(bus, device).ConfigureAwait(false)).Length > 0;
        }
        catch (DBusException)
        {
            // No fprintd, no reader, no fingers, or not allowed to list them.
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The dialog says the message of the action declared for <paramref name="reason"/>, or the app's general one.
    /// Unavailable for biometry only, which the agent can't be asked for.
    /// </remarks>
    public Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        _dispatcher.VerifyAccess();
        if (biometricsOnly || IsDisposed || !CanAuthenticate) return Task.FromResult(AuthenticationResult.Unavailable);
        return _dispatcher.Complete(Task.Run(() => AskAsync(reason)));
    }

    private async Task<AuthenticationResult> AskAsync(string reason)
    {
        if (await _bus.ConfigureAwait(false) is not { UniqueName: { } name } bus) return AuthenticationResult.Unavailable;
        var cancellation = Guid.NewGuid().ToString("N");
        try
        {
            var action = ActionFor(await Polkit.EnumerateActionsAsync(bus).ConfigureAwait(false), reason);
            if (action is null) return AuthenticationResult.Unavailable;
            lock (_lock)
            {
                if (_disposed) return AuthenticationResult.Cancelled;
                _pending.Add(cancellation);
            }
            return ResultOf(await Polkit.CheckAuthorizationAsync(bus, name, action, allowUserInteraction: true, cancellation).ConfigureAwait(false));
        }
        catch (DBusException e)
        {
            // Cancelled as the run ended, or the connection closed for it.
            return e.ErrorName == Polkit.CancelledError || IsDisposed ? AuthenticationResult.Cancelled : AuthenticationResult.Unavailable;
        }
        finally
        {
            lock (_lock) _pending.Remove(cancellation);
        }
    }

    /// <summary>The action to ask <paramref name="reason"/> with among <paramref name="actions"/>: the reason's own, else the general one; null where neither is registered.</summary>
    internal string? ActionFor(IReadOnlyList<PolkitAction> actions, string reason)
    {
        string? general = null;
        foreach (var action in actions)
        {
            if (action.Id == GeneralAction) general = action.Id;
            else if (action.Id.StartsWith(GeneralAction + ".", StringComparison.Ordinal) && action.Annotations.TryGetValue(ReasonAnnotation, out var said) && said == reason.Trim()) return action.Id;
        }
        if (general is not null)
        {
            lock (_lock)
            {
                if (_undeclared.Add(reason))
                    Console.Error.WriteLine($"cis: No polkit action of the app's is declared for the reason \"{reason}\" (a CisAuthenticationReason item), so the dialog says the app's general message.");
            }
        }
        return general;
    }

    /// <summary>The result a check that let the user be asked answered.</summary>
    internal static AuthenticationResult ResultOf(PolkitAuthorization answer) =>
        answer.IsAuthorized ? AuthenticationResult.Succeeded
        : answer.WasDismissed ? AuthenticationResult.Cancelled
        // Still a challenge: no agent was there to ask the user.
        : answer.IsChallenge ? AuthenticationResult.Unavailable
        : AuthenticationResult.Failed;

    /// <summary>Cancels the checks under way, closing their dialogs, and closes the connection.</summary>
    public void Dispose()
    {
        string[] pending;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            pending = [.. _pending];
        }
        if (_bus.IsCompletedSuccessfully && _bus.Result is { } bus)
        {
            foreach (var cancellation in pending) _ = Polkit.CancelCheckAuthorization(bus, cancellation);
            bus.Dispose();
        }
        else
        {
            _ = _bus.ContinueWith(static connected => connected.Result?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }
    }
}
