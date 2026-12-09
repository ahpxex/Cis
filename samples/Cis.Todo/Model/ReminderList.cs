using Cis.Reactive;

namespace Cis.Todo;

/// <summary>The colors a list can be: its icon, its title and its reminders' check boxes are drawn in it.</summary>
public enum ListColor
{
    Red,
    Orange,
    Yellow,
    Green,
    Blue,
    Purple,
    Brown,
}

/// <summary>A list the user made: its name, its color, and whether it shows the reminders already done.</summary>
public sealed class ReminderList
{
    internal ReminderList(int id, string name, ListColor color)
    {
        Id = id;
        Name = new Signal<string>(name);
        Color = new Signal<ListColor>(color);
    }

    public int Id { get; }

    public Signal<string> Name { get; }

    public Signal<ListColor> Color { get; }

    /// <summary>Whether the list shows the reminders in it that are done, under those still to do.</summary>
    public Signal<bool> ShowCompleted { get; } = new(false);

    public override string ToString() => Name.Peek();
}
