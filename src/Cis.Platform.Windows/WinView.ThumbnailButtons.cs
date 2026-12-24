using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The window's thumbnail toolbar (<see cref="IPlatformView.TrySetThumbnailButtons"/>): the buttons under the preview
/// its taskbar button shows.
/// </summary>
/// <remarks>
/// The taskbar takes a window's buttons once and only changes them afterwards, so all <see cref="ViewThumbnailButton.Most"/>
/// are added the first time, those not used hidden. It takes them only once the window's taskbar button exists, and again
/// when Explorer makes that anew. The icons are drawn from their templates in the taskbar's own color, again when the
/// user turns it light or dark; the taskbar copies them.
/// </remarks>
internal sealed unsafe partial class WinView
{
    private IReadOnlyList<ViewThumbnailButton> _thumbnailButtons = [];
    private bool _thumbnailButtonsAdded;

    public bool TrySetThumbnailButtons(IReadOnlyList<ViewThumbnailButton> buttons)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (buttons.Count > ViewThumbnailButton.Most) throw new ArgumentException($"A window shows {ViewThumbnailButton.Most} thumbnail buttons at most.", nameof(buttons));
        _thumbnailButtons = [.. buttons];
        if (_platform.HasTaskbarButton(Handle)) ShowThumbnailButtons();
        return true;
    }

    /// <summary>How many times the taskbar took the window's buttons, for the tests.</summary>
    internal int ThumbnailButtonUpdates { get; private set; }

    /// <summary>The window's taskbar button exists, or was made anew without its toolbar.</summary>
    private void OnTaskbarButtonForThumbnail()
    {
        _thumbnailButtonsAdded = false;
        ShowThumbnailButtons();
    }

    /// <summary>The user turned the taskbar light or dark: the icons are drawn in its color.</summary>
    internal void OnTaskbarThemeChanged()
    {
        if (!_closed && _thumbnailButtonsAdded) ShowThumbnailButtons();
    }

    private void ShowThumbnailButtons()
    {
        if (!_thumbnailButtonsAdded && _thumbnailButtons.Count == 0) return;
        var size = GetSystemMetricsForDpi(SM_CXSMICON, _dpi);
        if (size <= 0) size = 16;
        var light = WinStatusItem.TaskbarIsLight;
        var buttons = stackalloc THUMBBUTTON[ViewThumbnailButton.Most];
        try
        {
            for (var i = 0; i < ViewThumbnailButton.Most; i++)
            {
                buttons[i] = new THUMBBUTTON { dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS, iId = (uint)i, dwFlags = THBF_HIDDEN };
                if (i >= _thumbnailButtons.Count) continue;
                var button = _thumbnailButtons[i];
                buttons[i].hIcon = WinStatusItem.TemplateIcon(button.Icon, size, light);
                button.ToolTip.AsSpan(0, Math.Min(button.ToolTip.Length, THUMBBUTTON.TipLength - 1)).CopyTo(new Span<char>(buttons[i].szTip, THUMBBUTTON.TipLength));
                buttons[i].dwFlags = (button.IsEnabled ? THBF_ENABLED : THBF_DISABLED) | (button.ClosesPreview ? THBF_DISMISSONCLICK : 0);
            }
            if (_platform.Tile is { } tile && tile.SetThumbnailButtons(Handle, buttons, ViewThumbnailButton.Most, add: !_thumbnailButtonsAdded))
            {
                _thumbnailButtonsAdded = true;
                ThumbnailButtonUpdates++;
            }
        }
        finally
        {
            for (var i = 0; i < ViewThumbnailButton.Most; i++)
            {
                if (buttons[i].hIcon != 0) _ = DestroyIcon(buttons[i].hIcon);
            }
        }
    }

    /// <summary>The user pressed the button <paramref name="index"/>; one gone or disabled since does nothing.</summary>
    private void OnThumbnailButton(int index)
    {
        if (index >= 0 && index < _thumbnailButtons.Count && _thumbnailButtons[index] is { IsEnabled: true } button) button.Pressed();
    }
}
