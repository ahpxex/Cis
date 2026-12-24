using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The privacy permissions (<see cref="IPermissions"/>), as macOS's TCC keeps them: the camera and microphone through
/// <c>AVCaptureDevice</c>, the location through <c>CLLocationManager</c> (<see cref="MacLocation"/>), screen recording
/// through CoreGraphics' preflight and request, accessibility through HIServices' trust check. The settings are the
/// Privacy &amp; Security panes of System Settings.
/// </summary>
/// <remarks>
/// <para>
/// Asking for the camera or microphone without the usage description in the bundle's Info.plist makes the system end
/// the process, and asking for the location without one does nothing, so the request checks the main bundle for it first
/// and throws instead; a process outside a bundle has none. The status reads ask nothing and show nothing.
/// </para>
/// <para>
/// Screen recording and accessibility have no answer to wait for: the system's prompt (shown once per app) leads the
/// user to System Settings, and a status read tells only granted or not.
/// </para>
/// </remarks>
internal sealed unsafe partial class MacPermissions(MacPlatform platform) : IPermissions
{
    // AVCaptureDevice.h: AVAuthorizationStatus.
    private const nint NotDetermined = 0;
    private const nint Restricted = 1;
    private const nint Denied = 2;

    /// <inheritdoc/>
    public PermissionStatus Status(PermissionKind permission) => permission == PermissionKind.Location ? platform.Location.Status : Read(permission);

    /// <summary>
    /// The status of <paramref name="permission"/> as TCC says now; asks nothing, on any thread. The location's isn't
    /// among them: a location manager, which the UI thread has, says it (<see cref="MacLocation.Status"/>).
    /// </summary>
    internal static PermissionStatus Read(PermissionKind permission)
    {
        switch (permission)
        {
            case PermissionKind.Camera:
            case PermissionKind.Microphone:
                using (AutoreleasePool.Push())
                {
                    // The media type first: reading it loads AVFoundation, whose class this looks up.
                    var type = MediaType(permission);
                    return StatusOf(Msg.Send(ObjCRuntime.GetClass("AVCaptureDevice"), Sel.Get("authorizationStatusForMediaType:"), type));
                }
            case PermissionKind.ScreenRecording:
                return CGPreflightScreenCaptureAccess() ? PermissionStatus.Granted : PermissionStatus.NotDetermined;
            case PermissionKind.Accessibility:
                return AXIsProcessTrusted() != 0 ? PermissionStatus.Granted : PermissionStatus.NotDetermined;
            default:
                throw new ArgumentOutOfRangeException(nameof(permission), permission, "Not a permission.");
        }
    }

    /// <inheritdoc/>
    public Task<PermissionStatus> RequestAsync(PermissionKind permission)
    {
        platform.Dispatcher.VerifyAccess();
        var status = Status(permission);
        if (permission == PermissionKind.Location)
        {
            CheckDeclared(permission);
            return status == PermissionStatus.NotDetermined ? platform.Location.RequestAsync() : Task.FromResult(status);
        }
        if (permission is PermissionKind.Camera or PermissionKind.Microphone)
        {
            CheckDeclared(permission);
            if (status != PermissionStatus.NotDetermined) return Task.FromResult(status);
            using var pool = AutoreleasePool.Push();
            var type = MediaType(permission);
            var pending = new Pending<PermissionStatus>(platform.Dispatcher);
            var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, byte, void>)&Answered, pending);
            try
            {
                Msg.SendVoid(ObjCRuntime.GetClass("AVCaptureDevice"), Sel.Get("requestAccessForMediaType:completionHandler:"), type, block);
            }
            finally
            {
                EscapingBlock.Release(block);
            }
            return pending.Task;
        }
        if (status == PermissionStatus.Granted) return Task.FromResult(status);
        var granted = permission == PermissionKind.ScreenRecording ? CGRequestScreenCaptureAccess() : PromptForAccessibility();
        return Task.FromResult(granted ? PermissionStatus.Granted : PermissionStatus.NotDetermined);
    }

    /// <inheritdoc/>
    /// <remarks>The pane's <c>x-apple.systempreferences:</c> URL, opened in System Settings.</remarks>
    public void OpenSettings(PermissionKind permission)
    {
        var pane = permission switch
        {
            PermissionKind.Camera => "Privacy_Camera",
            PermissionKind.Microphone => "Privacy_Microphone",
            PermissionKind.ScreenRecording => "Privacy_ScreenCapture",
            PermissionKind.Accessibility => "Privacy_Accessibility",
            PermissionKind.Location => "Privacy_LocationServices",
            _ => throw new ArgumentOutOfRangeException(nameof(permission), permission, "Not a permission."),
        };
        platform.OpenUrl(new Uri("x-apple.systempreferences:com.apple.preference.security?" + pane));
    }

    /// <summary>Throws unless the main bundle says why the app uses <paramref name="permission"/> (the camera, the microphone or the location).</summary>
    internal static void CheckDeclared(PermissionKind permission)
    {
        var key = UsageDescriptionKey(permission);
        if (Declares(key)) return;
        throw new InvalidOperationException(
            permission == PermissionKind.Location
                ? $"The app doesn't declare why it uses the location: its bundle's Info.plist has no {key} (CisUsageDescription), without which macOS doesn't ask the user."
                : $"The app doesn't declare why it uses the {(permission == PermissionKind.Camera ? "camera" : "microphone")}: its bundle's Info.plist has no {key} (CisUsageDescription), without which macOS ends an app that asks.");
    }

    /// <summary>The Info.plist key that says why the app uses <paramref name="permission"/>.</summary>
    internal static string UsageDescriptionKey(PermissionKind permission) => permission switch
    {
        PermissionKind.Camera => "NSCameraUsageDescription",
        PermissionKind.Location => "NSLocationWhenInUseUsageDescription",
        _ => "NSMicrophoneUsageDescription",
    };

    internal static PermissionStatus StatusOf(nint status) => status switch
    {
        NotDetermined => PermissionStatus.NotDetermined,
        Restricted => PermissionStatus.Restricted,
        Denied => PermissionStatus.Denied,
        _ => PermissionStatus.Granted,
    };

    // Whether the main bundle's Info.plist has a non-empty string for key.
    private static bool Declares(string key)
    {
        using var pool = AutoreleasePool.Push();
        var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle"));
        if (bundle == 0) return false;
        var value = Msg.Send(bundle, Sel.Get("objectForInfoDictionaryKey:"), NSString.Create(key));
        return value != 0 && Msg.SendBool(value, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSString")) && NSString.ToManaged(value).Length > 0;
    }

    private static nint MediaType(PermissionKind permission) =>
        Frameworks.ReadPointerConstant(Frameworks.AVFoundationHandle, permission == PermissionKind.Camera ? "AVMediaTypeVideo" : "AVMediaTypeAudio");

    // The system's prompt that leads to the Accessibility pane: AXIsProcessTrustedWithOptions with
    // kAXTrustedCheckOptionPrompt true. Answers whether the process is trusted now.
    private static bool PromptForAccessibility()
    {
        using var pool = AutoreleasePool.Push();
        var key = Frameworks.ReadPointerConstant(Frameworks.ApplicationServicesHandle, "kAXTrustedCheckOptionPrompt");
        var yes = Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithBool:"), true);
        var options = Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionaryWithObject:forKey:"), yes, key);
        return AXIsProcessTrustedWithOptions(options) != 0;
    }

    [UnmanagedCallersOnly]
    private static void Answered(nint block, byte granted)
    {
        try
        {
            ((Pending<PermissionStatus>)EscapingBlock.GetTarget(block)).Complete(granted != 0 ? PermissionStatus.Granted : PermissionStatus.Denied);
        }
        catch (Exception e)
        {
            MacPlatform.ReportFailure(e);
        }
    }

    [LibraryImport(Frameworks.CoreGraphics)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CGPreflightScreenCaptureAccess();

    [LibraryImport(Frameworks.CoreGraphics)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CGRequestScreenCaptureAccess();

    // HIServices' Boolean is an unsigned char.
    [LibraryImport(Frameworks.ApplicationServices)]
    private static partial byte AXIsProcessTrusted();

    [LibraryImport(Frameworks.ApplicationServices)]
    private static partial byte AXIsProcessTrustedWithOptions(nint options);
}
