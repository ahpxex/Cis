using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// A card that asks something of the user over the dimmed window, taking it over until it is answered: its title,
/// what it says (<see cref="Message"/>), what else it holds (<see cref="Body"/>: a field, a choice) and its buttons at
/// the bottom, the one that goes ahead (<see cref="ConfirmText"/>) last and Cancel before it. <see cref="Show"/>
/// shows it; the <c>Dialog</c> and <c>Confirm</c> functions show one while a signal says it is open.
/// </summary>
/// <remarks>
/// <para>
/// While it shows it is modal: the keyboard stays in it (Tab goes around what is in it), a press on the dimmed window
/// around it does nothing (or cancels it, with <see cref="CancelsOnOutsidePress"/>), assistive technology reads only it,
/// as a dialog named by its title, and focus goes back where it was when it closes. Focus starts on the first thing in
/// its body that takes it, else on its default button. Turning to another window leaves it open.
/// </para>
/// <para>
/// Escape cancels it, unless its Cancel button is hidden (a dialog whose only ways out are its other answers, as an
/// alert without a cancel button is). Enter, where what has focus doesn't use it (a button presses itself, a text box
/// of many lines starts a new line), presses the default button: the one that goes ahead, filled with the accent color;
/// but for an action that destroys something (<see cref="IsDestructive"/>), whose button is filled with the error
/// color, Cancel is the default, so that Enter never destroys anything unasked (nor does anything, Cancel hidden).
/// </para>
/// <para>
/// Going ahead or cancelling closes it first, with focus back where it was, and then raises <see cref="Confirmed"/> or
/// <see cref="Cancelled"/>; closed any other way (<see cref="Close"/>, its window closing), it raises neither.
/// </para>
/// </remarks>
public class Dialog : Element
{
    /// <summary>The space kept between a dialog and the window's edges.</summary>
    public const float WindowMargin = 24;

    private readonly StackPanel _column = new() { Spacing = 16 };
    private readonly StackPanel _text = new() { Spacing = 6 };
    private readonly TitleText _title = new() { Wrapping = TextWrapping.Wrap };
    private readonly MessageText _message = new() { Wrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly BodyPanel _body = new() { Spacing = 12, IsVisible = false };
    private readonly Flex _buttons = new() { Spacing = 8, Justify = FlexJustify.End, Wrap = true, LineSpacing = 8 };
    private readonly Flex _extra = new() { Spacing = 8 };
    private readonly Button _cancel;
    private readonly Button _confirm;
    private bool _isDestructive;
    private bool _cancelsOnOutsidePress;
    private Popup? _popup;

    public Dialog()
    {
        _cancel = new Button("Cancel");
        _confirm = new Button("OK") { Style = ButtonStyle.Accent, IsVisible = false };
        _cancel.Click += Cancel;
        _confirm.Click += Confirm;
        _text.Add(_title);
        _text.Add(_message);
        _column.Add(_text);
        _column.Add(_body);
        _buttons.Add(_extra);
        _buttons.Add(new Spacer());
        _buttons.Add(_cancel);
        _buttons.Add(_confirm);
        _buttons.SetShrink(_cancel, 0);
        _buttons.SetShrink(_confirm, 0);
        _column.Add(_buttons);
        AddChild(_column);
        MinWidth = 260;
        MaxWidth = 440;
        HorizontalAlignment = Alignment.Center;
        VerticalAlignment = Alignment.Center;
        Margin = new Thickness(WindowMargin);
    }

    /// <summary>The theme's <see cref="Theme.PopupShadow"/>, cast half again as far: a dialog stands further off the window than a menu.</summary>
    protected override BoxShadow? DefaultShadow
    {
        get
        {
            var shadow = Theme.PopupShadow;
            return shadow with { OffsetY = shadow.OffsetY * 1.5f, Blur = shadow.Blur * 1.5f };
        }
    }

    /// <summary>What it asks, at its top, bold; what assistive technology calls it.</summary>
    public string Title
    {
        get => _title.Text;
        set
        {
            if (_title.Text == value) return;
            _title.Text = value;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>What it says under the title, wrapped, in the secondary color; empty (the default) for nothing.</summary>
    public string Message
    {
        get => _message.Text;
        set
        {
            _message.Text = value;
            _message.IsVisible = value.Length > 0;
        }
    }

    /// <summary>What else it holds, under the message and over its buttons, in a column: a field, a choice.</summary>
    public Panel Body => _body;

    /// <summary>Buttons of the app's own, at the start of the button row (a "Don't Save" beside Cancel and Save).</summary>
    public Panel ExtraButtons => _extra;

    /// <summary>The button that goes ahead, at the end of the row; shown while <see cref="ConfirmText"/> is set.</summary>
    public Button ConfirmButton => _confirm;

    /// <summary>The button that cancels, before the one that goes ahead.</summary>
    public Button CancelButton => _cancel;

    /// <summary>The words on the button that goes ahead ("Delete", "Save"); null (the default) for no such button, only Cancel.</summary>
    public string? ConfirmText
    {
        get => _confirm.IsVisible ? ((Label)_confirm.Content!).Text : null;
        set
        {
            ((Label)_confirm.Content!).Text = value ?? "";
            _confirm.IsVisible = value is not null;
        }
    }

    /// <summary>The words on the button that cancels: "Cancel" unless set.</summary>
    public string CancelText
    {
        get => ((Label)_cancel.Content!).Text;
        set => ((Label)_cancel.Content!).Text = value;
    }

    /// <summary>
    /// Whether going ahead destroys something: its button is filled with the theme's error color, and Cancel is the
    /// default button (Enter cancels, focus starts on it).
    /// </summary>
    public bool IsDestructive
    {
        get => _isDestructive;
        set
        {
            _isDestructive = value;
            _confirm.Style = value ? ButtonStyle.Destructive : ButtonStyle.Accent;
        }
    }

    /// <summary>Whether a press on the dimmed window around it cancels it; false (the default) leaves it open.</summary>
    public bool CancelsOnOutsidePress
    {
        get => _cancelsOnOutsidePress;
        set => _cancelsOnOutsidePress = value;
    }

    /// <summary>Whether it is shown: <see cref="Show"/> was called and it hasn't closed.</summary>
    public bool IsOpen => _popup is { IsOpen: true };

    /// <summary>The button Enter presses where what has focus doesn't use it: Cancel for a destructive dialog, else the one that goes ahead (if shown).</summary>
    public Button DefaultButton => !_isDestructive && _confirm.IsVisible ? _confirm : _cancel;

    /// <summary>Raised when the user goes ahead, after it closed.</summary>
    public event Action? Confirmed;

    /// <summary>Raised when the user cancels (Cancel, Escape, or a press outside it where that cancels), after it closed.</summary>
    public event Action? Cancelled;

    /// <summary>
    /// Raised each time it has closed after <see cref="Show"/>, with what closed it, as its popup's
    /// <see cref="Popup.Closed"/> is: before <see cref="Confirmed"/> or <see cref="Cancelled"/>.
    /// </summary>
    public event Action<PopupCloseReason>? Closed;

    /// <summary>
    /// Shows the dialog over <paramref name="window"/>'s content, dimmed, until the user answers it or it is closed;
    /// focus goes into it (see <see cref="FocusFirst"/>), and back where it was when it closes.
    /// </summary>
    /// <returns>The popup it shows in.</returns>
    /// <exception cref="InvalidOperationException">It is shown already or in a tree, or the window isn't open or has no content.</exception>
    public Popup Show(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (IsOpen || Parent is not null) throw new InvalidOperationException("The dialog is shown already, or is in a tree.");
        if (!window.IsOpen || window.Content is not { } content) throw new InvalidOperationException("A dialog shows over an open window's content.");
        var layer = new Layer(this);
        var popup = window.ShowPopup(layer, content, PopupPlacement.Over, takesFocus: true, lightDismiss: false);
        _popup = popup;
        popup.Closed += reason =>
        {
            if (ReferenceEquals(_popup, popup)) _popup = null;
            // The layer goes; the dialog, which whoever made it may show again, comes out of it.
            layer.Release();
            Closed?.Invoke(reason);
        };
        FocusFirst();
        return popup;
    }

    /// <summary>
    /// Puts focus on the first thing in its body that takes it, else on its default button: where it starts once shown,
    /// and again once what its body holds has been built (as the <c>Dialog</c> function builds it after showing it).
    /// </summary>
    public void FocusFirst()
    {
        if (!IsOpen) return;
        if (FirstFocusable(_body) is { } first && first.Focus()) return;
        _ = DefaultButton.Focus();
    }

    private static Element? FirstFocusable(Element element)
    {
        if (!element.IsVisible) return null;
        if (element.Focusable && element.IsTabStop && element.IsEffectivelyEnabled) return element;
        foreach (var child in element.Children)
        {
            if (FirstFocusable(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>Closes it without an answer: neither <see cref="Confirmed"/> nor <see cref="Cancelled"/> is raised.</summary>
    public void Close() => _popup?.Close();

    /// <summary>Goes ahead, as its button does: closes it, then raises <see cref="Confirmed"/>. Nothing while its button is hidden or disabled.</summary>
    public void Confirm()
    {
        if (!_confirm.IsVisible || !_confirm.IsEffectivelyEnabled) return;
        if (!CloseForAnswer()) return;
        Confirmed?.Invoke();
    }

    /// <summary>Cancels, as its Cancel button or Escape does: closes it, then raises <see cref="Cancelled"/>.</summary>
    public void Cancel()
    {
        if (!CloseForAnswer()) return;
        Cancelled?.Invoke();
    }

    /// <summary>Closes it for an answer, with focus back where it was before what the answer does runs; whether it was open.</summary>
    internal bool CloseForAnswer()
    {
        if (_popup is not { IsOpen: true } popup) return false;
        var window = popup.Window;
        popup.Close();
        window.SettleModalFocus();
        return true;
    }

    /// <summary>Disposed while it shows, it closes as a popup whose element went (<see cref="PopupCloseReason.ContentGone"/>).</summary>
    protected override void OnDisposed()
    {
        if (_popup is { IsOpen: true } popup) popup.Window.ClosePopup(popup, PopupCloseReason.ContentGone);
        base.OnDisposed();
    }

    protected override Thickness DefaultPadding => new(20);

    protected override CornerRadius DefaultCornerRadius => new(Theme.CardCornerRadius + 4);

    private protected override float DefaultBorderWidth => 1;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Dialog;

    protected internal override string? DefaultAccessibilityLabel => _title.Text.Length > 0 ? _title.Text : null;

    /// <summary>A press anywhere on the card is on it: it doesn't reach the dimmed window behind.</summary>
    protected internal override bool HitTestCore(Point point) => true;

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (Background is null) context.FillRectangle(bounds, Theme.Surface, CornerRadius);
        if (BorderBrush is null || BorderWidth == 0)
        {
            context.DrawBorder(bounds, BorderWidth > 0 ? BorderWidth : DefaultBorderWidth, BorderBrush ?? Theme.Border, CornerRadius);
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Title", ElementDetails.Quote(Title));
        details.Add("Destructive", ElementDetails.Bool(_isDestructive));
        details.Add("Open", ElementDetails.Bool(IsOpen));
    }

    /// <summary>The title: two points larger than the theme's text, and bold.</summary>
    private sealed class TitleText : Label
    {
        private protected override float DefaultFontSize(Theme theme) => theme.FontSize + 3;

        private protected override float DefaultFontWeight(FontDescription font) => 700;
    }

    /// <summary>The message: in the secondary color.</summary>
    private sealed class MessageText : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }

    /// <summary>The body: shown only while it holds something, so an empty one leaves no gap.</summary>
    private sealed class BodyPanel : StackPanel
    {
        protected override void OnChildAdded(int index, Element child)
        {
            base.OnChildAdded(index, child);
            IsVisible = true;
        }

        protected override void OnChildRemoved(int index, Element child)
        {
            base.OnChildRemoved(index, child);
            IsVisible = ChildCount > 0;
        }
    }

    /// <summary>
    /// The window dimmed behind a dialog, covering it: presses on it go no further (or cancel the dialog), and the keys
    /// the dialog answers to (Escape, Enter) arrive here from whatever in it has focus.
    /// </summary>
    private sealed class Layer : Element
    {
        private readonly Dialog _dialog;

        public Layer(Dialog dialog)
        {
            _dialog = dialog;
            AddChild(dialog);
        }

        /// <summary>Takes the dialog out, so that it can be shown again; the layer is done with.</summary>
        public void Release()
        {
            if (_dialog.Parent == this) RemoveChild(_dialog);
            Dispose();
        }

        internal override bool HoldsDialog => true;

        protected internal override bool HitTestCore(Point point) => true;

        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Handled) return;
            e.Handled = true;
            if (_dialog._cancelsOnOutsidePress && e.ChangedButton == PointerButtons.Primary) _dialog.Cancel();
        }

        protected internal override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.Kind != KeyEventKind.Down || e.Modifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Escape:
                    if (!_dialog._cancel.IsVisible) break;
                    e.Handled = true;
                    _dialog.Cancel();
                    break;
                case Key.Enter:
                    e.Handled = true;
                    var button = _dialog.DefaultButton;
                    if (ReferenceEquals(button, _dialog._confirm)) _dialog.Confirm();
                    else if (button.IsVisible && button.IsEffectivelyEnabled) _dialog.Cancel();
                    break;
            }
        }

        protected override void OnRender(DrawingContext context)
        {
            var dim = Theme.ColorScheme == ColorScheme.Dark ? 0.5f : 0.32f;
            context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), new Color(0, 0, 0, dim));
        }
    }
}
