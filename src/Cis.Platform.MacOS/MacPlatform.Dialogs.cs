using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

public sealed partial class MacPlatform
{
    private MacColorPanel? _colorPanel;
    private bool _alertUp;
    private MacFontPanel? _fontPanel;
    private MacAboutPanel? _aboutPanel;

    /// <inheritdoc/>
    public bool HasAlerts => true;

    /// <inheritdoc/>
    /// <remarks>An <c>NSAlert</c> run modally (<c>runModal</c>) from posted work, so that this returns first.</remarks>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        Dispatcher.VerifyAccess();
        if (_alertUp) throw new InvalidOperationException("The app's alert is up already.");
        _alertUp = true;
        return MacAlert.RunModal(this, options, () => _alertUp = false);
    }

    /// <inheritdoc/>
    /// <remarks>The shared <c>NSColorPanel</c>; null outside <see cref="Run"/>, as its changes come to the application delegate.</remarks>
    public IColorPanel? ColorPanel => _delegate == 0 ? null : _colorPanel ??= new MacColorPanel(this);

    /// <inheritdoc/>
    /// <remarks>The shared <c>NSFontManager</c>'s panel; null outside <see cref="Run"/>.</remarks>
    public IFontPanel? FontPanel => _delegate == 0 ? null : _fontPanel ??= new MacFontPanel(this);

    /// <inheritdoc/>
    /// <remarks>AppKit's standard about panel, which the application menu's About item opens; null outside <see cref="Run"/>.</remarks>
    public IAboutPanel? AboutPanel => _delegate == 0 ? null : _aboutPanel ??= new MacAboutPanel(this, _app);

    AppIdentity IPlatform.Identity => Identity;

    /// <summary>The color panel while the app has it open, for the delegate's action.</summary>
    internal MacColorPanel? ColorPanelInUse => _colorPanel is { IsOpen: true } panel ? panel : null;

    /// <summary>The font panel while the app has it open, for the delegate's action.</summary>
    internal MacFontPanel? FontPanelInUse => _fontPanel is { IsOpen: true } panel ? panel : null;

    /// <summary>A panel observed is closing (the notification's object).</summary>
    internal void OnPanelWillClose(nint panel)
    {
        if (panel == 0) return;
        if (_colorPanel is { IsOpen: true } color && panel == Msg.Send(ObjCRuntime.GetClass("NSColorPanel"), Sel.Get("sharedColorPanel"))) color.OnWillClose();
        if (_fontPanel is { IsOpen: true } font && panel == Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSFontManager"), Sel.Get("sharedFontManager")), Sel.Get("fontPanel:"), false)) font.OnWillClose();
    }

    /// <summary>The run ends: the panels close without telling the app.</summary>
    private void TakeDownPanels()
    {
        if (_fileImages is { HasPreviews: true } previews) previews.ClosePreview();
        _fileImages = null;
        _defaultApps = null;
        _colorPanel?.TakeDown();
        _colorPanel = null;
        _fontPanel?.TakeDown();
        _fontPanel = null;
        _aboutPanel?.TakeDown();
        _aboutPanel = null;
    }
}
