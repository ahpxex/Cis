namespace Cis.Todo.Tests;

public class TodoListTests
{
    [Fact]
    public void Adding_trims_the_title_and_a_blank_one_adds_nothing()
    {
        var list = new TodoList();
        var milk = list.Add("  Milk ");
        Assert.Equal("Milk", milk!.Title.Value);
        Assert.Null(list.Add(""));
        Assert.Null(list.Add(" \t "));
        Assert.Equal([milk], list.Items.Value);
    }

    [Fact]
    public void Items_with_one_title_are_told_apart()
    {
        var list = new TodoList();
        var first = list.Add("Milk")!;
        var second = list.Add("Milk")!;
        Assert.NotEqual(first.Id, second.Id);
        list.Remove(first);
        Assert.Equal([second], list.Items.Value);
        // An id isn't given out again, even after its item goes.
        Assert.DoesNotContain(list.Add("Milk")!.Id, new[] { first.Id, second.Id });
    }

    [Fact]
    public void Counts_and_filters_follow_what_is_done()
    {
        var list = new TodoList();
        var milk = list.Add("Milk")!;
        var eggs = list.Add("Eggs")!;
        var bread = list.Add("Bread")!;
        eggs.Done.Value = true;
        Assert.Equal((2, 1), (list.Remaining, list.DoneCount));
        Assert.Equal([milk, eggs, bread], list.Shown(TodoFilter.All));
        Assert.Equal([milk, bread], list.Shown(TodoFilter.Active));
        Assert.Equal([eggs], list.Shown(TodoFilter.Done));
    }

    [Fact]
    public void Clearing_what_is_done_keeps_the_rest_in_order()
    {
        var list = new TodoList();
        var milk = list.Add("Milk")!;
        list.Add("Eggs")!.Done.Value = true;
        var bread = list.Add("Bread")!;
        list.Add("Tea")!.Done.Value = true;
        list.ClearDone();
        Assert.Equal([milk, bread], list.Items.Value);
    }

    [Fact]
    public void Renaming_trims_and_a_blank_title_removes_the_item()
    {
        var list = new TodoList();
        var milk = list.Add("Milk")!;
        list.Rename(milk, " Oat milk  ");
        Assert.Equal("Oat milk", milk.Title.Value);
        list.Rename(milk, "  ");
        Assert.Empty(list.Items.Value);
        Assert.Equal("Oat milk", milk.Title.Value);
    }
}
