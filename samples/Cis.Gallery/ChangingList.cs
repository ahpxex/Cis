using Cis.Reactive;

namespace Cis.Gallery;

/// <summary>
/// The list the changing list's page shows twice, as chips a <c>For</c> builds and as rows of a virtual list: a
/// reactive list changed item by item, by the page's buttons and by the soak run, which both views follow change by
/// change.
/// </summary>
public sealed class ChangingList
{
    /// <summary>How many items it starts with, and has again after <see cref="Restore"/>.</summary>
    public const int Initial = 8;

    private int _next = Initial + 1;

    public ReactiveList<string> Items { get; } = new(Enumerable.Range(1, Initial).Select(Name));

    /// <summary>Inserts a new item at <paramref name="index"/>.</summary>
    public void Add(int index) => Items.Insert(index, Name(_next++));

    /// <summary>Gives the item at <paramref name="index"/> a new name: the item is replaced by another.</summary>
    public void Rename(int index) => Items[index] = Name(_next++);

    /// <summary>Makes the list hold what it started with, the next item named as it was then.</summary>
    public void Restore()
    {
        Items.Reset(Enumerable.Range(1, Initial).Select(Name));
        _next = Initial + 1;
    }

    private static string Name(int number) => $"Task {number}";
}
