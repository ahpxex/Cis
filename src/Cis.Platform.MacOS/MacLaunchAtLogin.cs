using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The app as a login item (<see cref="ILaunchAtLogin"/>): ServiceManagement's <c>SMAppService.mainAppService</c>
/// (macOS 13 and later), which the system lists in General &gt; Login Items, where the user can turn it off.
/// </summary>
/// <remarks>Constants are from the SDK's ServiceManagement headers (SMAppService.h, SMErrors.h).</remarks>
internal sealed class MacLaunchAtLogin : ILaunchAtLogin
{
    // SMAppServiceStatus (besides these, NotRegistered 0 and NotFound 3).
    private const nint StatusEnabled = 1;
    private const nint StatusRequiresApproval = 2;

    // SMErrors.h: kSMErrorJobNotFound (unregistering what isn't), kSMErrorLaunchDeniedByUser (registered, waiting for
    // the user), kSMErrorAlreadyRegistered.
    private const nint ErrorJobNotFound = 6;
    private const nint ErrorLaunchDeniedByUser = 11;
    private const nint ErrorAlreadyRegistered = 12;

    private readonly MacPlatform _platform;

    private MacLaunchAtLogin(MacPlatform platform) => _platform = platform;

    /// <summary>The app's login item; null outside an app bundle, or before macOS 13.</summary>
    public static MacLaunchAtLogin? Create(MacPlatform platform)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(13) || !MacNotifications.IsAvailable()) return null;
        Frameworks.EnsureServiceManagementLoaded();
        return new MacLaunchAtLogin(platform);
    }

    private static nint Service => Msg.Send(ObjCRuntime.GetClass("SMAppService"), Sel.Get("mainAppService"));

    public LaunchAtLoginStatus Status
    {
        get
        {
            _platform.Dispatcher.VerifyAccess();
            using var pool = AutoreleasePool.Push();
            return StatusOf(Msg.Send(Service, Sel.Get("status")));
        }
    }

    /// <summary>What <paramref name="status"/> (an <c>SMAppServiceStatus</c>) means for the app.</summary>
    internal static LaunchAtLoginStatus StatusOf(nint status) => status switch
    {
        StatusEnabled => LaunchAtLoginStatus.On,
        StatusRequiresApproval => LaunchAtLoginStatus.NeedsApproval,
        // Not registered, or not found (the bundle moved since): the system opens nothing.
        _ => LaunchAtLoginStatus.Off,
    };

    public LaunchAtLoginStatus Enable() => Change("registerAndReturnError:", ErrorAlreadyRegistered, "open the app at login");

    public LaunchAtLoginStatus Disable() => Change("unregisterAndReturnError:", ErrorJobNotFound, "stop opening the app at login");

    /// <summary>
    /// Asks the service to change; an error that says it is so already, or that the user has to allow it, isn't a
    /// refusal: the status then says where it stands.
    /// </summary>
    private unsafe LaunchAtLoginStatus Change(string selector, nint alreadyCode, string what)
    {
        _platform.Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var service = Service;
        nint error = 0;
        if (!Msg.SendBool(service, Sel.Get(selector), (nint)(&error)))
        {
            var code = error == 0 ? 0 : Msg.Send(error, Sel.Get("code"));
            if (code != alreadyCode && code != ErrorLaunchDeniedByUser)
            {
                var description = error == 0 ? "no reason given" : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));
                throw new InvalidOperationException($"macOS didn't {what} (error {code}): {description}");
            }
        }
        return StatusOf(Msg.Send(service, Sel.Get("status")));
    }

    public void OpenSettings()
    {
        _platform.Dispatcher.VerifyAccess();
        Msg.SendVoid(ObjCRuntime.GetClass("SMAppService"), Sel.Get("openSystemSettingsLoginItems"));
    }
}
