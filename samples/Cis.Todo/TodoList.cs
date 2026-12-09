using System.Collections.Immutable;
using Cis.Reactive;

namespace Cis.Todo;

/// <summary>A thing to do: its title and whether it is done, each a signal the row showing it binds.</summary>
public sealed class TodoItem(int id, string title)
{
    /// <summary>Tells items apart, also two with the same title: the list's rows are kept by it.</summary>
    public int Id { get; } = id;

    public Signal<string> Title { get; } = new(title);

    public Signal<bool> Done { get; } = new(false);
}

/// <summary>Which items the list shows.</summary>
public enum TodoFilter
{
    All,
    Active,
    Done,
}

/// <summary>
/// The todo list: its items in the order they were added. Reading <see cref="Items"/>, <see cref="Remaining"/> or
/// <see cref="Shown"/> while tracking ties the reader to the changes that affect what it read.
/// </summary>
public sealed class TodoList
{
    private int _nextId;

    /// <summary>The items, a new list whenever one is added or removed.</summary>
    public Signal<ImmutableList<TodoItem>> Items { get; } = new(ImmutableList<TodoItem>.Empty);

    /// <summary>How many items aren't done.</summary>
    public int Remaining => Items.Value.Count(item => !item.Done.Value);

    /// <summary>How many items are done.</summary>
    public int DoneCount => Items.Value.Count(item => item.Done.Value);

    /// <summary>Adds an item titled <paramref name="title"/>, trimmed; a blank title adds nothing.</summary>
    /// <returns>The item added, or null.</returns>
    public TodoItem? Add(string title)
    {
        title = title.Trim();
        if (title.Length == 0) return null;
        var item = new TodoItem(_nextId++, title);
        Items.Value = Items.Peek().Add(item);
        return item;
    }

    public void Remove(TodoItem item) => Items.Value = Items.Peek().Remove(item);

    /// <summary>Gives <paramref name="item"/> a new title, trimmed; a blank one removes the item.</summary>
    public void Rename(TodoItem item, string title)
    {
        title = title.Trim();
        if (title.Length == 0) Remove(item);
        else item.Title.Value = title;
    }

    /// <summary>Removes the items that are done.</summary>
    public void ClearDone() => Items.Value = Items.Peek().RemoveAll(item => item.Done.Peek());

    /// <summary>The items <paramref name="filter"/> shows, in order.</summary>
    public IEnumerable<TodoItem> Shown(TodoFilter filter) => filter switch
    {
        TodoFilter.Active => Items.Value.Where(item => !item.Done.Value),
        TodoFilter.Done => Items.Value.Where(item => item.Done.Value),
        _ => Items.Value,
    };
}
