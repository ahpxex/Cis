using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Advapi32;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The settings of the user's that views follow, read where Windows keeps them, and hearing that one changed: light or
/// dark mode and the accent color (the Windows Runtime's <c>UISettings</c>), Animation effects
/// (<c>SPI_GETCLIENTAREAANIMATION</c>), Always show scrollbars and Text size (<c>UISettings</c> again).
/// </summary>
/// <remarks>
/// <para>
/// Windows says when the first ones change with a broadcast (<c>WM_SETTINGCHANGE</c>: <c>ImmersiveColorSet</c> for the
/// mode and the colors, <c>SPI_SETCLIENTAREAANIMATION</c> for the animations), which the platform's hidden window gets;
/// switching scroll bars it broadcasts nothing (seen in the Settings app), and writes the value
/// <c>DynamicScrollbars</c> of <c>HKCU\Control Panel\Accessibility</c>, so that key is watched. Each change is read
/// again from the source, so what is told is what the next read gives.
/// </para>
/// <para>
/// Text size is <c>UISettings.TextScaleFactor</c>, the factor WinUI sets its text larger by, and its changes are its
/// event, <c>TextScaleFactorChanged</c>, which Windows documents as raised each time the user sets it and which WinUI
/// itself follows; no broadcast is documented for it (the Settings app also changes the menus' font, whose
/// <c>SPI_SETNONCLIENTMETRICS</c> broadcast says nothing of the factor), so the event is heard rather than a broadcast
/// read as a sign. It is raised on a thread of the system's, so the handler only says it came.
/// </para>
/// <para>
/// The light or dark mode is read as Microsoft's guidance says: from the foreground color of the user's mode, light in
/// dark mode, which has changed by the time the broadcast comes (seen on Windows 11 25H2), as the accent's shades have.
/// The accent for controls is the shade Windows' own controls use in each mode (a darker one in light mode, a lighter
/// one in dark), and the highlight behind selected text the palest shade in light mode and the deepest in dark, so text
/// of the mode's color stays legible on it, as macOS's highlight is.
/// </para>
/// </remarks>
internal sealed unsafe class WinSettings
{
    private readonly Action _scrollBarsChanged;
    private readonly Action _textScaleChanged;
    private IUISettings3* _colors;
    private IUISettings5* _scrollBars;
    private IUISettings2* _textSize;
    private long _textSizeToken;
    private nint _accessibilityKey;
    private nint _accessibilityChanged;
    private nint _wait;
    private GCHandle _self;

    /// <param name="scrollBarsChanged">Called on a thread pool thread when the scroll bar setting may have changed.</param>
    /// <param name="textScaleChanged">Called on a thread of the system's when the text size changed.</param>
    public WinSettings(Action scrollBarsChanged, Action textScaleChanged)
    {
        _scrollBarsChanged = scrollBarsChanged;
        _textScaleChanged = textScaleChanged;
        _colors = (IUISettings3*)Combase.Activate(IUISettings3.ClassName, IUISettings3.Iid);
        if (_colors is not null)
        {
            var iid = IUISettings5.Iid;
            void* scrollBars = null;
            _ = ((IUnknown*)_colors)->QueryInterface(&iid, &scrollBars);
            _scrollBars = (IUISettings5*)scrollBars;
            iid = IUISettings2.Iid;
            void* textSize = null;
            _ = ((IUnknown*)_colors)->QueryInterface(&iid, &textSize);
            _textSize = (IUISettings2*)textSize;
            HearTextSize();
        }
        nint key;
        if (_scrollBars is null || RegOpenKeyExW(HKEY_CURRENT_USER, @"Control Panel\Accessibility", 0, KEY_NOTIFY, &key) != 0) return;
        _accessibilityKey = key;
        _accessibilityChanged = Kernel32.CreateEventW(null, 0, 0, null);
        _self = GCHandle.Alloc(this);
        nint wait;
        if (_accessibilityChanged != 0
            && Kernel32.RegisterWaitForSingleObject(&wait, _accessibilityChanged, &OnAccessibilityChanged, GCHandle.ToIntPtr(_self), Kernel32.INFINITE, 0) != 0)
        {
            _wait = wait;
            WatchScrollBars();
        }
    }

    /// <summary>Starts hearing the text size's changes (<c>add_TextScaleFactorChanged</c>), where the system has the setting.</summary>
    private void HearTextSize()
    {
        if (_textSize is null) return;
        var handler = ComObjects.InterfaceOf<ITextScaleChangedHandler>(new TextScaleChangedHandler(_textScaleChanged));
        try
        {
            long token;
            if (_textSize->AddTextScaleFactorChanged(handler, &token) >= 0) _textSizeToken = token;
        }
        finally
        {
            _ = ((IUnknown*)handler)->Release();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnAccessibilityChanged(nint context, byte timedOut)
    {
        try
        {
            ((WinSettings)GCHandle.FromIntPtr(context).Target!)._scrollBarsChanged();
        }
        catch (Exception ex)
        {
            WinPlatform.ReportFailure(ex);
        }
    }

    /// <summary>The user's mode for apps; light where the system has none (before Windows 10 1511).</summary>
    public ColorScheme ColorScheme
    {
        get
        {
            WinRTColor foreground;
            if (!TryRead(UIColorType.Foreground, &foreground)) return ColorScheme.Light;
            // A light foreground is dark mode's (the test of Microsoft's sample, on the color's bytes).
            return (5 * foreground.G) + (2 * foreground.R) + foreground.B > 8 * 128 ? ColorScheme.Dark : ColorScheme.Light;
        }
    }

    /// <summary>The user's colors as they show in <paramref name="scheme"/>; null where the system has none.</summary>
    public SystemColors? GetColors(ColorScheme scheme)
    {
        var dark = scheme == ColorScheme.Dark;
        WinRTColor accent, selection;
        return TryRead(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1, &accent)
            && TryRead(dark ? UIColorType.AccentDark3 : UIColorType.AccentLight3, &selection)
            ? new SystemColors(ToColor(accent), ToColor(selection))
            : null;
    }

    /// <summary>Whether the user turned Animation effects off (Settings, Accessibility, Visual effects).</summary>
    public static bool ReducesMotion
    {
        get
        {
            var animates = 1;
            return SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, &animates, 0) != 0 && animates == 0;
        }
    }

    /// <summary>
    /// How scroll bars show: hiding while not used, unless the user chose to always show them; always where the system
    /// has no such setting (before Windows 10 2004, whose scroll bars always show).
    /// </summary>
    public ScrollBarStyle ScrollBarStyle
    {
        get
        {
            byte hides = 0;
            return _scrollBars is not null && _scrollBars->GetAutoHideScrollBars(&hides) >= 0 && hides != 0 ? ScrollBarStyle.Overlay : ScrollBarStyle.Always;
        }
    }

    /// <summary>
    /// How much larger than standard the user has text (Settings, Accessibility, Text size): <c>TextScaleFactor</c>,
    /// from 1 to 2.25; 1 where the system has no such setting or doesn't answer.
    /// </summary>
    public float TextScale
    {
        get
        {
            double factor = 1;
            return _textSize is not null && _textSize->GetTextScaleFactor(&factor) >= 0 ? TextScaleOf(factor) : 1;
        }
    }

    /// <summary>
    /// The text scale a view reports (<see cref="IPlatformView.TextScale"/>) for <paramref name="factor"/>, the
    /// <c>TextScaleFactor</c> Windows answered: the same, as a <see cref="float"/>, where it is a scale (positive and
    /// finite, as Windows documents it, from 1 to 2.25), else 1, the standard size.
    /// </summary>
    public static float TextScaleOf(double factor)
    {
        var scale = (float)factor;
        return scale > 0 && float.IsFinite(scale) ? scale : 1;
    }

    /// <summary>Asks to hear the next change of the scroll bar setting's key: each notification is of one change only.</summary>
    public void WatchScrollBars()
    {
        if (_wait == 0) return;
        _ = RegNotifyChangeKeyValue(_accessibilityKey, 0, REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC, _accessibilityChanged, 1);
    }

    private bool TryRead(int type, WinRTColor* value) => _colors is not null && _colors->GetColorValue(type, value) >= 0;

    private static Color ToColor(WinRTColor value) => Color.FromRgba(value.R, value.G, value.B, value.A);

    /// <summary>Stops watching and lets go of the settings' objects, as the run ends (as <see cref="FrameClock.Stop"/> is).</summary>
    public void Stop()
    {
        // Once a notification being handled returned: it must not outlive the key, the event and this object's handle.
        if (_wait != 0) _ = Kernel32.UnregisterWaitEx(_wait, Kernel32.INVALID_HANDLE_VALUE);
        _wait = 0;
        if (_accessibilityKey != 0) _ = RegCloseKey(_accessibilityKey);
        _accessibilityKey = 0;
        if (_accessibilityChanged != 0) _ = Kernel32.CloseHandle(_accessibilityChanged);
        _accessibilityChanged = 0;
        if (_self.IsAllocated) _self.Free();
        // A change already being told may still post to the platform, which ignores it once its settings are stopped.
        if (_textSize is not null && _textSizeToken != 0) _ = _textSize->RemoveTextScaleFactorChanged(_textSizeToken);
        _textSizeToken = 0;
        Com.Release(ref _textSize);
        Com.Release(ref _scrollBars);
        Com.Release(ref _colors);
    }
}

/// <summary>Hears the user change the text size (<c>TypedEventHandler&lt;UISettings, IInspectable&gt;</c>, <see cref="IUISettings2.ChangedHandlerIid"/>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("2dbdba9d-20da-519d-9078-09f835bc5bc7")]
internal unsafe partial interface ITextScaleChangedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

/// <summary>Says the text size changed, on the system's thread it is told on: the setting is read again where it is followed.</summary>
[GeneratedComClass]
internal sealed unsafe partial class TextScaleChangedHandler(Action changed) : ITextScaleChangedHandler, IAgileObject
{
    public int Invoke(void* sender, void* args)
    {
        changed();
        return Ole32.NOERROR;
    }
}
