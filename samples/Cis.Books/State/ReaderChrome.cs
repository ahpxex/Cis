using Cis.Reactive;
using Cis.Threading;

namespace Cis.Books;

/// <summary>
/// Whether the reader's title and toolbar show, as in Apple Books: they show while the pointer moves, and go once it
/// has been still for <see cref="IdleDelay"/> or the reader moves on in the book, so the page is left alone to read.
/// While the pointer is over them, the keyboard is on one of their buttons, or something they opened is open, they
/// stay. On the UI thread.
/// </summary>
/// <remarks>
/// They go only when nothing holds them; held when they would go, they look again after another <see cref="IdleDelay"/>.
/// Moving the pointer, the most frequent thing told, sets the one timer again and allocates nothing.
/// </remarks>
public sealed class ReaderChrome : IDisposable
{
    /// <summary>How long the pointer stays still before the title and toolbar go.</summary>
    public static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(3);

    private readonly DispatcherTimer _idle;
    private readonly Func<bool> _held;
    private bool _pointerOver;
    private bool _focused;

    /// <param name="dispatcher">The window's dispatcher, whose clock times the pointer's stillness.</param>
    /// <param name="held">Whether something the toolbar opened is open (a panel, the contents), which keeps it.</param>
    public ReaderChrome(Dispatcher dispatcher, Func<bool> held)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(held);
        _held = held;
        _idle = dispatcher.CreateTimer(GoIfFree);
        // Shown as the book opens, until the reader settles to it.
        _idle.Start(IdleDelay);
    }

    /// <summary>Whether the title and toolbar show.</summary>
    public Signal<bool> Shown { get; } = new(true);

    /// <summary>The pointer moved over the window: they show, until it has been still a while.</summary>
    public void PointerMoved()
    {
        Shown.Value = true;
        _idle.Start(IdleDelay);
    }

    /// <summary>The pointer came over the title or toolbar, or left them.</summary>
    public void PointerOver(bool over) => _pointerOver = over;

    /// <summary>
    /// The keyboard came to one of the toolbar's buttons (by Tab), which shows them, or left them.
    /// </summary>
    public void Focused(bool focused)
    {
        _focused = focused;
        if (!focused) return;
        Shown.Value = true;
        _idle.Start(IdleDelay);
    }

    /// <summary>The reader moved on in the book (turned a page, scrolled): they go, unless held.</summary>
    public void ReaderMoved() => GoIfFree();

    private void GoIfFree()
    {
        if (!Shown.Peek()) return;
        if (_pointerOver || _focused || _held())
        {
            _idle.Start(IdleDelay);
            return;
        }
        _idle.Stop();
        Shown.Value = false;
    }

    public void Dispose() => _idle.Dispose();
}
