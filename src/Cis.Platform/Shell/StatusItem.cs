using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// An item the app keeps in the system's own bar while it runs: on macOS, at the right of the menu bar (the
/// notification area of the taskbar on Windows, the tray on Linux). It shows an icon, a few words, or both; pressing it
/// opens its <see cref="Menu"/>, or tells the app (the handler it was made with) while the menu is empty. Made with
/// <see cref="IPlatform.CreateStatusItem"/>; called on the UI thread; removed when disposed, or when the platform stops.
/// </summary>
/// <remarks>
/// It doesn't keep the app running: the app still ends when its last view closes.
/// </remarks>
public interface IStatusItem : IDisposable
{
    /// <summary>The words it shows, after its icon if it has one; empty for none.</summary>
    string Text { get; set; }

    /// <summary>
    /// The picture it shows; null for none. Drawn as a template: only its coverage counts (its alpha), in the color the
    /// system's bar draws its own items in, so it follows the bar's light or dark look. As many pixels on a side as the
    /// bar's height in points times the main screen's scale (on macOS, 16 points: 32 pixels on a Retina screen); the
    /// system scales it to fit.
    /// </summary>
    Bitmap? Icon { get; set; }

    /// <summary>The scale the icon's pixels were drawn at: 2 for one drawn for a Retina screen, so it shows as 16 points from 32 pixels.</summary>
    float IconScale { get; set; }

    /// <summary>What it reads as to assistive technology and shows as a tooltip; empty for its text.</summary>
    string ToolTip { get; set; }

    /// <summary>The menu pressing it opens, while it has entries.</summary>
    INativeMenu Menu { get; }
}
