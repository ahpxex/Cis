using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// Ties an element to a value of a focus signal (<c>focused: focus.Is(Field.Name)</c>): the element takes focus when
/// the signal holds the value, and the signal holds the value while the element has focus. Made with
/// <see cref="FocusBindingExtensions.Is{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// State then says where the keyboard is, and moving it is setting a value: <c>focus.Value = Field.Name</c> focuses
/// the element tied to <c>Field.Name</c>; setting a value no element is tied to (the default, as "nowhere") takes focus
/// from the element tied to the one before, if it has it. A value set before its element is built waits for it: the
/// element takes focus once the outermost block making it is built, as with <c>autoFocus</c> (of the two, the last to
/// ask in a build wins).
/// </para>
/// <para>
/// The signal follows focus wherever it moves (a click, Tab, the app): to the value of the element that has it, or to
/// the default when focus goes to an element tied to nothing, or nowhere, or when the element that has it is hidden,
/// disabled or leaves the tree. It doesn't change when the window stops being the one the user works in: focus is
/// still there when the window comes back.
/// </para>
/// <para>
/// The element takes focus only if it can then (it is in a window, focusable, shown and enabled); the signal keeps the
/// value either way. An element has one binding.
/// </para>
/// </remarks>
public abstract class FocusBinding
{
    private protected FocusBinding()
    {
    }

    internal abstract void Attach(Element element);

    /// <summary>The element became its window's focused element.</summary>
    internal abstract void OnAssigned();

    /// <summary>The element stopped being its window's focused element.</summary>
    internal abstract void OnReleased();
}

/// <summary>Makes <see cref="FocusBinding"/>s.</summary>
public static class FocusBindingExtensions
{
    /// <summary>
    /// Ties an element to <paramref name="value"/> of <paramref name="focus"/>: <c>focused: focus.Is(Field.Name)</c>.
    /// The signal's default value (<c>null</c> for a reference type) means no element of it has focus.
    /// </summary>
    public static FocusBinding Is<T>(this Signal<T> focus, T value)
    {
        ArgumentNullException.ThrowIfNull(focus);
        return new FocusBinding<T>(focus, value);
    }
}

internal sealed class FocusBinding<T>(Signal<T> focus, T value) : FocusBinding
{
    private Element? _element;

    internal override void Attach(Element element)
    {
        if (_element is not null) throw new InvalidOperationException("A focus binding ties one element.");
        if (element.FocusBinding is not null) throw new InvalidOperationException("The element already has a focus binding.");
        _element = element;
        element.FocusBinding = this;
        using (element.Enter())
        {
            var holds = new Computed<bool>(() => Holds(focus.Value));
            _ = new Effect(() =>
            {
                var now = holds.Value;
                Reactive.Reactive.Untracked(() => Follow(element, now));
            });
        }
    }

    private static void Follow(Element element, bool holds)
    {
        var focused = element.Window?.FocusedElement == element;
        if (holds && !focused)
        {
            // Being built, the element isn't in its window yet: it takes focus once the build is done.
            if (Builder.IsBuilding) Builder.FocusWhenBuilt(element);
            else element.Focus();
        }
        else if (!holds && focused)
        {
            element.Window!.Unfocus(element);
        }
    }

    internal override void OnAssigned() => focus.Value = value;

    internal override void OnReleased()
    {
        if (Holds(focus.Peek())) focus.Value = default!;
    }

    private bool Holds(T current) => EqualityComparer<T>.Default.Equals(current, value);
}
