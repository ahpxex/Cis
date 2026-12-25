using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>Paths of the Apple system frameworks the backends bind to, and lazy loading of them.</summary>
internal static class Frameworks
{
    public const string Foundation = "/System/Library/Frameworks/Foundation.framework/Foundation";
    public const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    public const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    public const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    public const string QuartzCore = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";
    public const string Metal = "/System/Library/Frameworks/Metal.framework/Metal";
    public const string CoreText = "/System/Library/Frameworks/CoreText.framework/CoreText";
    public const string UniformTypeIdentifiers = "/System/Library/Frameworks/UniformTypeIdentifiers.framework/UniformTypeIdentifiers";
    public const string UserNotifications = "/System/Library/Frameworks/UserNotifications.framework/UserNotifications";
    public const string Security = "/System/Library/Frameworks/Security.framework/Security";
    public const string ServiceManagement = "/System/Library/Frameworks/ServiceManagement.framework/ServiceManagement";
    public const string CoreLocation = "/System/Library/Frameworks/CoreLocation.framework/CoreLocation";
    public const string AVFoundation = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";
    public const string AVFAudio = "/System/Library/Frameworks/AVFAudio.framework/AVFAudio";
    public const string LocalAuthentication = "/System/Library/Frameworks/LocalAuthentication.framework/LocalAuthentication";
    public const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    public const string ScreenCaptureKit = "/System/Library/Frameworks/ScreenCaptureKit.framework/ScreenCaptureKit";
    public const string CoreMedia = "/System/Library/Frameworks/CoreMedia.framework/CoreMedia";
    public const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    public const string PDFKit = "/System/Library/Frameworks/PDFKit.framework/PDFKit";
    public const string MediaPlayer = "/System/Library/Frameworks/MediaPlayer.framework/MediaPlayer";
    public const string GameController = "/System/Library/Frameworks/GameController.framework/GameController";
    public const string CoreHaptics = "/System/Library/Frameworks/CoreHaptics.framework/CoreHaptics";
    public const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    public const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    public const string QuickLookThumbnailing = "/System/Library/Frameworks/QuickLookThumbnailing.framework/QuickLookThumbnailing";
    public const string QuickLookUI = "/System/Library/Frameworks/Quartz.framework/Frameworks/QuickLookUI.framework/QuickLookUI";
    public const string WebKit = "/System/Library/Frameworks/WebKit.framework/WebKit";
    public const string AuthenticationServices = "/System/Library/Frameworks/AuthenticationServices.framework/AuthenticationServices";
    public const string Accessibility = "/System/Library/Frameworks/Accessibility.framework/Accessibility";

    private static readonly Lazy<nint> s_appKit = new(() => NativeLibrary.Load(AppKit));
    private static readonly Lazy<nint> s_foundation = new(() => NativeLibrary.Load(Foundation));
    private static readonly Lazy<nint> s_coreFoundation = new(() => NativeLibrary.Load(CoreFoundation));
    private static readonly Lazy<nint> s_coreGraphics = new(() => NativeLibrary.Load(CoreGraphics));
    private static readonly Lazy<nint> s_quartzCore = new(() => NativeLibrary.Load(QuartzCore));
    private static readonly Lazy<nint> s_metal = new(() => NativeLibrary.Load(Metal));
    private static readonly Lazy<nint> s_coreText = new(() => NativeLibrary.Load(CoreText));
    private static readonly Lazy<nint> s_uniformTypeIdentifiers = new(() => NativeLibrary.Load(UniformTypeIdentifiers));
    private static readonly Lazy<nint> s_userNotifications = new(() => NativeLibrary.Load(UserNotifications));
    private static readonly Lazy<nint> s_security = new(() => NativeLibrary.Load(Security));
    private static readonly Lazy<nint> s_serviceManagement = new(() => NativeLibrary.Load(ServiceManagement));
    private static readonly Lazy<nint> s_coreLocation = new(() => NativeLibrary.Load(CoreLocation));
    private static readonly Lazy<nint> s_avFoundation = new(() => NativeLibrary.Load(AVFoundation));
    private static readonly Lazy<nint> s_avfAudio = new(() => NativeLibrary.Load(AVFAudio));
    private static readonly Lazy<nint> s_localAuthentication = new(() => NativeLibrary.Load(LocalAuthentication));
    private static readonly Lazy<nint> s_applicationServices = new(() => NativeLibrary.Load(ApplicationServices));
    private static readonly Lazy<nint> s_screenCaptureKit = new(() => NativeLibrary.Load(ScreenCaptureKit));
    private static readonly Lazy<nint> s_pdfKit = new(() => NativeLibrary.Load(PDFKit));
    private static readonly Lazy<nint> s_mediaPlayer = new(() => NativeLibrary.Load(MediaPlayer));
    private static readonly Lazy<nint> s_gameController = new(() => NativeLibrary.Load(GameController));
    private static readonly Lazy<nint> s_coreHaptics = new(() => NativeLibrary.Load(CoreHaptics));
    private static readonly Lazy<nint> s_quickLookThumbnailing = new(() => NativeLibrary.Load(QuickLookThumbnailing));
    private static readonly Lazy<nint> s_quickLookUI = new(() => NativeLibrary.Load(QuickLookUI));
    private static readonly Lazy<nint> s_webKit = new(() => NativeLibrary.Load(WebKit));
    private static readonly Lazy<nint> s_authenticationServices = new(() => NativeLibrary.Load(AuthenticationServices));
    private static readonly Lazy<nint> s_accessibility = new(() => NativeLibrary.TryLoad(Accessibility, out var handle) ? handle : 0);

    /// <summary>Loads AppKit (which pulls in Foundation) so its classes become visible to <c>objc_getClass</c>.</summary>
    public static void EnsureAppKitLoaded() => _ = s_appKit.Value;

    public static void EnsureQuartzCoreLoaded() => _ = s_quartzCore.Value;

    public static void EnsureMetalLoaded() => _ = s_metal.Value;

    /// <summary>Loads UniformTypeIdentifiers, whose <c>UTType</c> names kinds of files (macOS 11 and later).</summary>
    public static void EnsureUniformTypeIdentifiersLoaded() => _ = s_uniformTypeIdentifiers.Value;

    /// <summary>Loads ServiceManagement, whose <c>SMAppService</c> makes the app a login item (macOS 13 and later).</summary>
    public static void EnsureServiceManagementLoaded() => _ = s_serviceManagement.Value;

    /// <summary>Loads UserNotifications, whose <c>UNUserNotificationCenter</c> posts the app's notifications (macOS 10.14 and later).</summary>
    public static void EnsureUserNotificationsLoaded() => _ = s_userNotifications.Value;

    public static nint UserNotificationsHandle => s_userNotifications.Value;

    /// <summary>
    /// AVFoundation, whose <c>AVCaptureDevice</c> asks for the camera and microphone and whose players, recorders and
    /// capture sessions the media backend uses; loading it makes its classes visible (AVFAudio's too, which it re-exports).
    /// </summary>
    public static nint AVFoundationHandle => s_avFoundation.Value;

    /// <summary>AVFAudio, whose <c>AVAudioRecorder</c> records the microphone and whose constants name its settings.</summary>
    public static nint AVFAudioHandle => s_avfAudio.Value;

    /// <summary>MediaPlayer, whose <c>MPNowPlayingInfoCenter</c> shows what the app plays and whose <c>MPRemoteCommandCenter</c> hears the media keys.</summary>
    public static nint MediaPlayerHandle => s_mediaPlayer.Value;

    /// <summary>GameController, whose <c>GCController</c> is a gamepad.</summary>
    public static nint GameControllerHandle => s_gameController.Value;

    /// <summary>CoreHaptics, whose engines run a gamepad's motors.</summary>
    public static nint CoreHapticsHandle => s_coreHaptics.Value;

    /// <summary>Loads LocalAuthentication, whose <c>LAContext</c> asks the user to authenticate.</summary>
    public static void EnsureLocalAuthenticationLoaded() => _ = s_localAuthentication.Value;

    /// <summary>Loads CoreLocation, whose <c>CLLocationManager</c> tells where the device is.</summary>
    public static void EnsureCoreLocationLoaded() => _ = s_coreLocation.Value;

    /// <summary>Loads WebKit, whose <c>WKWebView</c> shows web pages; only an app that shows one pays for it.</summary>
    public static void EnsureWebKitLoaded() => _ = s_webKit.Value;

    /// <summary>Loads AuthenticationServices, whose <c>ASWebAuthenticationSession</c> signs in through the user's browser.</summary>
    public static void EnsureAuthenticationServicesLoaded() => _ = s_authenticationServices.Value;

    /// <summary>Loads PDFKit, whose <c>PDFDocument</c> reads a PDF and prints it.</summary>
    public static void EnsurePDFKitLoaded() => _ = s_pdfKit.Value;

    /// <summary>Loads QuickLookThumbnailing, whose <c>QLThumbnailGenerator</c> makes pictures of what is in files (macOS 10.15 and later).</summary>
    public static void EnsureQuickLookThumbnailingLoaded() => _ = s_quickLookThumbnailing.Value;

    /// <summary>Loads QuickLookUI, whose <c>QLPreviewPanel</c> shows previews of files.</summary>
    public static void EnsureQuickLookUILoaded() => _ = s_quickLookUI.Value;

    /// <summary>ApplicationServices, whose HIServices answer whether the process may use the accessibility interfaces.</summary>
    public static nint ApplicationServicesHandle => s_applicationServices.Value;

    /// <summary>
    /// ScreenCaptureKit, whose <c>SCShareableContent</c>, <c>SCScreenshotManager</c> and <c>SCStream</c> capture the
    /// screens (macOS 12.3 and later); loading it makes its classes visible, and asks the user nothing.
    /// </summary>
    public static nint ScreenCaptureKitHandle => s_screenCaptureKit.Value;

    /// <summary>
    /// Accessibility, whose <c>AXSettings</c> functions answer the user's accessibility settings apps follow (macOS 14
    /// and later, some later still: look each export up); 0 where it doesn't load.
    /// </summary>
    public static nint AccessibilityHandle => s_accessibility.Value;

    public static nint AppKitHandle => s_appKit.Value;
    public static nint FoundationHandle => s_foundation.Value;
    public static nint CoreFoundationHandle => s_coreFoundation.Value;
    public static nint CoreGraphicsHandle => s_coreGraphics.Value;
    public static nint QuartzCoreHandle => s_quartzCore.Value;
    public static nint MetalHandle => s_metal.Value;
    public static nint CoreTextHandle => s_coreText.Value;
    public static nint SecurityHandle => s_security.Value;

    /// <summary>Reads an exported Objective-C object constant such as <c>NSRunLoopCommonModes</c>.</summary>
    public static unsafe nint ReadPointerConstant(nint library, string symbol) =>
        *(nint*)NativeLibrary.GetExport(library, symbol);
}
