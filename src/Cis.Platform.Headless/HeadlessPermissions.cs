namespace Cis.Platform.Headless;

/// <summary>
/// The permissions the user grants the app (<see cref="IPlatform.Permissions"/>), kept in memory: the test plays the
/// user answering the system's prompt (<see cref="Answer"/>) and changing them in the system's settings
/// (<see cref="SetStatus"/>). As on macOS, the camera, the microphone and the location are asked for in a prompt the request waits on,
/// and only when the app declares why it uses them (<see cref="HeadlessOptions.UsageDescriptions"/>); screen recording
/// and accessibility read <see cref="PermissionStatus.NotDetermined"/> until granted, and a request shows a prompt that
/// leads to the settings and answers at once.
/// </summary>
public sealed class HeadlessPermissions : IPermissions
{
    private readonly HeadlessPlatform _platform;
    private readonly Lock _lock = new();
    private readonly Dictionary<PermissionKind, PermissionStatus> _statuses = new();
    private readonly Dictionary<PermissionKind, TaskCompletionSource<PermissionStatus>> _asking = new();
    private readonly List<PermissionKind> _prompts = new();
    private readonly List<PermissionKind> _settingsOpened = new();

    internal HeadlessPermissions(HeadlessPlatform platform)
    {
        _platform = platform;
        foreach (var (permission, status) in platform.Options.PermissionStatuses) _statuses[permission] = status;
    }

    /// <summary>The permissions the system is asking the user for now, waiting on <see cref="Answer"/>.</summary>
    public IReadOnlyList<PermissionKind> Asking
    {
        get
        {
            lock (_lock) return [.. _asking.Keys];
        }
    }

    /// <summary>Every prompt the system showed, in order: those the user answered too, and those that lead to the settings.</summary>
    public IReadOnlyList<PermissionKind> Prompts
    {
        get
        {
            lock (_lock) return [.. _prompts];
        }
    }

    /// <summary>The permissions whose settings the app opened (<see cref="OpenSettings"/>), in order.</summary>
    public IReadOnlyList<PermissionKind> SettingsOpened
    {
        get
        {
            lock (_lock) return [.. _settingsOpened];
        }
    }

    /// <inheritdoc/>
    public PermissionStatus Status(PermissionKind permission)
    {
        lock (_lock) return _statuses.GetValueOrDefault(permission);
    }

    /// <inheritdoc/>
    public Task<PermissionStatus> RequestAsync(PermissionKind permission)
    {
        _platform.Dispatcher.VerifyAccess();
        if (permission is PermissionKind.Camera or PermissionKind.Microphone or PermissionKind.Location && !_platform.Options.UsageDescriptions.Contains(permission))
        {
            throw new InvalidOperationException(
                $"The app doesn't declare why it uses the {Name(permission)}, which the system requires before it asks.");
        }
        lock (_lock)
        {
            var status = _statuses.GetValueOrDefault(permission);
            if (status != PermissionStatus.NotDetermined) return Task.FromResult(status);
            if (_asking.TryGetValue(permission, out var asking)) return asking.Task;
            _prompts.Add(permission);
            // Screen recording and accessibility: the prompt only leads to the settings; the request answers at once.
            if (permission is PermissionKind.ScreenRecording or PermissionKind.Accessibility) return Task.FromResult(status);
            var answer = new TaskCompletionSource<PermissionStatus>();
            _asking[permission] = answer;
            return answer.Task;
        }
    }

    /// <inheritdoc/>
    public void OpenSettings(PermissionKind permission)
    {
        _platform.Dispatcher.VerifyAccess();
        lock (_lock) _settingsOpened.Add(permission);
    }

    /// <summary>The user answers the system's prompt for <paramref name="permission"/>: the request completes in posted work.</summary>
    /// <exception cref="InvalidOperationException">The system isn't asking for it (<see cref="Asking"/>).</exception>
    public void Answer(PermissionKind permission, bool allow)
    {
        TaskCompletionSource<PermissionStatus> asking;
        var status = allow ? PermissionStatus.Granted : PermissionStatus.Denied;
        lock (_lock)
        {
            if (!_asking.Remove(permission, out asking!)) throw new InvalidOperationException($"The system isn't asking for the {Name(permission)}.");
            _statuses[permission] = status;
        }
        _platform.Dispatcher.Post(() => asking.SetResult(status));
    }

    /// <summary>
    /// The user changes <paramref name="permission"/> in the system's settings (or a policy does): screen recording
    /// taken away ends the recordings going on (<see cref="RecordingEndReason.PermissionRevoked"/>), the location the
    /// telling of it.
    /// </summary>
    public void SetStatus(PermissionKind permission, PermissionStatus status)
    {
        lock (_lock) _statuses[permission] = status;
        if (permission is PermissionKind.ScreenRecording or PermissionKind.Location) _platform.PermissionChanged();
    }

    private static string Name(PermissionKind permission) => permission switch
    {
        PermissionKind.Camera => "camera",
        PermissionKind.Microphone => "microphone",
        PermissionKind.ScreenRecording => "screen recording",
        PermissionKind.Location => "location",
        _ => "accessibility interfaces",
    };
}

/// <summary>
/// Asking the user to authenticate (<see cref="IPlatform.UserAuthentication"/>), played by the test: a request waits for
/// <see cref="Answer"/>, as the system's prompt waits for the user. The device's sensor and password are the options'
/// (<see cref="HeadlessOptions.Biometry"/>, <see cref="HeadlessOptions.HasDevicePassword"/>) until the test changes them
/// (<see cref="SetDevice"/>), and are known from the start: the read a real platform makes off the UI thread is one
/// that answered before the launch.
/// </summary>
public sealed class HeadlessUserAuthentication : IUserAuthentication
{
    private readonly HeadlessPlatform _platform;
    private TaskCompletionSource<AuthenticationResult>? _asking;
    private bool _hasDevicePassword;
    private Biometry _biometry;

    internal HeadlessUserAuthentication(HeadlessPlatform platform)
    {
        _platform = platform;
        _hasDevicePassword = platform.Options.HasDevicePassword;
        _biometry = platform.Options.Biometry;
    }

    /// <inheritdoc/>
    public Biometry Biometry => _biometry;

    /// <inheritdoc/>
    public bool CanAuthenticate => _hasDevicePassword || _biometry != Biometry.None;

    /// <summary>
    /// Changes the device's password and enrolled biometry, as the user setting them up or removing them in the system's
    /// settings does, and tells the application (<see cref="SystemEvent.UserAuthenticationChanged"/>) if that changed
    /// <see cref="CanAuthenticate"/> or <see cref="Biometry"/>.
    /// </summary>
    public void SetDevice(bool hasDevicePassword, Biometry biometry)
    {
        _platform.Dispatcher.VerifyAccess();
        var before = (CanAuthenticate, Biometry);
        _hasDevicePassword = hasDevicePassword;
        _biometry = biometry;
        if ((CanAuthenticate, Biometry) != before) _platform.TellSystem(SystemEvent.UserAuthenticationChanged);
    }

    /// <summary>The prompt the system shows now: its reason and whether only biometry will do; null when none is up.</summary>
    public (string Reason, bool BiometricsOnly)? Asking { get; private set; }

    /// <summary>How many times the app asked the user to authenticate, the prompts that never showed (unavailable) too.</summary>
    public int Requests { get; private set; }

    /// <inheritdoc/>
    /// <remarks>A request while a prompt is up cancels the earlier one, as the system replaces its prompt.</remarks>
    public Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        _platform.Dispatcher.VerifyAccess();
        Requests++;
        if (!CanAuthenticate || (biometricsOnly && Biometry == Biometry.None)) return Task.FromResult(AuthenticationResult.Unavailable);
        if (_asking is { } earlier)
        {
            _platform.Dispatcher.Post(() => earlier.SetResult(AuthenticationResult.Cancelled));
        }
        _asking = new TaskCompletionSource<AuthenticationResult>();
        Asking = (reason, biometricsOnly);
        return _asking.Task;
    }

    /// <summary>The user answers the prompt: the request completes in posted work.</summary>
    /// <exception cref="InvalidOperationException">No prompt is up (<see cref="Asking"/>).</exception>
    public void Answer(AuthenticationResult result)
    {
        var asking = _asking ?? throw new InvalidOperationException("The system isn't asking the user to authenticate.");
        _asking = null;
        Asking = null;
        _platform.Dispatcher.Post(() => asking.SetResult(result));
    }
}
