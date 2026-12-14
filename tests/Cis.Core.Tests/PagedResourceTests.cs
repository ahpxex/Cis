using Cis.Reactive;
using Cis.Threading;

namespace Cis.Core.Tests;

/// <summary>
/// Items loaded a page at a time for a key the signals give: pages of the latest key only, whatever order answers come
/// in; a further page asked for only while none loads; reloads and retries by the page they are for; failures told or
/// thrown where the app fails; nothing applied once disposed.
/// </summary>
public sealed class PagedResourceTests
{
    private readonly Dispatcher _dispatcher = new(() => { });
    private readonly Signal<string> _key = new("a");
    // The loads begun, in order: the key, the cursor of a further page (null for the first), the token given, and the
    // answer the test gives.
    private readonly List<(string Key, int? Cursor, CancellationToken Token, TaskCompletionSource<Page<string, int>> Answer)> _loads = new();

    private PagedResource<string, string, int> Make(Func<Exception, string?>? describe = null, Func<string, object?>? itemKey = null) =>
        new(_dispatcher, () => _key.Value, (key, token) => Ask(key, null, token), (key, cursor, token) => Ask(key, cursor, token), describe, itemKey);

    private Task<Page<string, int>> Ask(string key, int? cursor, CancellationToken token)
    {
        // Continuations run as the test answers, so the outcome is posted by the time the answer is given.
        var answer = new TaskCompletionSource<Page<string, int>>();
        _loads.Add((key, cursor, token, answer));
        return answer.Task;
    }

    /// <summary>A page of <paramref name="items"/>, with the cursor <paramref name="next"/> unless it is the last.</summary>
    private static Page<string, int> Page(int? next, params string[] items) =>
        next is { } cursor ? new Page<string, int>(items, cursor) : new Page<string, int>(items);

    private void Answer(int load, Page<string, int> page)
    {
        _loads[load].Answer.SetResult(page);
        _dispatcher.RunPending();
    }

    [Fact]
    public void The_first_page_loads_at_once_and_more_appends_the_next_as_one_change()
    {
        using var resource = Make();
        var load = Assert.Single(_loads);
        Assert.Equal(("a", null), (load.Key, load.Cursor));
        Assert.True(resource.Loading.Peek());
        Assert.False(resource.Settled.IsCompleted);
        Assert.Empty(resource.Items.Peek());

        load.Answer.SetResult(Page(0, "a1", "a2") with { Total = 5 });
        Assert.Empty(resource.Items.Peek());
        _dispatcher.RunPending();
        Assert.Equal(["a1", "a2"], resource.Items.Peek());
        Assert.Equal((false, true, 5), (resource.Loading.Peek(), resource.HasMore.Peek(), resource.Total.Peek()));
        Assert.True(resource.Settled.IsCompletedSuccessfully);

        var changes = new List<ListChange>();
        using var follow = resource.Items.Follow(changes.Add);
        var settled = resource.More();
        // A cursor of 0 is a cursor: the page said there is a next.
        Assert.Equal(("a", 0), (_loads[1].Key, _loads[1].Cursor));
        Assert.True(resource.Loading.Peek());
        Assert.False(settled.IsCompleted);
        // The page after those shown keeps coming while it loads.
        Assert.True(resource.HasMore.Peek());

        // A page that doesn't tell the total leaves the one told.
        Answer(1, Page(null, "a3"));
        Assert.Equal(["a1", "a2", "a3"], resource.Items.Peek());
        Assert.Equal([new ListChange(ListChangeKind.Inserted, 2, 1, 2)], changes);
        Assert.Equal((false, false, 5), (resource.Loading.Peek(), resource.HasMore.Peek(), resource.Total.Peek()));
        Assert.True(settled.IsCompletedSuccessfully);

        // The last page shown, there is no more to ask for.
        Assert.True(resource.More().IsCompleted);
        Assert.Equal(2, _loads.Count);
    }

    [Fact]
    public void More_while_a_page_loads_asks_for_nothing()
    {
        using var resource = Make();
        // The first page loading: nothing is known of a next.
        Assert.Same(resource.Settled, resource.More());
        Assert.Single(_loads);
        Answer(0, Page(1, "a1"));

        var settled = resource.More();
        Assert.Same(settled, resource.More());
        Assert.Equal(2, _loads.Count);
        Assert.False(_loads[1].Token.IsCancellationRequested);
        Answer(1, Page(2, "a2"));
        Assert.Equal(["a1", "a2"], resource.Items.Peek());
        Assert.True(settled.IsCompletedSuccessfully);
    }

    [Fact]
    public void A_new_key_clears_the_items_cancels_what_loads_and_only_its_own_pages_are_shown()
    {
        using var resource = Make();
        Answer(0, Page(1, "a1") with { Total = 9 });
        _ = resource.More();

        _key.Value = "b";
        // The further page of the old key is cancelled, the items and what was known of them go, from the write on.
        Assert.True(_loads[1].Token.IsCancellationRequested);
        Assert.Equal(("b", null), (_loads[2].Key, _loads[2].Cursor));
        Assert.Empty(resource.Items.Peek());
        Assert.Equal((true, false, null), (resource.Loading.Peek(), resource.HasMore.Peek(), resource.Total.Peek()));

        _key.Value = "c";
        Assert.True(_loads[2].Token.IsCancellationRequested);
        Assert.False(_loads[3].Token.IsCancellationRequested);

        // The answers come in the other order: those superseded, coming last, are dropped.
        Answer(3, Page(1, "c1"));
        Answer(2, Page(1, "b1"));
        Answer(1, Page(2, "a2"));
        Assert.Equal(["c1"], resource.Items.Peek());
        Assert.Equal((false, true), (resource.Loading.Peek(), resource.HasMore.Peek()));

        // The next page is the new key's, from its own cursor.
        _ = resource.More();
        Assert.Equal(("c", 1), (_loads[4].Key, _loads[4].Cursor));
    }

    [Fact]
    public void A_superseded_answer_coming_first_neither_shows_nor_ends_the_loading()
    {
        using var resource = Make();
        _key.Value = "b";
        Answer(0, Page(1, "a1"));
        Assert.Empty(resource.Items.Peek());
        Assert.True(resource.Loading.Peek());
        Assert.False(resource.Settled.IsCompleted);

        Answer(1, Page(null, "b1"));
        Assert.Equal(["b1"], resource.Items.Peek());
        Assert.False(resource.Loading.Peek());
    }

    [Fact]
    public void The_key_giving_the_same_key_again_loads_nothing()
    {
        var shout = new Signal<bool>(false);
        using var resource = new PagedResource<string, string, int>(_dispatcher, () => shout.Value ? "a" : _key.Value,
            (key, _) => Task.FromResult(new Page<string, int>([key.ToUpperInvariant()])), (_, _, _) => throw new InvalidOperationException("no more"));
        Assert.Equal(["A"], resource.Items.Peek());
        var changes = 0;
        using var follow = resource.Items.Follow(_ => changes++);
        shout.Value = true;
        Assert.Equal(0, changes);
    }

    [Fact]
    public void A_reload_keeps_the_items_until_the_first_page_comes_again_and_puts_it_in_their_place_as_one_change()
    {
        using var resource = Make();
        Answer(0, Page(1, "a1"));
        _ = resource.More();
        Answer(1, Page(2, "a2"));

        var changes = new List<ListChange>();
        using var follow = resource.Items.Follow(changes.Add);
        var settled = resource.Reload();
        Assert.Equal(("a", null), (_loads[2].Key, _loads[2].Cursor));
        Assert.Equal(["a1", "a2"], resource.Items.Peek());
        Assert.Equal((true, true), (resource.Loading.Peek(), resource.HasMore.Peek()));
        Assert.Empty(changes);

        Answer(2, Page(null, "a0", "a1"));
        Assert.Equal(["a0", "a1"], resource.Items.Peek());
        Assert.Equal([new ListChange(ListChangeKind.Reset, 0, 2, 0)], changes);
        Assert.False(resource.HasMore.Peek());
        Assert.True(settled.IsCompletedSuccessfully);
    }

    [Fact]
    public void Reloads_asked_while_the_first_page_loads_run_one_more_load_after_it()
    {
        using var resource = Make();
        var settled = resource.Reload();
        Assert.Same(settled, resource.Reload());
        Assert.Single(_loads);
        Assert.False(_loads[0].Token.IsCancellationRequested);

        Answer(0, Page(1, "a1"));
        // The first answer shows; the data may have changed since it was asked for, so it is asked for again.
        Assert.Equal(["a1"], resource.Items.Peek());
        Assert.True(resource.Loading.Peek());
        Assert.Equal(("a", null, 2), (_loads[1].Key, _loads[1].Cursor, _loads.Count));
        Assert.False(settled.IsCompleted);
        // Meanwhile, no further page.
        _ = resource.More();
        Assert.Equal(2, _loads.Count);

        Answer(1, Page(1, "a1", "a2"));
        Assert.Equal(["a1", "a2"], resource.Items.Peek());
        Assert.False(resource.Loading.Peek());
        Assert.True(settled.IsCompletedSuccessfully);
        Assert.Equal(2, _loads.Count);
    }

    [Fact]
    public void A_reload_cancels_a_further_page_loading_which_is_never_appended()
    {
        using var resource = Make();
        Answer(0, Page(1, "a1"));
        _ = resource.More();
        _ = resource.Reload();
        Assert.True(_loads[1].Token.IsCancellationRequested);
        Assert.Equal(("a", null), (_loads[2].Key, _loads[2].Cursor));

        // The first page comes before the further one: the further one, answering anyway, is dropped.
        Answer(2, Page(1, "a1'"));
        Answer(1, Page(2, "a2"));
        Assert.Equal(["a1'"], resource.Items.Peek());
        Assert.False(resource.Loading.Peek());
    }

    [Fact]
    public void A_reload_or_more_in_the_batch_that_changes_the_key_loads_the_new_keys_first_page_once()
    {
        using var resource = Make();
        Answer(0, Page(1, "a1"));

        Reactive.Reactive.Batch(() =>
        {
            _key.Value = "b";
            _ = resource.Reload();
        });
        Assert.Equal(2, _loads.Count);
        Assert.Equal(("b", null), (_loads[1].Key, _loads[1].Cursor));
        Answer(1, Page(1, "b1"));

        Reactive.Reactive.Batch(() =>
        {
            _key.Value = "c";
            _ = resource.More();
        });
        Assert.Equal(3, _loads.Count);
        Assert.Equal(("c", null), (_loads[2].Key, _loads[2].Cursor));
        Assert.Empty(resource.Items.Peek());
    }

    [Fact]
    public void A_new_key_takes_the_place_of_a_reload_asked_for()
    {
        using var resource = Make();
        _ = resource.Reload();
        _key.Value = "b";
        Answer(1, Page(null, "b1"));
        Assert.Equal(["b1"], resource.Items.Peek());
        Assert.Equal((false, 2), (resource.Loading.Peek(), _loads.Count));
    }

    [Fact]
    public void Unstarted_it_is_still_until_given_its_thread()
    {
        using var resource = PagedResource<string, string, int>.Unstarted(() => _key.Value,
            (key, _) => Task.FromResult(new Page<string, int>([key.ToUpperInvariant()], 1)), (key, _, _) => Task.FromResult(new Page<string, int>([key + "2"])));
        Assert.Empty(resource.Items.Peek());
        Assert.False(resource.Loading.Peek());
        Assert.True(resource.Reload().IsCompleted);
        Assert.True(resource.More().IsCompleted);
        Assert.True(resource.Retry().IsCompleted);
        _key.Value = "b";
        Assert.Empty(resource.Items.Peek());

        resource.Start(_dispatcher);
        Assert.Equal(["B"], resource.Items.Peek());
        _ = resource.More();
        Assert.Equal(["B", "b2"], resource.Items.Peek());
        Assert.Throws<InvalidOperationException>(() => resource.Start(_dispatcher));

        // Disposed before it starts, it never does.
        var gone = PagedResource<string, string, int>.Unstarted(() => _key.Value,
            (_, _) => throw new InvalidOperationException("never"), (_, _, _) => throw new InvalidOperationException("never"));
        gone.Dispose();
        gone.Start(_dispatcher);
        // Only the resource started watches the key.
        Assert.Equal(1, _key.ObserverCount);
        Assert.False(_dispatcher.HasPending);
    }

    [Fact]
    public void Pages_done_before_they_return_are_applied_then_and_there()
    {
        using var resource = new PagedResource<string, string, int>(_dispatcher, () => _key.Value,
            (key, _) => key == "bad" ? throw new IOException("unreadable") : Task.FromResult(new Page<string, int>([key.ToUpperInvariant()], 2)),
            (key, cursor, _) => cursor == 2 ? throw new IOException("page gone") : Task.FromResult(new Page<string, int>([key + cursor])),
            e => e.Message);
        Assert.Equal(["A"], resource.Items.Peek());
        var loading = new List<bool>();
        using var watch = new Effect(() => loading.Add(resource.Loading.Value));

        _ = resource.More();
        Assert.Equal(("page gone", true), (resource.Problem.Peek(), resource.HasMore.Peek()));
        _key.Value = "bad";
        Assert.Empty(resource.Items.Peek());
        Assert.Equal(("unreadable", false), (resource.Problem.Peek(), resource.HasMore.Peek()));
        _key.Value = "b";
        Assert.Equal(["B"], resource.Items.Peek());
        Assert.Null(resource.Problem.Peek());
        // Never seen loading.
        Assert.Equal([false], loading);
        Assert.True(resource.Settled.IsCompleted);
        Assert.False(_dispatcher.HasPending);
    }

    [Fact]
    public void A_first_page_that_failed_is_retried_as_a_reload()
    {
        using var resource = Make(e => e is IOException ? $"Couldn't load: {e.Message}" : null);
        _loads[0].Answer.SetException(new IOException("server down"));
        _dispatcher.RunPending();
        Assert.Equal(("Couldn't load: server down", false, false), (resource.Problem.Peek(), resource.Loading.Peek(), resource.HasMore.Peek()));
        Assert.Empty(resource.Items.Peek());
        // Nothing to ask more of.
        _ = resource.More();
        Assert.Single(_loads);

        // Trying again clears the problem; the page comes.
        _ = resource.Retry();
        Assert.Equal(("a", null), (_loads[1].Key, _loads[1].Cursor));
        Assert.Null(resource.Problem.Peek());
        Answer(1, Page(1, "a1"));
        Assert.Equal(["a1"], resource.Items.Peek());

        // Nothing failed since: trying again asks for nothing.
        Assert.True(resource.Retry().IsCompleted);
        Assert.Equal(2, _loads.Count);

        // A reload failing keeps the items it had, and the page after them.
        _ = resource.Reload();
        _loads[2].Answer.SetException(new IOException("gone"));
        _dispatcher.RunPending();
        Assert.Equal(["a1"], resource.Items.Peek());
        Assert.Equal(("Couldn't load: gone", true), (resource.Problem.Peek(), resource.HasMore.Peek()));
        _ = resource.Retry();
        Assert.Equal(("a", null), (_loads[3].Key, _loads[3].Cursor));
    }

    [Fact]
    public void A_further_page_that_failed_keeps_what_is_shown_and_is_retried_from_its_cursor()
    {
        using var resource = Make(e => e is IOException ? e.Message : null);
        Answer(0, Page(1, "a1") with { Total = 3 });
        _ = resource.More();
        _loads[1].Answer.SetException(new IOException("server down"));
        _dispatcher.RunPending();
        Assert.Equal(["a1"], resource.Items.Peek());
        Assert.Equal(("server down", false, true, 3), (resource.Problem.Peek(), resource.Loading.Peek(), resource.HasMore.Peek(), resource.Total.Peek()));

        _ = resource.Retry();
        Assert.Equal(("a", 1), (_loads[2].Key, _loads[2].Cursor));
        Assert.Null(resource.Problem.Peek());
        Answer(2, Page(null, "a2", "a3"));
        Assert.Equal(["a1", "a2", "a3"], resource.Items.Peek());
        Assert.False(resource.HasMore.Peek());
    }

    [Fact]
    public void An_exception_nobody_describes_is_thrown_on_the_dispatcher_where_the_app_fails()
    {
        using var resource = Make(e => e is IOException ? e.Message : null);
        var bug = new InvalidOperationException("a bug");
        _loads[0].Answer.SetException(bug);
        // Posted to apply, which posts the throw.
        _dispatcher.RunPending();
        Assert.False(resource.Loading.Peek());
        Assert.Null(resource.Problem.Peek());
        Assert.Same(bug, Assert.Throws<InvalidOperationException>(() => _dispatcher.RunPending()));

        // Thrown by a further page's load before returning a task: the same, not into the caller asking for more.
        using var sync = new PagedResource<string, string, int>(_dispatcher, () => _key.Value,
            (_, _) => Task.FromResult(new Page<string, int>(["a1"], 1)), (_, _, _) => throw new FormatException("bad"));
        _ = sync.More();
        Assert.Throws<FormatException>(() => _dispatcher.RunPending());
    }

    [Fact]
    public void A_superseded_load_drops_its_cancellation_and_what_is_described_but_not_a_bug()
    {
        using var resource = Make(e => e is IOException ? e.Message : null);
        Answer(0, Page(1, "a1"));
        _ = resource.More();
        _key.Value = "b";
        _key.Value = "c";
        _key.Value = "d";
        _loads[1].Answer.SetCanceled(_loads[1].Token);
        _loads[2].Answer.SetException(new IOException("late"));
        _loads[3].Answer.SetException(new InvalidOperationException("a bug"));
        _dispatcher.RunPending();
        Assert.Null(resource.Problem.Peek());
        Assert.True(resource.Loading.Peek());
        Assert.Throws<InvalidOperationException>(() => _dispatcher.RunPending());
        Assert.False(_dispatcher.HasPending);

        // Cancelled for a reason of its own (a time-out), a load that is current fails like any other.
        _loads[4].Answer.SetCanceled(new CancellationToken(true));
        _dispatcher.RunPending();
        Assert.Throws<TaskCanceledException>(() => _dispatcher.RunPending());
    }

    [Fact]
    public void With_item_keys_an_item_already_shown_is_left_out_of_a_page()
    {
        using var resource = Make(itemKey: item => item.ToUpperInvariant());
        // Within the first page too.
        Answer(0, Page(1, "x", "y", "X") with { Total = 4 });
        Assert.Equal(["x", "y"], resource.Items.Peek());

        // An item that moved down past the end of a page comes again at the top of the next.
        _ = resource.More();
        Answer(1, Page(null, "Y", "z"));
        Assert.Equal(["x", "y", "z"], resource.Items.Peek());
        // The total is the source's, whatever was left out.
        Assert.Equal(4, resource.Total.Peek());

        // A reload starts afresh: what the first page has is shown, whatever was shown before.
        _ = resource.Reload();
        Answer(2, Page(null, "z", "x"));
        Assert.Equal(["z", "x"], resource.Items.Peek());

        // A page all of whose items are shown changes nothing.
        _key.Value = "b";
        Answer(3, Page(1, "x"));
        var changes = 0;
        using var follow = resource.Items.Follow(_ => changes++);
        _ = resource.More();
        Answer(4, Page(null, "X"));
        Assert.Equal(0, changes);
        Assert.Equal(["x"], resource.Items.Peek());
    }

    [Fact]
    public void An_effect_of_the_items_that_asks_for_more_leaves_the_next_page_under_way()
    {
        using var resource = Make();
        // As a list whose end shows asks for the next page once the one before came.
        using var follow = new Effect(() =>
        {
            if (resource.Items.Count < 3 && resource.HasMore.Value && !resource.Loading.Value) _ = resource.More();
        });
        Answer(0, Page(1, "a1"));
        Assert.Equal(("a", 1), (_loads[1].Key, _loads[1].Cursor));
        Answer(1, Page(2, "a2"));
        Answer(2, Page(3, "a3"));
        Assert.Equal(["a1", "a2", "a3"], resource.Items.Peek());
        Assert.Equal(3, _loads.Count);
        Assert.False(resource.Loading.Peek());
    }

    [Fact]
    public void An_effect_of_the_loading_ending_that_changes_the_key_leaves_the_next_load_under_way()
    {
        using var resource = Make(e => e.Message);
        using var follow = new Effect(() =>
        {
            if (!resource.Loading.Value && resource.Problem.Peek() is not null) _key.Value = "b";
        });
        _loads[0].Answer.SetException(new IOException("gone"));
        _dispatcher.RunPending();
        Assert.Equal(2, _loads.Count);
        Assert.True(resource.Loading.Peek());
        Assert.False(resource.Settled.IsCompleted);
    }

    [Fact]
    public void An_effect_of_the_items_that_disposes_it_cancels_the_reload_asked_for()
    {
        var resource = Make();
        _ = resource.Reload();
        using var close = new Effect(() =>
        {
            if (resource.Items.Count == 1) resource.Dispose();
        });
        Answer(0, Page(1, "a1"));
        // The reload began with the page, before the effects ran; disposed, the resource cancelled it.
        Assert.Equal(2, _loads.Count);
        Assert.True(_loads[1].Token.IsCancellationRequested);
        Assert.False(resource.Loading.Peek());
        Assert.True(resource.Settled.IsCompleted);
        Answer(1, Page(null, "a1", "a2"));
        Assert.Equal(["a1"], resource.Items.Peek());
    }

    [Fact]
    public void Disposed_it_cancels_the_load_under_way_and_applies_nothing_after()
    {
        var resource = Make();
        Answer(0, Page(1, "a1"));
        var settled = resource.More();
        resource.Dispose();
        Assert.True(_loads[1].Token.IsCancellationRequested);
        Assert.True(settled.IsCompletedSuccessfully);
        Assert.False(resource.Loading.Peek());

        _loads[1].Answer.SetException(new InvalidOperationException("torn down"));
        _dispatcher.RunPending();
        Assert.False(_dispatcher.HasPending);
        Assert.Equal(["a1"], resource.Items.Peek());

        // The key is no longer watched, and nothing more is asked for.
        Assert.Equal(0, _key.ObserverCount);
        _key.Value = "b";
        Assert.True(resource.Reload().IsCompleted);
        Assert.True(resource.More().IsCompleted);
        Assert.Equal(2, _loads.Count);
    }

    [Fact]
    public void Created_under_an_owner_it_is_disposed_with_it_and_let_go_of_when_disposed_alone()
    {
        var owner = new Owner();
        var resource = owner.Run(() => Make());
        Assert.Equal(1, owner.Owned.Length);
        owner.Dispose();
        Assert.True(_loads[0].Token.IsCancellationRequested);
        Assert.Equal(0, _key.ObserverCount);

        var other = new Owner();
        var alone = other.Run(() => Make());
        alone.Dispose();
        Assert.Equal(0, other.Owned.Length);
        GC.KeepAlive(resource);
    }

    [Fact]
    public void Its_loads_run_detached_from_the_key_and_from_any_owner()
    {
        var other = new Signal<int>(0);
        var made = new List<Effect>();
        var owner = new Owner();
        Task<Page<string, int>> Load(int? cursor)
        {
            made.Add(new Effect(() => _ = other.Value));
            return Task.FromResult(cursor is null ? new Page<string, int>([$"{other.Value}"], 1) : new Page<string, int>([$"{other.Value}+"]));
        }
        using var resource = owner.Run(() => new PagedResource<string, string, int>(_dispatcher, () => _key.Value,
            (_, _) => Load(null), (_, cursor, _) => Load(cursor)));
        // Asked for in an effect, the next page's load is no part of it either.
        using var more = new Effect(() =>
        {
            if (resource.HasMore.Value) _ = resource.More();
        });
        Assert.Equal(["0", "0+"], resource.Items.Peek());
        // What the loads read doesn't start another load; what they created isn't the owner's.
        other.Value = 1;
        Assert.Equal(2, made.Count);
        owner.Dispose();
        Assert.All(made, effect => Assert.False(effect.IsDisposed));
        made.ForEach(effect => effect.Dispose());
    }

    [Fact]
    public void An_answer_from_another_thread_is_applied_on_the_dispatchers()
    {
        using var resource = new PagedResource<string, string, int>(_dispatcher, () => _key.Value,
            (key, token) => Task.Run(() => new Page<string, int>([key.ToUpperInvariant()], 1), token),
            (key, _, token) => Task.Run(() => new Page<string, int>([key]), token));
        Assert.True(resource.Loading.Peek());
        Assert.True(SpinWait.SpinUntil(() => _dispatcher.HasPending, TimeSpan.FromSeconds(10)));
        Assert.Empty(resource.Items.Peek());
        _dispatcher.RunPending();
        Assert.Equal(["A"], resource.Items.Peek());

        _ = resource.More();
        Assert.True(SpinWait.SpinUntil(() => _dispatcher.HasPending, TimeSpan.FromSeconds(10)));
        _dispatcher.RunPending();
        Assert.Equal(["A", "a"], resource.Items.Peek());
    }

    [Fact]
    public void A_page_says_whether_there_is_a_next_by_how_it_was_made_not_by_its_cursor()
    {
        var last = new Page<string, int>(["x"]);
        var next = new Page<string, int>(["x"], 0);
        Assert.Equal((false, true, 0), (last.HasNext, next.HasNext, next.Next));
        Assert.Empty(default(Page<string, int>).Items);
        Assert.False(default(Page<string, int>).HasNext);
        Assert.Throws<ArgumentNullException>(() => new Page<string, Uri>(["x"], null!));
    }
}
