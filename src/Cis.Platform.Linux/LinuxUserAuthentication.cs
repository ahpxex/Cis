using System.Diagnostics;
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
/// Nothing here waits on the UI thread, and the launch doesn't wait for it: polkit and fprintd are services on the
/// system bus that can be slow to start or not answer at all. What <see cref="CanAuthenticate"/> and
/// <see cref="Biometry"/> say is read as the run starts, on the platform's system bus connection (delivering on the UI
/// thread), and they answer at once with what was last read: until polkit first answered (and without a system bus or
/// polkit) the user can't be asked and there is no biometry. Each read that changes what they say is told to the app
/// (the platform's <c>changed</c>, <see cref="SystemEvent.UserAuthenticationChanged"/>). It is read again when polkit
/// says its actions or authorities changed (its <c>Changed</c> signal) or its name changes owner; the fingers again
/// when fprintd starts (it is started as it is first called and exits when idle) and, as fprintd says nothing when
/// fingers are enrolled or deleted, as the app becomes active (the user enrolled them in the desktop's settings
/// meanwhile) and when <see cref="Biometry"/> is read, at most every <see cref="FingersInterval"/>, the property
/// answering with the last read meanwhile. <see cref="AuthenticateAsync"/> checks again before asking.
/// </para>
/// <para>
/// A check under way when the run ends is cancelled, its dialog closed, and completes as cancelled.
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

    private static readonly string[] s_watchedNames = [Polkit.AuthorityName, Fprint.ServiceName];

    private readonly Dispatcher _dispatcher;
    private readonly Func<Task<DBusConnection?>> _systemBus;
    private readonly PamStack _pam;
    private readonly Action _changed;
    private readonly List<IDisposable> _matches = [];
    private readonly HashSet<string> _pending = [];
    private readonly HashSet<string> _undeclared = [];
    private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DBusConnection? _bus;
    private bool _canAuthenticate;
    private bool _hasFingers;
    private Task? _readingAuthority;
    private bool _readAuthorityAgain;
    private Task? _readingFingers;
    private bool _readFingersAgain;
    private long _fingersReadAt;

    private LinuxUserAuthentication(Dispatcher dispatcher, string appId, Func<Task<DBusConnection?>> systemBus, PamStack pam, Action changed)
    {
        _dispatcher = dispatcher;
        _systemBus = systemBus;
        _pam = pam;
        _changed = changed;
        GeneralAction = appId + ".authenticate";
    }

    /// <summary>
    /// Starts reading and following what polkit and fprintd say on the UI thread (<paramref name="dispatcher"/>'s).
    /// </summary>
    /// <param name="dispatcher">The UI thread's.</param>
    /// <param name="appId">The app's identifier, which its actions are named by.</param>
    /// <param name="systemBus">The system bus connection, delivering on the UI thread, once connected; null without one.</param>
    /// <param name="pam">The PAM configuration.</param>
    /// <param name="changed">Called on the UI thread when a read changed what the properties say.</param>
    internal static LinuxUserAuthentication Start(Dispatcher dispatcher, string appId, Func<Task<DBusConnection?>> systemBus, PamStack pam, Action changed)
    {
        dispatcher.VerifyAccess();
        var authentication = new LinuxUserAuthentication(dispatcher, appId, systemBus, pam, changed);
        authentication.Started = dispatcher.Observe(authentication.WatchAsync());
        return authentication;
    }

    /// <summary>The app's general action.</summary>
    internal string GeneralAction { get; }

    /// <summary>Completes once the first read finished (or can't be made).</summary>
    internal Task Started { get; private set; } = Task.CompletedTask;

    /// <summary>How long reading <see cref="Biometry"/> leaves the fingers as last read before reading them again.</summary>
    internal TimeSpan FingersInterval { get; set; } = TimeSpan.FromSeconds(1);

    private bool IsDisposed => _disposed.Task.IsCompleted;

    /// <inheritdoc/>
    /// <remarks>
    /// The fingerprint where polkit lets the user be asked and fprintd last said the user has fingers enrolled that
    /// polkit's PAM stack verifies; <see cref="Biometry.None"/> before polkit and fprintd first answered. Reading it
    /// reads the fingers again (see the remarks of the class).
    /// </remarks>
    public Biometry Biometry
    {
        get
        {
            _dispatcher.VerifyAccess();
            if (!_canAuthenticate) return Biometry.None;
            ReadStaleFingers();
            return _hasFingers ? Biometry.Fingerprint : Biometry.None;
        }
    }

    /// <summary>The app became active: the user may have enrolled fingers or deleted them meanwhile.</summary>
    internal void OnAppActivated()
    {
        _dispatcher.VerifyAccess();
        if (!IsDisposed && _canAuthenticate) ReadStaleFingers();
    }

    /// <summary>Reads the fingers again where they were read longer than <see cref="FingersInterval"/> ago and no read is under way.</summary>
    private void ReadStaleFingers()
    {
        if (Stopwatch.GetElapsedTime(_fingersReadAt) >= FingersInterval && _readingFingers is null or { IsCompleted: true }) ReadFingers();
    }

    /// <summary>What the properties say, without reading anything.</summary>
    private (bool CanAuthenticate, bool Fingerprint) Said => (_canAuthenticate, _canAuthenticate && _hasFingers);

    /// <summary>Takes what a read found, and tells the app if that changed what the properties say.</summary>
    private void Take(bool canAuthenticate, bool hasFingers)
    {
        var before = Said;
        _canAuthenticate = canAuthenticate;
        _hasFingers = hasFingers;
        if (Said != before) _changed();
    }

    /// <inheritdoc/>
    /// <remarks>What polkit last said; false before it first answered (see the remarks of the class).</remarks>
    public bool CanAuthenticate
    {
        get
        {
            _dispatcher.VerifyAccess();
            return _canAuthenticate;
        }
    }

    private async Task WatchAsync()
    {
        if (await _systemBus().ConfigureAwait(true) is not { } bus || IsDisposed) return;
        _bus = bus;
        try
        {
            var changed = new DBusMatchRule { Sender = Polkit.AuthorityName, Path = Polkit.AuthorityPath, Interface = Polkit.AuthorityInterface, Member = "Changed" };
            if (!Keep(await bus.AddMatchAsync(changed, _ => ReadAuthority()).ConfigureAwait(true))) return;
            foreach (var name in s_watchedNames)
            {
                var owner = new DBusMatchRule { Sender = DBusConnection.BusName, Path = DBusConnection.BusPath, Interface = DBusConnection.BusInterface, Member = "NameOwnerChanged" };
                owner.Args[0] = name;
                if (!Keep(await bus.AddMatchAsync(owner, OnNameOwnerChanged).ConfigureAwait(true))) return;
            }
        }
        catch (DBusException)
        {
            // Not followed (the connection closed as the run ended): read once all the same.
        }
        await ReadAuthority().ConfigureAwait(true);
        if (_canAuthenticate && _readingFingers is { } fingers) await fingers.ConfigureAwait(true);
    }

    private bool Keep(IDisposable match)
    {
        if (IsDisposed)
        {
            match.Dispose();
            return false;
        }
        _matches.Add(match);
        return true;
    }

    private void OnNameOwnerChanged(DBusMessage signal)
    {
        if (IsDisposed || !signal.HasSignature("sss")) return;
        var reader = signal.GetReader();
        var name = reader.ReadString();
        _ = reader.ReadString();
        var owner = reader.ReadString();
        // polkit restarted, or gone (asked again, it is started); fprintd started, so it is there to ask now, where
        // its exit when idle changes nothing.
        if (name == Polkit.AuthorityName) _ = ReadAuthority();
        else if (name == Fprint.ServiceName && owner.Length > 0) _ = ReadFingers();
    }

    /// <summary>Reads whether the user can be asked, and then their fingers; once more after a read under way where one is under way.</summary>
    private Task ReadAuthority()
    {
        if (_readingAuthority is { IsCompleted: false } reading)
        {
            _readAuthorityAgain = true;
            return reading;
        }
        return _readingAuthority = _dispatcher.Observe(ReadAuthorityAsync());
    }

    private async Task ReadAuthorityAsync()
    {
        do
        {
            _readAuthorityAgain = false;
            var can = await CheckAsync(_bus).ConfigureAwait(true);
            if (IsDisposed) return;
            Take(can, _hasFingers);
            // Not waited for: fprintd not answering leaves polkit's word followed.
            if (can) _ = ReadFingers();
        }
        while (_readAuthorityAgain && !IsDisposed);
    }

    /// <summary>Whether polkit would let the user be asked for the general action (without asking them); false where it can't say.</summary>
    private async Task<bool> CheckAsync(DBusConnection? bus)
    {
        if (bus is not { UniqueName: { } name }) return false;
        try
        {
            var answer = await Polkit.CheckAuthorizationAsync(bus, name, GeneralAction, allowUserInteraction: false, "").ConfigureAwait(true);
            return answer.IsAuthorized || answer.IsChallenge;
        }
        catch (DBusException)
        {
            // No polkit, the action not registered, or the connection closed.
            return false;
        }
    }

    /// <summary>Reads the fingers; once more after a read under way where one is under way.</summary>
    private Task ReadFingers()
    {
        if (_readingFingers is { IsCompleted: false } reading)
        {
            _readFingersAgain = true;
            return reading;
        }
        return _readingFingers = _dispatcher.Observe(ReadFingersAsync());
    }

    private async Task ReadFingersAsync()
    {
        do
        {
            _readFingersAgain = false;
            var has = await HasFingersAsync().ConfigureAwait(true);
            if (IsDisposed) return;
            Take(_canAuthenticate, has);
            _fingersReadAt = Stopwatch.GetTimestamp();
        }
        while (_readFingersAgain && !IsDisposed);
    }

    /// <summary>Whether polkit's PAM stack verifies fingerprints and fprintd has fingers of the user's enrolled on the default reader.</summary>
    private async Task<bool> HasFingersAsync()
    {
        if (_bus is not { } bus) return false;
        // The PAM files are read off the UI thread.
        if (!await Task.Run(() => _pam.Runs(PamService, "auth", FingerprintModule)).ConfigureAwait(true)) return false;
        try
        {
            var device = await Fprint.GetDefaultDeviceAsync(bus).ConfigureAwait(true);
            return (await Fprint.ListEnrolledFingersAsync(bus, device).ConfigureAwait(true)).Length > 0;
        }
        catch (DBusException)
        {
            // No fprintd, no reader, no fingers, or not allowed to list them.
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Checks again whether the user can be asked, then has the agent ask them; the dialog says the message of the
    /// action declared for <paramref name="reason"/>, or the app's general one. Unavailable for biometry only, which
    /// the agent can't be asked for.
    /// </remarks>
    public Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        _dispatcher.VerifyAccess();
        if (biometricsOnly || IsDisposed) return Task.FromResult(AuthenticationResult.Unavailable);
        return AskAsync(reason);
    }

    private async Task<AuthenticationResult> AskAsync(string reason)
    {
        var asking = AskCoreAsync(reason);
        if (await Task.WhenAny(asking, _disposed.Task).ConfigureAwait(true) == asking) return await asking.ConfigureAwait(true);
        // The run ended (the check under way cancelled by its name): whatever polkit still answers is dropped.
        _ = _dispatcher.Observe(asking);
        return AuthenticationResult.Cancelled;
    }

    private async Task<AuthenticationResult> AskCoreAsync(string reason)
    {
        var bus = await _systemBus().ConfigureAwait(true);
        var can = await CheckAsync(bus).ConfigureAwait(true);
        if (IsDisposed) return AuthenticationResult.Cancelled;
        if (_canAuthenticate != can)
        {
            Take(can, _hasFingers);
            if (can) _ = ReadFingers();
        }
        if (!can || bus is not { UniqueName: { } name }) return AuthenticationResult.Unavailable;
        var cancellation = Guid.NewGuid().ToString("N");
        try
        {
            var action = ActionFor(await Polkit.EnumerateActionsAsync(bus).ConfigureAwait(true), reason);
            if (IsDisposed) return AuthenticationResult.Cancelled;
            if (action is null) return AuthenticationResult.Unavailable;
            _pending.Add(cancellation);
            return ResultOf(await Polkit.CheckAuthorizationAsync(bus, name, action, allowUserInteraction: true, cancellation).ConfigureAwait(true));
        }
        catch (DBusException e)
        {
            // Cancelled as the run ended, or the connection closed for it.
            return e.ErrorName == Polkit.CancelledError || IsDisposed ? AuthenticationResult.Cancelled : AuthenticationResult.Unavailable;
        }
        finally
        {
            _pending.Remove(cancellation);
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
        if (general is not null && _undeclared.Add(reason))
            Console.Error.WriteLine($"cis: No polkit action of the app's is declared for the reason \"{reason}\" (a CisAuthenticationReason item), so the dialog says the app's general message.");
        return general;
    }

    /// <summary>The result a check that let the user be asked answered.</summary>
    internal static AuthenticationResult ResultOf(PolkitAuthorization answer) =>
        answer.IsAuthorized ? AuthenticationResult.Succeeded
        : answer.WasDismissed ? AuthenticationResult.Cancelled
        // Still a challenge: no agent was there to ask the user.
        : answer.IsChallenge ? AuthenticationResult.Unavailable
        : AuthenticationResult.Failed;

    /// <summary>
    /// On the UI thread, as the run ends: cancels the checks under way by their names, closing their dialogs, which
    /// complete as cancelled, and stops following polkit and fprintd; the connection is the platform's.
    /// </summary>
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (IsDisposed) return;
        if (_bus is { } bus)
            foreach (var cancellation in _pending) _ = Polkit.CancelCheckAuthorization(bus, cancellation);
        _pending.Clear();
        foreach (var match in _matches) match.Dispose();
        _matches.Clear();
        _canAuthenticate = false;
        _hasFingers = false;
        _disposed.SetResult();
    }
}
