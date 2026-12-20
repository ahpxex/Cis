using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// An alert the UI draws where the system has no message box (<see cref="IPlatform.HasAlerts"/> false, as on Linux):
/// a <see cref="Dialog"/> over the window with the alert's title, message, buttons and suppression check box, answering
/// as the system's alert does (<see cref="Window.ShowAlertAsync"/>, <see cref="Application.ShowAlertAsync"/>).
/// </summary>
/// <remarks>
/// <para>
/// Its buttons are laid out as the app's dialogs lay theirs out: the default (the first) last, the cancel button before
/// it, the others at the row's start, the second next to the gap. Return presses the default unless it destroys
/// something, Escape the cancel button; without one Escape does nothing, as the system's alerts have it. Focus starts on
/// the default button (on the cancel button when the default destroys something), not on the check box, so that
/// Return answers at once.
/// </para>
/// <para>
/// It is answered as it closes: with the button pressed, or -1 when it closed otherwise (its window closing), in work
/// posted to the window's dispatcher as the system's are. Its style (warning, critical) isn't drawn: the app's dialogs
/// carry no icon, and the buttons' words and the destructive one's color say what is at stake.
/// </para>
/// </remarks>
internal sealed class DrawnAlert : IDisposable
{
    private readonly Dialog _dialog = new();
    private readonly TaskCompletionSource<AlertResult> _result = new();
    private readonly CheckBox? _suppression;
    private readonly Button?[] _buttons;
    private int? _answer;

    private DrawnAlert(AlertOptions options)
    {
        _dialog.Title = options.Title;
        _dialog.Message = options.Message ?? "";
        var count = options.Buttons.Count;
        _buttons = new Button?[count];
        var cancel = -1;
        for (var i = 0; i < count; i++)
        {
            if (options.Buttons[i].IsCancel) cancel = i;
        }

        // The default goes ahead unless it is the cancel button itself.
        var first = options.Buttons[0];
        if (cancel == 0)
        {
            _dialog.ConfirmText = null;
        }
        else
        {
            _dialog.ConfirmText = first.Text;
            _dialog.IsDestructive = first.IsDestructive;
            _buttons[0] = _dialog.ConfirmButton;
        }
        if (cancel >= 0)
        {
            _dialog.CancelText = options.Buttons[cancel].Text;
            _buttons[cancel] = _dialog.CancelButton;
        }
        else
        {
            _dialog.CancelButton.IsVisible = false;
        }

        // The others at the row's start, the last first, so that read from the default they come in their order.
        for (var i = count - 1; i > 0; i--)
        {
            if (i == cancel) continue;
            var index = i;
            var button = new Button(options.Buttons[i].Text) { Style = options.Buttons[i].IsDestructive ? ButtonStyle.Destructive : ButtonStyle.Standard };
            button.Click += () => Answer(index);
            _dialog.ExtraButtons.Add(button);
            _buttons[i] = button;
        }

        if (options.SuppressionText is { } suppression)
        {
            _suppression = new CheckBox(suppression);
            _dialog.Body.Add(_suppression);
        }
        _dialog.Confirmed += () => _answer = 0;
        _dialog.Cancelled += () => _answer = cancel;
    }

    /// <summary>The answer: the button pressed, or -1 when it closed otherwise.</summary>
    public Task<AlertResult> Result => _result.Task;

    /// <summary>Whether it is up.</summary>
    public bool IsOpen => _dialog.IsOpen;

    /// <summary>Shows <paramref name="options"/> over <paramref name="window"/>'s content, focus on its default button.</summary>
    /// <exception cref="InvalidOperationException">The window isn't open or has no content.</exception>
    public static DrawnAlert Show(Window window, AlertOptions options)
    {
        var alert = new DrawnAlert(options);
        var dispatcher = window.Dispatcher;
        alert._dialog.Closed += _ =>
        {
            // Raised as it closes, before the answer that closed it is told: the answer is read once that has run.
            dispatcher.Post(() =>
            {
                alert._result.TrySetResult(new AlertResult(alert._answer ?? -1, alert._suppression?.IsChecked == true));
                alert.Dispose();
            });
        };
        alert._dialog.Show(window);
        alert.FocusDefault();
        return alert;
    }

    /// <summary>Closes it without an answer: it answers -1.</summary>
    public void Close() => _dialog.Close();

    /// <summary>Done with once answered: its dialog, with the buttons and check box in it, goes (closing it, should it be up).</summary>
    public void Dispose() => _dialog.Dispose();

    private void Answer(int index)
    {
        _answer = index;
        _ = _dialog.CloseForAnswer();
    }

    /// <summary>Focus on the button Return presses, else on the first that destroys nothing.</summary>
    private void FocusDefault()
    {
        if (_dialog.DefaultButton is { IsVisible: true } button && button.Focus()) return;
        foreach (var each in _buttons)
        {
            if (each is { IsVisible: true } && each.Style != ButtonStyle.Destructive && each.Focus()) return;
        }
    }
}
