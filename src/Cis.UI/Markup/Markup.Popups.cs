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
        var values = block.Values;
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
            Builder.Fill(new Region(new PanelHost(panel), theme, window, values), content);
        }
    }

    /// <summary>
    /// Shows a <see cref="UI.Dialog"/> over the dimmed window while <paramref name="open"/> holds: its title, message,
    /// what <paramref name="content"/> builds, and Cancel with the button that goes ahead at the bottom. The user
    /// answering it (the buttons, Escape, Enter) closes it, sets <paramref name="open"/> back and then calls
    /// <paramref name="onConfirm"/> or <paramref name="onCancel"/>, with focus back where it was; setting the signal
    /// closes it from the app, answering nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is built each time it opens, in the theme of the block it is declared in, and disposed with what it built
    /// when it closes; what it should keep between openings (what a field in it edits) lives outside it. It goes with
    /// the block: when what the block built goes, it closes. Opened before its window is, it shows once the window opens.
    /// </para>
    /// <para>
    /// Focus starts on the first thing <paramref name="content"/> builds that takes it (or on what asks for it with
    /// <c>autoFocus</c>), else on the default button: the one that goes ahead, or Cancel when it is
    /// <paramref name="destructive"/>. Enter presses the default button where what has focus doesn't use it.
    /// </para>
    /// </remarks>
    /// <param name="open">Whether it shows; set back to false when the user answers it.</param>
    /// <param name="title">What it asks, bold at its top; what assistive technology calls it.</param>
    /// <param name="content">What else it holds, in a column under the message: a field, a choice.</param>
    /// <param name="message">What it says under the title, in the secondary color.</param>
    /// <param name="confirm">The words on the button that goes ahead ("Save", "Delete"); without them, only Cancel.</param>
    /// <param name="onConfirm">Called when the user goes ahead, after it closed.</param>
    /// <param name="confirmEnabled">Whether going ahead is allowed now (a name is filled in); true without one.</param>
    /// <param name="destructive">Whether going ahead destroys something: its button in the error color, and Cancel the default.</param>
    /// <param name="cancel">The words on the button that cancels; "Cancel" without them.</param>
    /// <param name="onCancel">Called when the user cancels (Cancel, Escape), after it closed.</param>
    /// <param name="buttons">Builds buttons of the app's own at the start of the row ("Don't Save").</param>
    /// <param name="width">Its width; as wide as its content asks (260 to 440) without one.</param>
    /// <param name="cancelOnOutsidePress">Whether a press on the dimmed window around it cancels it.</param>
    /// <param name="onClosed">Called whenever it has closed: answered, closed by the app, or with the block.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static void Dialog(Signal<bool> open, Prop<string> title, Content? content = null, Prop<string>? message = null, Prop<string>? confirm = null,
        Action? onConfirm = null, Prop<bool>? confirmEnabled = null, bool destructive = false, Prop<string>? cancel = null, Action? onCancel = null,
        Content? buttons = null, Prop<float>? width = null, bool cancelOnOutsidePress = false, Action? onClosed = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        var block = Builder.Target;
        var theme = block.Theme;
        var blockWindow = block.Window;
        var values = block.Values;
        UI.Dialog? shown = null;
        var again = new Signal<int>(0);
        var lookedAgain = false;
        // What a run shows belongs to the run: the next run (closing it) or the block going disposes it, which closes it.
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
            if (blockWindow is not { IsOpen: true, Content: not null } window)
            {
                if (lookedAgain || blockWindow is null) return;
                lookedAgain = true;
                blockWindow.WhenOpened(dispatcher => dispatcher.Post(() => again.Value++));
                return;
            }
            var dialog = new UI.Dialog { IsDestructive = destructive, CancelsOnOutsidePress = cancelOnOutsidePress };
            title.Apply(dialog, static (d, v) => d.Title = v);
            message?.Apply(dialog, static (d, v) => d.Message = v);
            confirm?.Apply(dialog, static (d, v) => d.ConfirmText = v);
            confirmEnabled?.Apply(dialog.ConfirmButton, static (b, v) => b.IsEnabled = v);
            cancel?.Apply(dialog, static (d, v) => d.CancelText = v);
            width?.Apply(dialog, static (d, v) => d.Width = v);
            if (onConfirm is not null) dialog.Confirmed += onConfirm;
            if (onCancel is not null) dialog.Cancelled += onCancel;
            // Told before it shows: showing it moves focus, whose handlers may close it at once.
            dialog.Closed += reason =>
            {
                if (ReferenceEquals(shown, dialog))
                {
                    shown = null;
                    // Answered by the user, closed with its window: it no longer shows. Disposed because the run that
                    // showed it let go of what it built (the signal set, the block going), the signal says what the app wants.
                    if (reason != PopupCloseReason.ContentGone && open.Peek()) open.Value = false;
                }
                onClosed?.Invoke();
            };
            shown = dialog;
            _ = dialog.Show(window);
            // Closed already by what focus moving out ran: nothing of the app's is built into it.
            if (!dialog.IsOpen) return;
            // Built once it is in the window, so what it builds is too: what asks for focus gets it.
            if (content is not null) Builder.Fill(new Region(new PanelHost(dialog.Body), theme, window, values), content);
            // What asked for focus in it got it as that block ended, running what focus moving runs, which may have closed it.
            if (!dialog.IsOpen) return;
            if (buttons is not null) Builder.Fill(new Region(new PanelHost(dialog.ExtraButtons), theme, window, values), buttons);
            if (!dialog.IsOpen) return;
            dialog.FocusFirst();
        }
    }

    /// <summary>
    /// Asks the user to confirm something before the app does it, in a <see cref="UI.Dialog"/> over the dimmed window
    /// while <paramref name="open"/> holds: its title and message, Cancel, and the button that goes ahead, which calls
    /// <paramref name="onConfirm"/> once it has closed. For an action that destroys something, say so
    /// (<paramref name="destructive"/>): its button is in the error color and Cancel is the default (see <c>Dialog</c>).
    /// </summary>
    /// <param name="open">Whether it shows; set back to false when the user answers it.</param>
    /// <param name="title">What it asks ("Delete this list?").</param>
    /// <param name="message">What it means, under the title ("Its 4 reminders are deleted too.").</param>
    /// <param name="confirm">The words on the button that goes ahead: "OK" without them; better, what it does ("Delete").</param>
    /// <param name="onConfirm">What the app does once the user confirms.</param>
    /// <param name="destructive">Whether going ahead destroys something.</param>
    /// <param name="cancel">The words on the button that cancels; "Cancel" without them.</param>
    /// <param name="onCancel">Called when the user cancels, after it closed.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static void Confirm(Signal<bool> open, Prop<string> title, Prop<string>? message = null, Prop<string>? confirm = null,
        Action? onConfirm = null, bool destructive = false, Prop<string>? cancel = null, Action? onCancel = null) =>
        Dialog(open, title, message: message, confirm: confirm ?? "OK", onConfirm: onConfirm, destructive: destructive, cancel: cancel, onCancel: onCancel);

    private static AskFirst NewAskFirst(Signal<bool> asking, Prop<string> question, Prop<string>? confirm, Action? onConfirm, bool destructive,
        Prop<string>? cancel, Action? onCancel)
    {
        ArgumentNullException.ThrowIfNull(asking);
        var ask = new AskFirst { IsDestructive = destructive };
        question.Apply(ask, static (a, v) => a.Question = v);
        confirm?.Apply(ask, static (a, v) => a.ConfirmText = v);
        cancel?.Apply(ask, static (a, v) => a.CancelText = v);
        // Applied untracked, as every binding is: what asking runs (focus moving) doesn't make the binding depend on it.
        Prop<bool> shown = asking;
        shown.Apply(ask, static (a, v) => a.IsAsking = v);
        // The element setting back what it reported changes nothing.
        ask.AskingChanged += value => asking.Value = value;
        if (onConfirm is not null) ask.Confirmed += onConfirm;
        if (onCancel is not null) ask.Cancelled += onCancel;
        return ask;
    }

    private static void BuildContent(AskFirst ask, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(ask.Content, content, Builder.ThemeFor(theme));
    }
}
