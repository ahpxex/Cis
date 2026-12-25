using Cis.Graphics;

namespace Cis.Platform;

/// <summary>A press of a status item, told to the app (<see cref="IPlatform.CreateStatusItem"/>).</summary>
/// <param name="Button">
/// The button: <see cref="PointerButtons.Primary"/>, <see cref="PointerButtons.Secondary"/> (on macOS a Control-click
/// too; on Windows the menu key too) or <see cref="PointerButtons.Middle"/>. The keyboard and assistive technology press
/// with the primary one.
/// </param>
/// <param name="ClickCount">
/// 1, or 2 for the second click of a double click, whose first was told already. Linux trays tell none: it is always 1.
/// </param>
public readonly record struct StatusItemPress(PointerButtons Button, int ClickCount = 1);

/// <summary>Which presses of a status item open its menu (<see cref="IStatusItem.MenuOpensOn"/>).</summary>
public enum StatusItemMenuPress : byte
{
    /// <summary>Any press: the app is told of none.</summary>
    Any,

    /// <summary>The secondary button's: the app is told of the others, as one that shows a panel for the primary one is.</summary>
    Secondary,
}

/// <summary>
/// An item the app keeps in the system's own bar while it runs: on macOS, at the right of the menu bar (the
/// notification area of the taskbar on Windows, the tray on Linux). It shows an icon, a few words, or both; pressing it
/// opens its <see cref="Menu"/>, or tells the app (the handler it was made with) while the menu is empty or for the
/// presses that don't open it (<see cref="MenuOpensOn"/>). Made with <see cref="IPlatform.CreateStatusItem"/>; called on
/// the UI thread; removed when disposed, or when the platform stops.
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

    /// <summary>
    /// Which presses open the menu, while it has entries: any, as at first. On Linux the tray decides in the end: some
    /// (GNOME's) open the menu for a primary press whatever the item says, and tell the app of a double click as a press.
    /// </summary>
    StatusItemMenuPress MenuOpensOn { get; set; }

    /// <summary>
    /// Where it is on the desktop now, in logical units (as <see cref="WindowPlacement.Bounds"/> are), to put a panel beside
    /// it; null when the system doesn't say: always on Linux, and while it isn't on screen (one the menu bar has no room
    /// for). Read when needed: it moves as other items come and go. On Windows, one the user keeps in the overflow gives
    /// the bounds of the button that shows it.
    /// </summary>
    Rect? Bounds { get; }

    /// <summary>
    /// Whether what the user drags can be dropped on it, asked of the app as for a view
    /// (<see cref="IPlatform.CreateStatusItem"/>'s <c>dragged</c>): on macOS. The notification area of Windows and Linux
    /// trays take no drops.
    /// </summary>
    bool TakesDrops { get; }
}
