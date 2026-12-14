namespace Cis.Reactive;

/// <summary>
/// One page of what a source gives a page at a time (a search's results, a feed): its items, where the next page is if
/// there is one, and how many items there are in all if the source says. A <see cref="PagedResource{TKey, TItem, TCursor}"/>
/// loads them.
/// </summary>
/// <remarks>
/// Whether there is a next page is said by which constructor made it, not by a cursor's value: an offset of 0, or a
/// page number, is as much a cursor as a link is.
/// </remarks>
/// <typeparam name="TItem">What the pages list.</typeparam>
/// <typeparam name="TCursor">What the source asks for to give the next page: a link, an offset, a token of its own.</typeparam>
public readonly struct Page<TItem, TCursor>
    where TCursor : notnull
{
    private readonly IReadOnlyList<TItem>? _items;

    /// <summary>The last page: there is none after it.</summary>
    public Page(IReadOnlyList<TItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items;
    }

    /// <summary>A page with another after it, which <paramref name="next"/> asks for.</summary>
    public Page(IReadOnlyList<TItem> items, TCursor next)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(next);
        _items = items;
        Next = next;
        HasNext = true;
    }

    /// <summary>The page's items, in the source's order; none for a page made as <c>default</c>.</summary>
    public IReadOnlyList<TItem> Items => _items ?? [];

    /// <summary>Whether there is a page after this one.</summary>
    public bool HasNext { get; }

    /// <summary>What asks for the next page; <c>default</c> on the last.</summary>
    public TCursor? Next { get; }

    /// <summary>How many items there are in all, on every page, if the source says.</summary>
    public int? Total { get; init; }
}
