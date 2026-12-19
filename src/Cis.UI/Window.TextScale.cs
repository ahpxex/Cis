using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The user's text size, as the window's text follows it.
public partial class Window
{
    private readonly Signal<float> _textScale = new(1);

    /// <summary>
    /// How much larger than its standard size the user asked the system to set text (on Windows, Text size in the
    /// Accessibility settings): 1 for the standard size, and until the window opens. Trackable: what reads it follows
    /// the user changing it.
    /// </summary>
    /// <remarks>
    /// The window's labels and text boxes set their text larger by it (<see cref="TextScaling"/>), whether their size is
    /// the theme's or their own, and lay out around it: buttons, menus, rows and fields grow to fit (rows given a height,
    /// and a calendar's days, in the proportion the body text grows: <see cref="Element.GrowWithText"/>); padding, icons
    /// and other lengths stay as they are. An element can keep its text and its subtree's at the sizes given
    /// (<see cref="Element.ScalesText"/>). Text an app lays out itself (a document it reads in a
    /// <see cref="FlowDocumentReader"/>) follows it with <see cref="ScaleFontSize"/>.
    /// </remarks>
    public float TextScale => _textScale.Value;

    /// <summary><see cref="TextScale"/>, untracked: for text measured and drawn, each frame too.</summary>
    internal float TextScaleNow => _textScale.Peek();

    /// <summary>
    /// The size text of <paramref name="fontSize"/> logical units shows at in the window, at the user's text size
    /// (<see cref="TextScaling.Apply"/> with <see cref="TextScale"/>). Trackable, as <see cref="TextScale"/> is: for text
    /// the app sets itself, such as a document's <c>FlowSettings.Size</c>.
    /// </summary>
    public float ScaleFontSize(float fontSize) => TextScaling.Apply(fontSize, TextScale);

    void IViewHandler.OnTextScaleChanged(float scale) => Reactive.Reactive.Batch((this, scale), static state => state.Item1.SetTextScale(state.scale));

    /// <summary>
    /// Takes the user's text size: what sets text measures and draws it again, everywhere in the window (its content,
    /// its chrome and its popups), and the menu bar's row follows its titles.
    /// </summary>
    private void SetTextScale(float scale)
    {
        if (scale == _textScale.Peek()) return;
        _textScale.Value = scale;
        _content?.InvalidateMeasureTree();
        _chrome?.InvalidateMeasureTree();
        foreach (var popup in _popups) popup.Content.InvalidateMeasureTree();
        UpdateMenuBarBand();
        Ask("the user's text size changed");
    }
}
