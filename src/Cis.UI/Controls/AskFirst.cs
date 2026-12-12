using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A step that asks before it acts, in place: what it holds (<see cref="Content"/>: the button that starts the step)
/// shows until it asks (<see cref="IsAsking"/>); then its question shows in that place instead, with Cancel and the
/// button that goes ahead (<see cref="ConfirmText"/>) after it, until the user answers. The <c>AskFirst</c> function
/// asks while a signal says so.
/// </summary>
/// <remarks>
/// <para>
/// Asking takes the keyboard to its default button: the one that goes ahead, filled with the accent color; but for an
/// action that destroys something (<see cref="IsDestructive"/>), whose button is filled with the error color, Cancel,
/// so that Enter or Space never destroy anything unasked. Escape cancels while focus is in it. Answering (or the app
/// no longer asking) puts focus, if it was on the question, back on the first thing in <see cref="Content"/> that takes
/// it, before <see cref="Confirmed"/> or <see cref="Cancelled"/> reach the app; what the app does then decides where it
/// ends up (going ahead disabled the button, as clearing what is done disables Clear: focus goes, as from any disabled
/// element, unless the app puts it somewhere).
/// </para>
/// <para>
/// It is as large as what shows: what it holds, or the question and its buttons. The question wraps where it is short
/// of room; in a slot that gives it all the width it asks for (a grid's <c>Auto</c> column) it stays on one line, so
/// keep it short there or give the step a <c>maxWidth</c>. Assistive technology reads the question as a group named by
/// it, holding the two buttons.
/// </para>
/// </remarks>
public class AskFirst : Element
{
    private readonly ContentPanel _content = new() { Spacing = 6, AlignItems = Alignment.Center };
    private readonly QuestionRow _question;
    private readonly Label _text = new() { Wrapping = TextWrapping.Wrap, Style = LabelStyle.Secondary };
    private readonly Button _cancel = new("Cancel");
    private readonly Button _confirm = new("OK") { Style = ButtonStyle.Accent };
    private bool _isAsking;
    private bool _isDestructive;

    public AskFirst()
    {
        _question = new QuestionRow(this) { Spacing = 6, AlignItems = Alignment.Center, IsVisible = false };
        _cancel.Click += Cancel;
        _confirm.Click += Confirm;
        _question.Add(_text);
        _question.Add(_cancel);
        _question.Add(_confirm);
        _question.SetShrink(_cancel, 0);
        _question.SetShrink(_confirm, 0);
        AddChild(_content);
        AddChild(_question);
    }

    /// <summary>What it holds while it isn't asking, in a row: the button that starts the step.</summary>
    public Panel Content => _content;

    /// <summary>What it asks ("Delete this list?"), before its buttons, in the secondary color; what assistive technology calls the question.</summary>
    public string Question
    {
        get => _text.Text;
        set
        {
            if (_text.Text == value) return;
            _text.Text = value;
            _question.LabelChanged();
        }
    }

    /// <summary>The words on the button that goes ahead: "OK" unless set; better, what it does ("Delete").</summary>
    public string ConfirmText
    {
        get => ((Label)_confirm.Content!).Text;
        set => ((Label)_confirm.Content!).Text = value;
    }

    /// <summary>The words on the button that cancels: "Cancel" unless set.</summary>
    public string CancelText
    {
        get => ((Label)_cancel.Content!).Text;
        set => ((Label)_cancel.Content!).Text = value;
    }

    /// <summary>The button that goes ahead, last.</summary>
    public Button ConfirmButton => _confirm;

    /// <summary>The button that cancels, before the one that goes ahead.</summary>
    public Button CancelButton => _cancel;

    /// <summary>
    /// Whether going ahead destroys something: its button is filled with the theme's error color, and Cancel is the
    /// default button (where asking puts focus).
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

    /// <summary>The button asking puts focus on: Cancel when <see cref="IsDestructive"/>, else the one that goes ahead.</summary>
    public Button DefaultButton => _isDestructive ? _cancel : _confirm;

    /// <summary>
    /// Whether it asks: the question shows in place of what it holds. Setting it raises <see cref="AskingChanged"/> and
    /// moves focus as the class says; it raises neither <see cref="Confirmed"/> nor <see cref="Cancelled"/>.
    /// </summary>
    public bool IsAsking
    {
        get => _isAsking;
        set => SetAsking(value);
    }

    /// <summary>Raised with <see cref="IsAsking"/> whenever it changes, the user answering included.</summary>
    public event Action<bool>? AskingChanged;

    /// <summary>Raised when the user goes ahead, after the question has gone.</summary>
    public event Action? Confirmed;

    /// <summary>Raised when the user cancels (Cancel, or Escape), after the question has gone.</summary>
    public event Action? Cancelled;

    /// <summary>Asks: shows the question with focus on its default button.</summary>
    public void Ask() => SetAsking(true);

    /// <summary>Goes ahead, as its button does: the question goes, then <see cref="Confirmed"/> is raised. Nothing while it isn't asking or the button is disabled.</summary>
    public void Confirm()
    {
        if (!_isAsking || !_confirm.IsEffectivelyEnabled) return;
        SetAsking(false);
        Confirmed?.Invoke();
    }

    /// <summary>Cancels, as its Cancel button or Escape does: the question goes, then <see cref="Cancelled"/> is raised. Nothing while it isn't asking.</summary>
    public void Cancel()
    {
        if (!_isAsking) return;
        SetAsking(false);
        Cancelled?.Invoke();
    }

    private void SetAsking(bool value)
    {
        if (_isAsking == value) return;
        // Focus on the question when it goes would be lost with it; it goes back to what started the step. Hidden, an
        // element gives up focus without telling anyone (as on the web), so whether it had focus is asked first.
        var focusWasOnQuestion = !value && Holds(_question, Window?.FocusedElement);
        _isAsking = value;
        _question.IsVisible = value;
        _content.IsVisible = !value;
        // Told before focus moves: what focus moving runs (a LostFocus handler) may change it again, and what is told
        // then is the last word, not overwritten by this change told after it.
        AskingChanged?.Invoke(value);
        if (_isAsking != value) return;
        if (value) _ = DefaultButton.Focus();
        else if (focusWasOnQuestion && FirstFocusable(_content) is { } first) _ = first.Focus();
    }

    private static bool Holds(Element ancestor, Element? element)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (ReferenceEquals(e, ancestor)) return true;
        }
        return false;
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

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !_isAsking || e.Kind != KeyEventKind.Down || e.Key != Key.Escape || e.Modifiers != KeyModifiers.None) return;
        if (!Holds(_question, Window?.FocusedElement)) return;
        e.Handled = true;
        Cancel();
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Question", ElementDetails.Quote(Question));
        details.Add("Asking", ElementDetails.Bool(_isAsking));
        details.Add("Destructive", ElementDetails.Bool(_isDestructive));
    }

    /// <summary>What it holds: a row, as a toolbar's items are.</summary>
    private sealed class ContentPanel : Flex;

    /// <summary>The question and its buttons in a row, read as a group named by the question.</summary>
    private sealed class QuestionRow(AskFirst owner) : Flex
    {
        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

        protected internal override string? DefaultAccessibilityLabel => owner.Question.Length > 0 ? owner.Question : null;

        public void LabelChanged() => NotifyAccessibilityChanged(AccessibilityChanges.Label);
    }
}
