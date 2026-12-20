using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// A seat's text input (<c>zwp_text_input_v3</c>): how the input method the compositor runs for the seat composes
/// and commits text in the app's windows.
/// </summary>
/// <remarks>
/// <para>
/// The compositor says which of the app's surfaces the text input is on (<c>enter</c>, <c>leave</c>), following the
/// keyboard, and only while it has an input method to give text input to: without one the text input never enters,
/// and keys type through the keymap alone. The view the text input is on turns it on while an editable that may use
/// an input method has focus, and tells it the text around the caret, what the text is and where the caret is drawn
/// (<see cref="LinuxView"/>).
/// </para>
/// <para>
/// What the input method does arrives as a batch: a composition (preedit), text to commit and text around the caret
/// to delete, applied together when <c>done</c> ends the batch. Each <c>commit</c> request is counted: a <c>done</c>
/// carrying the count is the input method's answer to all the state the app sent, and only then does the app send
/// the state the batch left (the protocol's rule, so that the input method never reads state it has not caught up
/// with).
/// </para>
/// </remarks>
internal sealed class WaylandTextInput : IDisposable, ZwpTextInputV3.IEvents
{
    private readonly WaylandSeat _seat;
    private nint _proxy;
    private LinuxView? _view;
    // The batch the input method sends, until done.
    private string? _preedit;
    private int _preeditBegin, _preeditEnd;
    private string? _commit;
    private uint _deleteBefore, _deleteAfter;

    public WaylandTextInput(WaylandSeat seat, nint manager)
    {
        _seat = seat;
        _proxy = ZwpTextInputManagerV3.GetTextInput(manager, seat.Proxy);
        ZwpTextInputV3.Listen(_proxy, this);
    }

    /// <summary>Whether the app asked for the text input to be on (<c>enable</c>), since the compositor last put it on a surface.</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>How many times the app committed state: what a <c>done</c> answering all of it carries.</summary>
    public uint Commits { get; private set; }

    /// <summary>The view the text input is on, if one of the app's.</summary>
    public LinuxView? View => _view;

    void ZwpTextInputV3.IEvents.Enter(nint proxy, nint surface)
    {
        _view = _seat.ViewOf(surface);
        IsEnabled = false;
        ClearBatch();
        _view?.OnInputMethodEntered(this);
    }

    void ZwpTextInputV3.IEvents.Leave(nint proxy, nint surface)
    {
        // The compositor ignores the text input's requests until it enters again: it is off.
        var view = _view;
        _view = null;
        IsEnabled = false;
        ClearBatch();
        view?.OnInputMethodLeft(this);
    }

    void ZwpTextInputV3.IEvents.PreeditString(nint proxy, string? text, int cursorBegin, int cursorEnd)
    {
        _preedit = text;
        (_preeditBegin, _preeditEnd) = (cursorBegin, cursorEnd);
    }

    void ZwpTextInputV3.IEvents.CommitString(nint proxy, string? text) => _commit = text;

    void ZwpTextInputV3.IEvents.DeleteSurroundingText(nint proxy, uint beforeLength, uint afterLength) =>
        (_deleteBefore, _deleteAfter) = (beforeLength, afterLength);

    void ZwpTextInputV3.IEvents.Done(nint proxy, uint serial)
    {
        var batch = new InputMethodBatch(_preedit, _preeditBegin, _preeditEnd, _commit, _deleteBefore, _deleteAfter);
        ClearBatch();
        if (_view is not { } view || !IsEnabled) return;
        view.OnInputMethodDone(this, batch, caughtUp: serial == Commits);
    }

    private void ClearBatch()
    {
        _preedit = _commit = null;
        _preeditBegin = _preeditEnd = 0;
        _deleteBefore = _deleteAfter = 0;
    }

    /// <summary>Turns the text input on, its state reset; takes effect with the next <see cref="Commit"/>.</summary>
    public void Enable()
    {
        ZwpTextInputV3.Enable(_proxy);
        IsEnabled = true;
    }

    /// <summary>Turns the text input off; takes effect with the next <see cref="Commit"/>.</summary>
    public void Disable()
    {
        ZwpTextInputV3.Disable(_proxy);
        IsEnabled = false;
    }

    /// <summary>
    /// Sends what the input method reads of the editable: the text around the caret with the caret and the selection's
    /// anchor (UTF-8 offsets into it), why it changed, what the text is, and where the caret is drawn on the surface.
    /// Takes effect with the next <see cref="Commit"/>.
    /// </summary>
    public void SetState(in InputMethodState state)
    {
        ZwpTextInputV3.SetSurroundingText(_proxy, state.Text, state.Cursor, state.Anchor);
        ZwpTextInputV3.SetTextChangeCause(_proxy, state.Cause);
        ZwpTextInputV3.SetContentType(_proxy, state.Hint, state.Purpose);
        var caret = state.Caret;
        ZwpTextInputV3.SetCursorRectangle(_proxy, caret.X, caret.Y, caret.Width, caret.Height);
    }

    /// <summary>Sends where the caret is drawn on the surface alone. Takes effect with the next <see cref="Commit"/>.</summary>
    public void SetCaret(SurfaceRect caret) => ZwpTextInputV3.SetCursorRectangle(_proxy, caret.X, caret.Y, caret.Width, caret.Height);

    /// <summary>Applies what was sent since the last commit, and counts it.</summary>
    public void Commit()
    {
        ZwpTextInputV3.Commit(_proxy);
        Commits++;
    }

    /// <summary>A view is closing: the text input is no longer on it.</summary>
    public void OnViewClosing(LinuxView view)
    {
        if (_view != view) return;
        _view = null;
        IsEnabled = false;
        ClearBatch();
    }

    public void Dispose()
    {
        if (_proxy == 0) return;
        ZwpTextInputV3.Destroy(_proxy);
        _proxy = 0;
        _view = null;
    }
}

/// <summary>
/// What an input method sent in one batch: the composition (null for none) with the caret or selection in it as UTF-8
/// offsets (both -1 to hide the caret), the text to commit (null for none), and how many UTF-8 bytes to delete before
/// and after the caret.
/// </summary>
internal readonly record struct InputMethodBatch(string? Preedit, int PreeditBegin, int PreeditEnd, string? Commit, uint DeleteBefore, uint DeleteAfter)
{
    /// <summary>Whether the batch changes nothing but to end a composition, if there is one.</summary>
    public bool IsEmpty => Preedit is null && Commit is null && DeleteBefore == 0 && DeleteAfter == 0;
}

/// <summary>What the input method is told of an editable (<see cref="WaylandTextInput.SetState"/>).</summary>
internal readonly record struct InputMethodState(
    string Text, int Cursor, int Anchor, ZwpTextInputV3.ChangeCause Cause,
    ZwpTextInputV3.ContentHint Hint, ZwpTextInputV3.ContentPurpose Purpose, SurfaceRect Caret);

/// <summary>A rectangle on a surface, in its coordinates (the view's logical units, whole).</summary>
internal readonly record struct SurfaceRect(int X, int Y, int Width, int Height);
