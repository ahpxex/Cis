using Cis.Reactive;
using Cis.Threading;

namespace Cis.Core.Tests;

/// <summary>
/// A value loaded for a key the signals give: the value of the latest key only, whatever order answers come in;
/// reloads that join the load under way; failures told or thrown where the app fails; nothing applied once disposed.
/// </summary>
public sealed class ResourceTests
{
    private readonly Dispatcher _dispatcher = new(() => { });
    private readonly Signal<string> _key = new("a");
    // The loads begun, in order: the key, the token given, and the answer the test gives.
    private readonly List<(string Key, CancellationToken Token, TaskCompletionSource<string> Answer)> _loads = new();

    private Resource<string, string> Make(Func<Exception, string?>? describe = null) =>
        new(_dispatcher, () => _key.Value, (key, token) =>
        {
            // Continuations run as the test answers, so the outcome is posted by the time the answer is given.
            var answer = new TaskCompletionSource<string>();
            _loads.Add((key, token, answer));
            return answer.Task;
        }, "none", describe);

    [Fact]
    public void A_key_loads_at_once_and_its_value_comes_in_posted_work()
    {
        using var resource = Make();
        var load = Assert.Single(_loads);
        Assert.Equal("a", load.Key);
        Assert.True(resource.Loading.Peek());
        Assert.False(resource.Settled.IsCompleted);
        Assert.Equal(("none", "none"), (resource.Current.Peek(), resource.Latest.Peek()));

        load.Answer.SetResult("A");
        Assert.Equal("none", resource.Current.Peek());
        _dispatcher.RunPending();
        Assert.Equal(("A", "A"), (resource.Current.Peek(), resource.Latest.Peek()));
        Assert.False(resource.Loading.Peek());
        Assert.True(resource.Settled.IsCompletedSuccessfully);
    }

    [Fact]
    public void A_new_key_cancels_the_load_under_way_and_only_its_own_value_is_shown()
    {
        using var resource = Make();
        _loads[0].Answer.SetResult("A");
        _dispatcher.RunPending();

        _key.Value = "b";
        // Loading the new key from the write on; the value shown for the old key stays the latest.
        Assert.Equal(("b", true), (_loads[1].Key, resource.Loading.Peek()));
        Assert.Equal(("none", "A"), (resource.Current.Peek(), resource.Latest.Peek()));

        _key.Value = "c";
        Assert.True(_loads[1].Token.IsCancellationRequested);
        Assert.False(_loads[2].Token.IsCancellationRequested);

        // The answers come in the other order: the superseded one, coming last, is dropped.
        _loads[2].Answer.SetResult("C");
        _dispatcher.RunPending();
        _loads[1].Answer.SetResult("B");
        _dispatcher.RunPending();
        Assert.Equal(("C", "C", false), (resource.Current.Peek(), resource.Latest.Peek(), resource.Loading.Peek()));
        Assert.Equal(3, _loads.Count);
    }

    [Fact]
    public void A_superseded_answer_coming_first_neither_shows_nor_ends_the_loading()
    {
        using var resource = Make();
        _key.Value = "b";
        _loads[0].Answer.SetResult("A");
        _dispatcher.RunPending();
        Assert.Equal(("none", true), (resource.Latest.Peek(), resource.Loading.Peek()));
        Assert.False(resource.Settled.IsCompleted);

        _loads[1].Answer.SetResult("B");
        _dispatcher.RunPending();
        Assert.Equal(("B", false), (resource.Current.Peek(), resource.Loading.Peek()));
    }

    [Fact]
    public void The_key_giving_the_same_key_again_loads_nothing()
    {
        var shout = new Signal<bool>(false);
        _key.Value = "a";
        using var resource = new Resource<string, string>(_dispatcher, () => shout.Value ? "a" : _key.Value,
            (key, _) => Task.FromResult(key.ToUpperInvariant()), "none");
        Assert.Equal("A", resource.Current.Peek());
        var loads = 0;
        using var count = new Effect(() =>
        {
            _ = resource.Current.Value;
            loads++;
        });
        shout.Value = true;
        Assert.Equal(1, loads);
    }

    [Fact]
    public void Reloads_asked_during_a_load_run_one_more_load_after_it()
    {
        using var resource = Make();
        var settled = resource.Reload();
        Assert.Same(settled, resource.Reload());
        Assert.Single(_loads);
        Assert.False(_loads[0].Token.IsCancellationRequested);

        _loads[0].Answer.SetResult("A1");
        _dispatcher.RunPending();
        // The first answer shows; the data may have changed since it was asked for, so it is asked for again.
        Assert.Equal(("A1", true), (resource.Current.Peek(), resource.Loading.Peek()));
        Assert.Equal(("a", 2), (_loads[1].Key, _loads.Count));
        Assert.False(settled.IsCompleted);

        _loads[1].Answer.SetResult("A2");
        _dispatcher.RunPending();
        Assert.Equal(("A2", false), (resource.Current.Peek(), resource.Loading.Peek()));
        Assert.True(settled.IsCompletedSuccessfully);
        Assert.Equal(2, _loads.Count);

        // A reload when nothing loads starts one at once, keeping the value until the next comes.
        _ = resource.Reload();
        Assert.Equal(("A2", true, 3), (resource.Current.Peek(), resource.Loading.Peek(), _loads.Count));
    }

    [Fact]
    public void A_reload_in_the_batch_that_changes_the_key_loads_the_new_key_once()
    {
        using var resource = Make();
        _loads[0].Answer.SetResult("A");
        _dispatcher.RunPending();

        Reactive.Reactive.Batch(() =>
        {
            _key.Value = "b";
            _ = resource.Reload();
        });
        Assert.Equal(2, _loads.Count);
        Assert.Equal("b", _loads[1].Key);

        // In a batch that leaves the key as it was, a reload loads it again.
        Reactive.Reactive.Batch(() =>
        {
            _key.Value = "x";
            _key.Value = "b";
            _ = resource.Reload();
        });
        _loads[1].Answer.SetResult("B1");
        _dispatcher.RunPending();
        Assert.Equal(("b", 3), (_loads[2].Key, _loads.Count));
    }

    [Fact]
    public void Unstarted_it_is_still_until_given_its_thread()
    {
        using var resource = Resource<string, string>.Unstarted(() => _key.Value, (key, _) => Task.FromResult(key.ToUpperInvariant()), "none");
        Assert.Equal(("none", false), (resource.Current.Peek(), resource.Loading.Peek()));
        Assert.True(resource.Reload().IsCompleted);
        _key.Value = "b";
        Assert.Equal("none", resource.Current.Peek());

        resource.Start(_dispatcher);
        Assert.Equal("B", resource.Current.Peek());
        Assert.Throws<InvalidOperationException>(() => resource.Start(_dispatcher));

        // Disposed before it starts, it never does.
        var gone = Resource<string, string>.Unstarted(() => _key.Value, (_, _) => throw new InvalidOperationException("never"), "none");
        gone.Dispose();
        gone.Start(_dispatcher);
        // Only the resource started watches the key.
        Assert.Equal(1, _key.ObserverCount);
        Assert.False(_dispatcher.HasPending);
    }

    [Fact]
    public void A_new_key_takes_the_place_of_a_reload_asked_for()
    {
        using var resource = Make();
        _ = resource.Reload();
        _key.Value = "b";
        _loads[1].Answer.SetResult("B");
        _dispatcher.RunPending();
        Assert.Equal(("B", false, 2), (resource.Current.Peek(), resource.Loading.Peek(), _loads.Count));
    }

    [Fact]
    public void Loads_done_before_they_return_are_applied_then_and_there()
    {
        using var resource = new Resource<string, string>(_dispatcher, () => _key.Value, (key, _) =>
            key == "bad" ? throw new IOException("unreadable") : Task.FromResult(key.ToUpperInvariant()), "none", e => e.Message);
        Assert.Equal("A", resource.Current.Peek());
        var loading = new List<bool>();
        using var watch = new Effect(() => loading.Add(resource.Loading.Value));

        _key.Value = "bad";
        Assert.Equal(("none", "A", "unreadable"), (resource.Current.Peek(), resource.Latest.Peek(), resource.Problem.Peek()));
        _key.Value = "b";
        Assert.Equal(("B", null), (resource.Current.Peek(), resource.Problem.Peek()));
        // Never seen loading.
        Assert.Equal([false], loading);
        Assert.True(resource.Settled.IsCompleted);
        Assert.False(_dispatcher.HasPending);
    }

    [Fact]
    public void A_failure_described_is_the_problem_until_a_load_succeeds()
    {
        using var resource = Make(e => e is IOException ? $"Couldn't load: {e.Message}" : null);
        _loads[0].Answer.SetException(new IOException("server down"));
        _dispatcher.RunPending();
        Assert.Equal(("none", "Couldn't load: server down", false), (resource.Current.Peek(), resource.Problem.Peek(), resource.Loading.Peek()));

        // Loading again clears it; the value comes.
        _ = resource.Reload();
        Assert.Null(resource.Problem.Peek());
        _loads[1].Answer.SetResult("A");
        _dispatcher.RunPending();
        Assert.Equal(("A", null), (resource.Current.Peek(), resource.Problem.Peek()));

        // A reload failing keeps the value it had.
        _ = resource.Reload();
        _loads[2].Answer.SetException(new IOException("gone"));
        _dispatcher.RunPending();
        Assert.Equal(("A", "Couldn't load: gone"), (resource.Current.Peek(), resource.Problem.Peek()));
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

        // Thrown by the load before returning a task: the same, not into the write that changed the key.
        using var sync = new Resource<string, string>(_dispatcher, () => _key.Value, (_, _) => throw new FormatException("bad"), "none");
        Assert.Throws<FormatException>(() => _dispatcher.RunPending());
    }

    [Fact]
    public void A_superseded_load_drops_its_cancellation_and_what_is_described_but_not_a_bug()
    {
        using var resource = Make(e => e is IOException ? e.Message : null);
        _key.Value = "b";
        _key.Value = "c";
        _key.Value = "d";
        _loads[0].Answer.SetCanceled(_loads[0].Token);
        _loads[1].Answer.SetException(new IOException("late"));
        _loads[2].Answer.SetException(new InvalidOperationException("a bug"));
        _dispatcher.RunPending();
        Assert.Null(resource.Problem.Peek());
        Assert.True(resource.Loading.Peek());
        Assert.Throws<InvalidOperationException>(() => _dispatcher.RunPending());
        Assert.False(_dispatcher.HasPending);

        // Cancelled for a reason of its own (a time-out), a load that is current fails like any other.
        _loads[3].Answer.SetCanceled(new CancellationToken(true));
        _dispatcher.RunPending();
        Assert.Throws<TaskCanceledException>(() => _dispatcher.RunPending());
    }

    [Fact]
    public void An_effect_of_the_value_that_changes_the_key_leaves_the_next_load_under_way()
    {
        using var resource = Make();
        // Shown "A", the app moves on to the next key, as a list that selects the item after the one loaded.
        using var follow = new Effect(() =>
        {
            if (resource.Current.Value == "A") _key.Value = "b";
        });
        _loads[0].Answer.SetResult("A");
        _dispatcher.RunPending();
        Assert.Equal(("b", 2), (_loads[1].Key, _loads.Count));
        Assert.True(resource.Loading.Peek());
        Assert.False(resource.Settled.IsCompleted);

        // That load is the one a newer key cancels.
        _key.Value = "c";
        Assert.True(_loads[1].Token.IsCancellationRequested);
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
    public void An_effect_of_the_value_that_disposes_it_cancels_the_reload_asked_for()
    {
        var resource = Make();
        _ = resource.Reload();
        using var close = new Effect(() =>
        {
            if (resource.Current.Value == "A") resource.Dispose();
        });
        _loads[0].Answer.SetResult("A");
        _dispatcher.RunPending();
        // The reload began with the value, before the effects ran; disposed, the resource cancelled it.
        Assert.Equal(2, _loads.Count);
        Assert.True(_loads[1].Token.IsCancellationRequested);
        Assert.False(resource.Loading.Peek());
        Assert.True(resource.Settled.IsCompleted);
        _loads[1].Answer.SetResult("A2");
        _dispatcher.RunPending();
        Assert.Equal("A", resource.Current.Peek());
    }

    [Fact]
    public void Disposed_it_cancels_the_load_under_way_and_applies_nothing_after()
    {
        var resource = Make();
        var settled = resource.Settled;
        resource.Dispose();
        Assert.True(_loads[0].Token.IsCancellationRequested);
        Assert.True(settled.IsCompletedSuccessfully);
        Assert.False(resource.Loading.Peek());

        _loads[0].Answer.SetException(new InvalidOperationException("torn down"));
        _dispatcher.RunPending();
        Assert.False(_dispatcher.HasPending);
        Assert.Equal("none", resource.Latest.Peek());

        // The key is no longer watched.
        Assert.Equal(0, _key.ObserverCount);
        _key.Value = "b";
        Assert.Single(_loads);
        Assert.True(resource.Reload().IsCompleted);
        Assert.Single(_loads);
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
    public void The_load_runs_detached_from_the_key_and_from_any_owner()
    {
        var other = new Signal<int>(0);
        Effect? made = null;
        var owner = new Owner();
        using var resource = owner.Run(() => new Resource<string, int>(_dispatcher, () => _key.Value, (_, _) =>
        {
            made = new Effect(() => _ = other.Value);
            return Task.FromResult(other.Peek() + other.Value);
        }, 0));
        var first = made!;
        // What the load read doesn't start another load; what it created isn't the owner's.
        other.Value = 1;
        Assert.Same(first, made);
        owner.Dispose();
        Assert.False(first.IsDisposed);
        first.Dispose();
    }

    [Fact]
    public void An_answer_from_another_thread_is_applied_on_the_dispatchers()
    {
        using var resource = new Resource<string, string>(_dispatcher, () => _key.Value,
            (key, token) => Task.Run(() => key.ToUpperInvariant(), token), "none");
        Assert.True(resource.Loading.Peek());
        Assert.True(SpinWait.SpinUntil(() => _dispatcher.HasPending, TimeSpan.FromSeconds(10)));
        Assert.Equal("none", resource.Current.Peek());
        _dispatcher.RunPending();
        Assert.Equal("A", resource.Current.Peek());
    }
}
