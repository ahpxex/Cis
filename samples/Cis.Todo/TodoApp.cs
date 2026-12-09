using Cis.UI;

namespace Cis.Todo;

/// <summary>The todo app: one window over a list kept in memory for as long as the app runs.</summary>
public sealed class TodoApp(TodoList list) : Application(() => TodoWindow.Create(list))
{
    public TodoApp()
        : this(new TodoList())
    {
    }

    public TodoList List => list;
}
