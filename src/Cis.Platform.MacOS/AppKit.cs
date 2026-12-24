using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>AppKit constants (from the SDK headers) used by the backend.</summary>
internal static class NS
{
    // NSWindowStyleMask
    public const nint WindowStyleTitled = 1 << 0;
    public const nint WindowStyleClosable = 1 << 1;
    public const nint WindowStyleMiniaturizable = 1 << 2;
    public const nint WindowStyleResizable = 1 << 3;
    public const nint WindowStyleBorderless = 0;
    public const nint WindowStyleUtility = 1 << 4;
    public const nint WindowStyleNonactivatingPanel = 1 << 7;
    public const nint WindowStyleFullScreen = 1 << 14;
    public const nint WindowStyleFullSizeContentView = 1 << 15;

    // NSWindowButton
    public const nint WindowCloseButton = 0;
    public const nint WindowMiniaturizeButton = 1;
    public const nint WindowZoomButton = 2;

    // NSVisualEffectMaterial, NSVisualEffectBlendingMode, NSVisualEffectState
    public const nint VisualEffectMaterialMenu = 5;
    public const nint VisualEffectMaterialSidebar = 7;
    public const nint VisualEffectMaterialHudWindow = 13;
    public const nint VisualEffectMaterialUnderWindowBackground = 21;
    public const nint VisualEffectBlendingBehindWindow = 0;
    public const nint VisualEffectStateFollowsWindowActiveState = 0;
    public const nint VisualEffectStateActive = 1;

    // NSAutoresizingMaskOptions: NSViewWidthSizable | NSViewHeightSizable
    public const nint ViewSizesWithSuperview = 2 | 16;

    // NSWindowTabbingMode
    public const nint WindowTabbingModeAutomatic = 0;
    public const nint WindowTabbingModePreferred = 1;
    public const nint WindowTabbingModeDisallowed = 2;

    // NSWindowOrderingMode
    public const nint WindowAbove = 1;

    // NSWindowTitleVisibility
    public const nint WindowTitleHidden = 1;

    public const nint BackingStoreBuffered = 2;
    public const nint ApplicationActivationPolicyRegular = 0;
    public const nint ApplicationActivationPolicyAccessory = 1;
    public const nint ApplicationActivationPolicyProhibited = 2;
    public const nint WindowOcclusionStateVisible = 1 << 1;

    // NSWindowLevel (kCGNormalWindowLevel, kCGFloatingWindowLevel)
    public const nint NormalWindowLevel = 0;
    public const nint FloatingWindowLevel = 3;

    // NSWindowAnimationBehavior
    public const nint WindowAnimationBehaviorNone = 2;

    // NSWindowCollectionBehavior
    public const nint WindowCollectionCanJoinAllSpaces = 1 << 0;
    public const nint WindowCollectionManaged = 1 << 2;
    public const nint WindowCollectionTransient = 1 << 3;
    public const nint WindowCollectionParticipatesInCycle = 1 << 5;
    public const nint WindowCollectionIgnoresCycle = 1 << 6;
    public const nint WindowCollectionFullScreenPrimary = 1 << 7;
    public const nint WindowCollectionFullScreenAuxiliary = 1 << 8;
    public const nint WindowCollectionFullScreenNone = 1 << 9;

    // NSApplicationPresentationOptions
    public const nint PresentationDefault = 0;
    public const nint PresentationHideDock = 1 << 1;
    public const nint PresentationHideMenuBar = 1 << 3;
    public const nint PresentationDisableAppleMenu = 1 << 4;
    public const nint PresentationDisableProcessSwitching = 1 << 5;
    public const nint PresentationDisableForceQuit = 1 << 6;
    public const nint PresentationDisableSessionTermination = 1 << 7;
    public const nint PresentationDisableHideApplication = 1 << 8;
    public const nint PresentationFullScreen = 1 << 10;

    // NSWindowSharingType
    public const nint WindowSharingNone = 0;
    public const nint WindowSharingReadOnly = 1;

    // NSApplicationTerminateReply
    public const nint TerminateCancel = 0;
    public const nint TerminateNow = 1;

    // NSEventType
    public const nint EventTypeLeftMouseDown = 1;
    public const nint EventTypeLeftMouseUp = 2;
    public const nint EventTypeRightMouseDown = 3;
    public const nint EventTypeRightMouseUp = 4;
    public const nint EventTypeMouseMoved = 5;
    public const nint EventTypeLeftMouseDragged = 6;
    public const nint EventTypeRightMouseDragged = 7;
    public const nint EventTypeKeyDown = 10;
    public const nint EventTypeKeyUp = 11;
    public const nint EventTypeFlagsChanged = 12;
    public const nint EventTypeApplicationDefined = 15;

    // NSEventModifierFlags
    public const nint ModifierCapsLock = 1 << 16;
    public const nint ModifierShift = 1 << 17;
    public const nint ModifierControl = 1 << 18;
    public const nint ModifierOption = 1 << 19;
    public const nint ModifierCommand = 1 << 20;
    public const nint ModifierNumericPad = 1 << 21;
    public const nint ModifierFunction = 1 << 23;

    // Device-dependent modifier bits (IOKit's NX_DEVICE*KEYMASK), which tell the left and right keys apart.
    public const nint DeviceLeftControl = 0x0001;
    public const nint DeviceLeftShift = 0x0002;
    public const nint DeviceRightShift = 0x0004;
    public const nint DeviceLeftCommand = 0x0008;
    public const nint DeviceRightCommand = 0x0010;
    public const nint DeviceLeftOption = 0x0020;
    public const nint DeviceRightOption = 0x0040;
    public const nint DeviceRightControl = 0x2000;

    // NSEventPhase
    public const nint PhaseBegan = 1 << 0;
    public const nint PhaseStationary = 1 << 1;
    public const nint PhaseChanged = 1 << 2;
    public const nint PhaseEnded = 1 << 3;
    public const nint PhaseCancelled = 1 << 4;
    public const nint PhaseMayBegin = 1 << 5;

    public const short EventSubtypeTabletPoint = 1;

    // NSTrackingAreaOptions
    public const nint TrackingMouseEnteredAndExited = 0x01;
    public const nint TrackingMouseMoved = 0x02;
    public const nint TrackingCursorUpdate = 0x04;
    public const nint TrackingActiveInActiveApp = 0x40;
    public const nint TrackingInVisibleRect = 0x200;
    public const nint TrackingEnabledDuringMouseDrag = 0x400;

    public const nint PixelFormatBGRA8Unorm = 80;
}

/// <summary>Insets of a view (<c>NSEdgeInsets</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NSEdgeInsets
{
    public double Top, Left, Bottom, Right;
}

/// <summary><c>objc_msgSend</c> prototypes the shared <see cref="Msg"/> does not cover: narrow results and AppKit's long selectors.</summary>
internal static unsafe class AppKitMsg
{
    private static readonly nint s_stret =
        RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? NativeLibrary.GetExport(NativeLibrary.Load(ObjCRuntime.LibObjC), "objc_msgSend_stret")
            : 0;

    /// <summary>For methods returning <c>unsigned short</c> (<c>keyCode</c>, <c>characterAtIndex:</c>): the upper bits of the register are undefined.</summary>
    public static ushort SendUInt16(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, ushort>)Msg.Handle)(obj, sel);

    public static ushort SendUInt16(nint obj, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, ushort>)Msg.Handle)(obj, sel, a);

    public static short SendInt16(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, short>)Msg.Handle)(obj, sel);

    public static NSEdgeInsets SendEdgeInsets(nint obj, nint sel)
    {
        // 32 bytes: four doubles in registers on arm64 (a homogeneous aggregate), returned through memory on x86-64.
        if (s_stret != 0)
        {
            NSEdgeInsets result;
            ((delegate* unmanaged<NSEdgeInsets*, nint, nint, void>)s_stret)(&result, obj, sel);
            return result;
        }
        return ((delegate* unmanaged<nint, nint, NSEdgeInsets>)Msg.Handle)(obj, sel);
    }

    /// <summary><c>-[NSTrackingArea initWithRect:options:owner:userInfo:]</c>.</summary>
    public static nint InitTrackingArea(nint area, CGRect rect, nint options, nint owner) =>
        ((delegate* unmanaged<nint, nint, CGRect, nint, nint, nint, nint>)Msg.Handle)(area, Sel.Get("initWithRect:options:owner:userInfo:"), rect, options, owner, 0);

    /// <summary>An application-defined event that does nothing but wake <c>-[NSApplication run]</c>.</summary>
    public static nint WakeUpEvent() =>
        ((delegate* unmanaged<nint, nint, nint, CGPoint, nint, double, nint, nint, short, nint, nint, nint>)Msg.Handle)(
            ObjCRuntime.GetClass("NSEvent"),
            Sel.Get("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
            NS.EventTypeApplicationDefined, default, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>The few C functions of the system the backend binds to.</summary>
internal static partial class Native
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const string HIToolbox = "/System/Library/Frameworks/Carbon.framework/Frameworks/HIToolbox.framework/HIToolbox";

    /// <summary>
    /// Guards the keyboard against other processes (key loggers, event taps) while a password is typed. Counted
    /// system-wide: every call must be balanced by <see cref="DisableSecureEventInput"/>, or other apps stay cut off.
    /// </summary>
    [LibraryImport(HIToolbox)]
    public static partial int EnableSecureEventInput();

    [LibraryImport(HIToolbox)]
    public static partial int DisableSecureEventInput();

    /// <summary>The nearest of <paramref name="element"/> and its ancestors that AppKit doesn't ignore for accessibility.</summary>
    [LibraryImport(Frameworks.AppKit)]
    public static partial nint NSAccessibilityUnignoredAncestor(nint element);

    /// <summary>Tells assistive technology <paramref name="notification"/> (an <c>NSAccessibility…Notification</c>) about <paramref name="element"/>.</summary>
    [LibraryImport(Frameworks.AppKit)]
    public static partial void NSAccessibilityPostNotification(nint element, nint notification);

    /// <summary>Tells assistive technology <paramref name="notification"/> about <paramref name="element"/>, with what it says in <paramref name="userInfo"/> (an <c>NSDictionary</c>).</summary>
    [LibraryImport(Frameworks.AppKit)]
    public static partial void NSAccessibilityPostNotificationWithUserInfo(nint element, nint notification, nint userInfo);

    /// <summary>The localized description of a standard action name (an <c>NSString</c>), or 0 for one AppKit doesn't know.</summary>
    [LibraryImport(Frameworks.AppKit)]
    public static partial nint NSAccessibilityActionDescription(nint action);

    /// <summary>Non-zero on the process's main thread, the only thread AppKit allows windows and events on.</summary>
    [LibraryImport(LibSystem)]
    public static partial int pthread_main_np();

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial nint CGColorSpaceCreateWithName(nint name);

    /// <summary>Plays the alert sound the user chose in Sound settings.</summary>
    [LibraryImport(Frameworks.AppKit)]
    public static partial void NSBeep();

    /// <summary>The login session's state (locked, on the console), or 0 without a window server session; +1 reference.</summary>
    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial nint CGSessionCopyCurrentDictionary();

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial uint CGMainDisplayID();

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial int CGDisplayIsAsleep(uint display);

    /// <summary>
    /// Has the pointer follow the mouse (1, as at first) or stay where it is (0), its events telling only how far the mouse
    /// moved: for the app in the foreground, until it says otherwise or ends. A <c>CGError</c>.
    /// </summary>
    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial int CGAssociateMouseAndMouseCursorPosition(int connected);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFDictionaryGetValue(nint dictionary, nint key);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial byte CFBooleanGetValue(nint boolean);

    /// <summary>A boolean of the session dictionary (see <see cref="CGSessionCopyCurrentDictionary"/>); false when absent.</summary>
    public static bool SessionFlag(nint session, string key)
    {
        if (session == 0) return false;
        var value = CFDictionaryGetValue(session, NSString.Create(key));
        return value != 0 && CFBooleanGetValue(value) != 0;
    }

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial void CGColorSpaceRelease(nint space);

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial nint CGDataProviderCreateWithCFData(nint data);

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial void CGDataProviderRelease(nint provider);

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial nint CGImageCreate(nint width, nint height, nint bitsPerComponent, nint bitsPerPixel, nint bytesPerRow,
        nint space, uint bitmapInfo, nint provider, nint decode, byte shouldInterpolate, int intent);

    [LibraryImport(Frameworks.CoreGraphics)]
    public static partial void CGImageRelease(nint image);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static unsafe partial nint CFDataCreate(nint allocator, byte* bytes, nint length);

    /// <summary><c>kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little</c>: premultiplied BGRA in memory.</summary>
    public const uint BitmapPremultipliedBgra = 2 | (2 << 12);

    /// <summary><c>kCGImageAlphaPremultipliedLast | kCGBitmapByteOrderDefault</c>: premultiplied RGBA in memory, as <see cref="Cis.Graphics.Bitmap"/> keeps it.</summary>
    public const uint BitmapPremultipliedRgba = 1;

    /// <summary>A new reference to the sRGB color space.</summary>
    public static nint CreateSrgbColorSpace() =>
        CGColorSpaceCreateWithName(Frameworks.ReadPointerConstant(Frameworks.CoreGraphicsHandle, "kCGColorSpaceSRGB"));
}
