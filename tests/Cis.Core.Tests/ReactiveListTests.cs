using Cis.Reactive;
using Cis.Testing;

namespace Cis.Core.Tests;

/// <summary>
/// A list whose readers follow it: what reads its count and what reads its items are told apart, writes that change
/// nothing tell no one, and what follows it change by change is told every change, in order, even in a batch.
/// </summary>
public class ReactiveListTests
{
    [Fact]
    public void Reading_the_count_follows_items_coming_and_going_and_reading_the_items_follows_any_change()
    {
        var list = new ReactiveList<string>(["a", "b"]);
        var counts = new List<int>();
        var contents = new List<string>();
        using var count = new Effect(() => counts.Add(list.Count));
        using var items = new Effect(() => contents.Add(string.Join(",", list)));

        list.Add("c");
        list[0] = "A";
        list.Move(0, 2);
        list.RemoveAt(0);
        list.Insert(1, "d");
        list.Clear();

        // A replacement and a move change no count.
        Assert.Equal([2, 3, 2, 3, 0], counts);
        Assert.Equal(["a,b", "a,b,c", "A,b,c", "b,c,A", "c,A", "c,d,A", ""], contents);
    }

    [Fact]
    public void A_write_that_changes_nothing_tells_no_one()
    {
        var list = new ReactiveList<string>(["a", "b"]);
        var runs = 0;
        var told = new List<ListChange>();
        using var effect = new Effect(() =>
        {
            _ = list.Count;
            _ = list[0];
            runs++;
        });
        using var following = list.Follow(told.Add);

        list[0] = "a";
        list.Move(1, 1);
        list.InsertRange(1, []);
        list.RemoveRange(1, 0);
        Assert.False(list.Remove("z"));
        new ReactiveList<string>().Clear();
        new ReactiveList<string>().Reset([]);

        Assert.Equal(1, runs);
        Assert.Empty(told);
    }

    [Fact]
    public void Followers_are_told_each_change_as_it_is_made_even_in_a_batch_which_runs_readers_once()
    {
        var list = new ReactiveList<int>([1, 2, 3]);
        var told = new List<ListChange>();
        var shownCounts = new List<int>();
        using var following = list.Follow(told.Add);
        using var effect = new Effect(() => shownCounts.Add(list.Count));

        Reactive.Reactive.Batch(() =>
        {
            list.Insert(0, 0);
            list.AddRange([4, 5]);
            list.RemoveRange(1, 2);
            list.Move(0, 3);
            list[1] = 9;
            // Told before the batch ends: a follower records what changed when it changed.
            Assert.Equal(5, told.Count);
        });

        Assert.Equal(
        [
            new ListChange(ListChangeKind.Inserted, 0, 1, 0),
            new ListChange(ListChangeKind.Inserted, 4, 2, 4),
            new ListChange(ListChangeKind.Removed, 1, 2, 1),
            new ListChange(ListChangeKind.Moved, 0, 1, 3),
            new ListChange(ListChangeKind.Replaced, 1, 1, 1),
        ], told);
        Assert.Equal([3, 4], shownCounts);
        Assert.Equal([3, 9, 5, 0], list.Peek());

        list.Reset([7, 8]);
        Assert.Equal(new ListChange(ListChangeKind.Reset, 0, 2, 0), told[^1]);
        Assert.Equal([3, 4, 2], shownCounts);
    }

    [Fact]
    public void Changes_replayed_in_order_on_a_copy_give_the_list()
    {
        // What a follower does: keep its own copy up to date from the changes alone.
        var random = new Random(7);
        var list = new ReactiveList<int>();
        var copy = new List<int>();
        using var following = list.Follow(change =>
        {
            var items = list.Peek();
            switch (change.Kind)
            {
                case ListChangeKind.Inserted:
                    for (var i = 0; i < change.Count; i++) copy.Insert(change.Index + i, items[change.Index + i]);
                    break;
                case ListChangeKind.Removed:
                    copy.RemoveRange(change.Index, change.Count);
                    break;
                case ListChangeKind.Moved:
                    var item = copy[change.Index];
                    copy.RemoveAt(change.Index);
                    copy.Insert(change.To, item);
                    break;
                case ListChangeKind.Replaced:
                    for (var i = 0; i < change.Count; i++) copy[change.Index + i] = items[change.Index + i];
                    break;
                default:
                    copy.Clear();
                    copy.AddRange(items);
                    break;
            }
        });

        var next = 0;
        for (var step = 0; step < 2000; step++)
        {
            var count = list.Peek().Count;
            switch (random.Next(7))
            {
                case 0:
                    list.Insert(random.Next(count + 1), next++);
                    break;
                case 1:
                    list.InsertRange(random.Next(count + 1), Enumerable.Range(next, random.Next(4)));
                    next += 4;
                    break;
                case 2 when count > 0:
                    var at = random.Next(count);
                    list.RemoveRange(at, random.Next(Math.Min(3, count - at) + 1));
                    break;
                case 3 when count > 0:
                    list.Move(random.Next(count), random.Next(count));
                    break;
                case 4 when count > 0:
                    list[random.Next(count)] = next++;
                    break;
                case 5 when random.Next(20) == 0:
                    list.Reset(list.Peek().Where(item => item % 2 == 0));
                    break;
                default:
                    list.Add(next++);
                    break;
            }
            Assert.Equal(list.Peek(), copy);
        }
    }

    [Fact]
    public void Removing_all_that_match_tells_each_run_of_neighbors_the_last_first_and_runs_readers_once()
    {
        var list = new ReactiveList<int>([1, 2, 3, 4, 5, 6, 7, 8]);
        var told = new List<ListChange>();
        var runs = 0;
        using var following = list.Follow(told.Add);
        using var effect = new Effect(() =>
        {
            _ = list.Count;
            runs++;
        });

        Assert.Equal(5, list.RemoveAll(i => i is 2 or 3 or 5 or 7 or 8));
        Assert.Equal([1, 4, 6], list.Peek());
        Assert.Equal(
        [
            new ListChange(ListChangeKind.Removed, 6, 2, 6),
            new ListChange(ListChangeKind.Removed, 4, 1, 4),
            new ListChange(ListChangeKind.Removed, 1, 2, 1),
        ], told);
        Assert.Equal(2, runs);
        Assert.Equal(0, list.RemoveAll(i => i > 100));
        Assert.Equal(2, runs);
        Assert.Equal(300, new ReactiveList<int>(Enumerable.Range(0, 600)).RemoveAll(i => i % 2 == 0));
    }

    [Fact]
    public void Peek_reads_without_subscribing()
    {
        var list = new ReactiveList<int>([1]);
        var runs = 0;
        using var effect = new Effect(() =>
        {
            _ = list.Peek().Count + list.Peek()[0];
            runs++;
        });
        list.Add(2);
        list[0] = 5;
        Assert.Equal(1, runs);
    }

    [Fact]
    public void A_reset_from_the_list_itself_reads_it_before_it_is_emptied()
    {
        var list = new ReactiveList<int>([3, 1, 2]);
        list.Reset(list.Peek().OrderBy(item => item));
        Assert.Equal([1, 2, 3], list.Peek());
        list.Reset(list.Where(item => item > 1));
        Assert.Equal([2, 3], list.Peek());
    }

    [Fact]
    public void A_follower_can_neither_change_the_list_nor_stop_while_it_is_told_and_stops_when_disposed()
    {
        var list = new ReactiveList<int>();
        IDisposable? following = null;
        Exception? changed = null;
        following = list.Follow(_ => changed = Record.Exception(() => list.Add(0)));
        list.Add(1);
        Assert.IsType<InvalidOperationException>(changed);
        Assert.Equal([1], list.Peek());

        following.Dispose();
        following.Dispose();
        Assert.Equal(0, list.FollowerCount);
        changed = null;
        list.Add(2);
        Assert.Null(changed);
    }

    [Fact]
    public void What_a_follower_sets_off_runs_once_it_was_told_and_what_it_reads_subscribes_nothing()
    {
        var list = new ReactiveList<int>();
        var poked = new Signal<int>(0);
        var other = new Signal<int>(0);
        var seen = new List<int>();
        using var following = list.Follow(change =>
        {
            _ = other.Value;
            poked.Value = poked.Peek() + 1;
        });
        var outerRuns = 0;
        // Changed from an effect: the follower's read doesn't make the effect follow `other`.
        using var changer = new Effect(() =>
        {
            outerRuns++;
            if (poked.Value == 0) list.Add(1);
        });
        // Run after the follower was told, so it may change the list itself.
        using var reacting = new Effect(() =>
        {
            seen.Add(poked.Value);
            if (poked.Peek() % 2 == 1) list.Add(poked.Peek() + 1);
        });

        Assert.Equal([1, 2], list.Peek());
        Assert.Equal([1, 2], seen);
        var runs = outerRuns;
        other.Value = 1;
        Assert.Equal(runs, outerRuns);

        // Changed outside any computation: the effect runs once the follower was told, not in the middle of it.
        list.Add(3);
        Assert.Equal([1, 2, 3, 4], list.Peek());
        Assert.Equal([1, 2, 3, 4], seen);
    }

    [Fact]
    public void Disposed_readers_leave_the_list()
    {
        var list = new ReactiveList<int>([1]);
        var effect = new Effect(() => _ = list.Count + list[0]);
        effect.Dispose();
        var runs = 0;
        using var other = new Effect(() =>
        {
            _ = list.Count;
            runs++;
        });
        list.Add(2);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Only_the_thread_that_made_it_reads_or_changes_it()
    {
        var list = new ReactiveList<int>([1]);
        Exception? read = null, write = null, follow = null;
        var other = new Thread(() =>
        {
            read = Record.Exception(() => list.Count);
            write = Record.Exception(() => list.Add(2));
            follow = Record.Exception(() => list.Follow(_ => { }));
        });
        other.Start();
        other.Join();
        Assert.IsType<InvalidOperationException>(read);
        Assert.IsType<InvalidOperationException>(write);
        Assert.IsType<InvalidOperationException>(follow);
    }

    [Fact]
    public void Changing_it_allocates_nothing_followed_or_not_once_it_has_room()
    {
        var list = new ReactiveList<int>();
        for (var i = 0; i < 64; i++) list.Add(i);
        list.Clear();
        var seen = 0;
        using var effect = new Effect(() => seen += list.Count);
        void Change()
        {
            list.Add(1);
            list.Insert(0, 2);
            list[0] = 3;
            list.Move(0, 1);
            list.RemoveAt(0);
            list.Clear();
        }
        Change();
        Assert.Equal(0, Allocations.Measure(Change));

        var told = 0;
        using var following = list.Follow(_ => told++);
        Change();
        Assert.Equal(0, Allocations.Measure(Change));
        Assert.True(told > 0);
    }
}
