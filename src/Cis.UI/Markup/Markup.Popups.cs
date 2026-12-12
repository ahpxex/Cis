using Cis.Reactive;

namespace Cis.UI;

public static partial class Markup
{
    /// <summary>
    /// Shows <paramref name="content"/> in a <see cref="UI.Popover"/> beside <paramref name="anchor"/> while
    /// <paramref name="open"/> holds: reading settings hanging from the button that opens them. The user closes it by
    /// pressing outside it, pressing Escape or turning to another window, which sets <paramref name="open"/> back;
    /// setting it closes it from the app.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is built each time it opens, in the theme of the block it is declared in, and disposed with what it built
    /// when it closes; what it should keep between openings lives outside it. While open it holds focus (Tab stays in
    /// it, focus goes to the first thing in it that takes it, and back where it was when it closes), unless
    /// <paramref name="takesFocus"/> is false.
    /// </para>
    /// <para>
    /// It goes with the block: when what the block built goes, it closes. Opened while its anchor isn't yet in an open
    /// window, it shows once the anchor is (looking again when the window opens).
    /// </para>
    /// </remarks>
    /// <param name="open">Whether it shows; set back to false when the user closes it.</param>
    /// <param name="anchor">The element it hangs from, in the same window: the button that opens it.</param>
    /// <param name="content">What it holds, in a column (spaced by <paramref name="spacing"/>).</param>
    /// <param name="placement">Which side of the anchor it goes on where there is room; the other where there is more.</param>
    /// <param name="alignment">How it lines up with the anchor: centered on it by default.</param>
    /// <param name="width">Its width; as wide as its content asks without one.</param>
    /// <param name="padding">The space inside its edge; 16 without one.</param>
    /// <param name="spacing">The space between what it holds; 12 without one.</param>
    /// <param name="background">Its fill; the theme's surface color without one.</param>
    /// <param name="borderBrush">Its edge's color; the theme's border color without one.</param>
    /// <param name="accessibilityLabel">What assistive technology calls it: "Reading Settings".</param>
    /// <param name="takesFocus">Whether it holds focus while open; a popover showing what is under the pointer doesn't.</param>
    /// <param name="onClosed">Called whenever it has closed: by the user, by the app, or with the block.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static void Popover(Signal<bool> open, Element anchor, Content content, PopupPlacement placement = PopupPlacement.Below,
        PopupAlignment alignment = PopupAlignment.Center, Prop<float>? width = null, ThicknessValue? padding = null, Prop<float>? spacing = null,
        BrushValue? background = null, BrushValue? borderBrush = null, Prop<string>? accessibilityLabel = null, bool takesFocus = true,
        Action? onClosed = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(content);
        var block = Builder.Target;
        var theme = block.Theme;
        var blockWindow = block.Window;
        // The popup shown now, if any: a popup closing after another took its place (told later, closed by the tree)
        // leaves the signal to the one showing.
        Popup? shown = null;
        // Bumped to look again once the window opens or the work under way is done, when the popover was to show while
        // its anchor wasn't in an open window; once per opening.
        var again = new Signal<int>(0);
        var lookedAgain = false;
        // What a run shows belongs to the run: the next run (closing it) or the block going disposes it first, which
        // closes its popup.
        _ = new Effect(() =>
        {
            _ = again.Value;
            if (!open.Value)
            {
                lookedAgain = false;
                return;
            }
            Reactive.Reactive.Untracked(Show);
        });

        void Show()
        {
            if (anchor.IsDisposed) return;
            if (anchor.Window is not { IsOpen: true } window)
            {
                if (lookedAgain || blockWindow is null) return;
                lookedAgain = true;
                blockWindow.WhenOpened(dispatcher => dispatcher.Post(() => again.Value++));
                return;
            }
            var panel = new Popover();
            width?.Apply(panel, static (p, v) => p.Width = v);
            padding?.Apply(panel, static (p, v) => p.Padding = v);
            spacing?.Apply(panel, static (p, v) => p.Spacing = v);
            background?.Apply(panel, static (p, v) => p.Background = v);
            borderBrush?.Apply(panel, static (p, v) => p.BorderBrush = v);
            accessibilityLabel?.Apply(panel, static (p, v) => p.AccessibilityLabel = v);
            var popup = window.ShowPopup(panel, anchor, placement, takesFocus, lightDismiss: true, alignment: alignment, gap: UI.Popover.Gap);
            shown = popup;
            popup.Closed += reason =>
            {
                if (ReferenceEquals(shown, popup))
                {
                    shown = null;
                    // Closed by the user, or by its anchor going: it no longer shows. Gone because the popover let
                    // go of what it built (the signal set, the block going), the signal says what the app wants.
                    if (reason != PopupCloseReason.ContentGone && open.Peek()) open.Value = false;
                }
                onClosed?.Invoke();
            };
            // Built once it is in the window, so what it builds is too: what asks for focus gets it, and the first
            // thing that takes focus has it once the work under way is done.
            Builder.Fill(new Region(new PanelHost(panel), theme, window), content);
        }
    }
}
