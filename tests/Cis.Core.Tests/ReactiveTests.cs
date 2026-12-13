using System.Buffers;
using Cis.Reactive;
using Cis.Testing;

namespace Cis.Core.Tests;

public class ReactiveTests
{
    [Fact]
    public void Effect_runs_immediately_and_on_change()
    {
        var s = new Signal<int>(1);
        var seen = new List<int>();
        using var e = new Effect(() => seen.Add(s.Value));
        s.Value = 2;
        s.Value = 2; // unchanged: no re-run
        s.Value = 3;
        Assert.Equal([1, 2, 3], seen);
    }

    [Fact]
    public void Computations_count_their_runs_and_sources_and_owners_list_what_they_own()
    {
        var a = new Signal<int>(1);
        var b = new Signal<int>(2);
        using var owner = new Owner();
        Effect effect;
        using (owner.Enter()) effect = new Effect(() => _ = a.Value + b.Value, "a plus b");
        Assert.Equal(1, effect.Runs);
        Assert.Equal(2, effect.SourceCount);
        Assert.Equal("a plus b", effect.Label);
        a.Value = 5;
        b.Value = 6;
        Assert.Equal(3, effect.Runs);
        Assert.Same(effect, Assert.Single(owner.Owned.ToArray()));

        var sum = new Computed<int>(() => a.Value * 2);
        Assert.Equal(0, sum.Runs);
        _ = sum.Value;
        _ = sum.Value;
        Assert.Equal(1, sum.Runs);
        Assert.Null(sum.Label);
        effect.Dispose();
        Assert.True(owner.Owned.IsEmpty);
    }

    [Fact]
    public void Computed_is_lazy_and_cached()
    {
        var s = new Signal<int>(2);
        var runs = 0;
        var c = new Computed<int>(() => { runs++; return s.Value * 10; });
        Assert.Equal(0, runs);
        Assert.Equal(20, c.Value);
        Assert.Equal(20, c.Value);
        Assert.Equal(1, runs);
        s.Value = 3;
        Assert.Equal(1, runs);
        Assert.Equal(30, c.Value);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Diamond_dependency_runs_effect_once_per_change()
    {
        var a = new Signal<int>(1);
        var b = new Computed<int>(() => a.Value + 1);
        var c = new Computed<int>(() => a.Value * 2);
        var seen = new List<string>();
        using var e = new Effect(() => seen.Add($"{b.Value},{c.Value}"));
        a.Value = 5;
        Assert.Equal(["2,2", "6,10"], seen);
    }

    [Fact]
    public void Unchanged_computed_result_does_not_rerun_downstream()
    {
        var s = new Signal<int>(1);
        var parity = new Computed<bool>(() => s.Value % 2 == 0);
        var runs = 0;
        using var e = new Effect(() => { _ = parity.Value; runs++; });
        s.Value = 3; // parity still false
        Assert.Equal(1, runs);
        s.Value = 4;
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Dynamic_dependencies_are_rewired()
    {
        var useA = new Signal<bool>(true);
        var a = new Signal<string>("a");
        var b = new Signal<string>("b");
        var seen = new List<string>();
        using var e = new Effect(() => seen.Add(useA.Value ? a.Value : b.Value));
        b.Value = "b2"; // not a dependency yet
        useA.Value = false;
        a.Value = "a2"; // no longer a dependency
        b.Value = "b3";
        Assert.Equal(["a", "b2", "b3"], seen);
    }

    [Fact]
    public void Batch_defers_effects_until_the_end()
    {
        var x = new Signal<int>(0);
        var y = new Signal<int>(0);
        var seen = new List<int>();
        using var e = new Effect(() => seen.Add(x.Value + y.Value));
        Reactive.Reactive.Batch(() =>
        {
            x.Value = 1;
            y.Value = 2;
        });
        Assert.Equal([0, 3], seen);
    }

    [Fact]
    public void Batch_with_state_defers_effects_and_allocates_nothing()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var runs = 0;
        using var e = new Effect(() =>
        {
            _ = a.Value + b.Value;
            runs++;
        });
        var signals = (a, b);
        void Write() => Reactive.Reactive.Batch(signals, static s =>
        {
            s.a.Value++;
            s.b.Value++;
        });
        Write();
        Assert.Equal(2, runs);
        Assert.Equal(0, Allocations.Measure(Write));
    }

    [Fact]
    public void Untracked_reads_do_not_subscribe()
    {
        var tracked = new Signal<int>(0);
        var untracked = new Signal<int>(0);
        var runs = 0;
        using var e = new Effect(() =>
        {
            _ = tracked.Value;
            _ = Reactive.Reactive.Untracked(() => untracked.Value);
            runs++;
        });
        untracked.Value = 1;
        Assert.Equal(1, runs);
        tracked.Value = 1;
        Assert.Equal(2, runs);
    }

    /// <summary>
    /// What runs detached inside an effect is the app's, as an event handler's code is: its reads don't subscribe the
    /// effect, and what it creates isn't the effect's to dispose when it runs again.
    /// </summary>
    [Fact]
    public void Detached_code_reads_nothing_for_the_effect_and_creates_nothing_it_owns()
    {
        var tracked = new Signal<int>(0);
        var read = new Signal<int>(0);
        var made = new List<Effect>();
        var runs = 0;
        using var e = new Effect(() =>
        {
            _ = tracked.Value;
            runs++;
            Reactive.Reactive.Detached((read, made), static state =>
            {
                _ = state.read.Value;
                state.made.Add(new Effect(() => { }));
            });
        });
        read.Value = 1;
        Assert.Equal(1, runs);
        tracked.Value = 1;
        Assert.Equal(2, runs);
        Assert.Equal(2, made.Count);
        Assert.False(made[0].IsDisposed);
        // Outside any effect, as from a handler.
        Assert.Null(Owner.Current);
        foreach (var effect in made) effect.Dispose();
    }

    /// <summary>
    /// Writes made detached inside an effect set off what they set off once the effect has run, never in the middle of
    /// it: an effect whose detached code writes its own source (a control's binding writing back what the control
    /// holds) runs again once, afterwards.
    /// </summary>
    [Fact]
    public void Detached_writes_run_effects_after_the_running_one_never_inside_it()
    {
        var level = new Signal<int>(5);
        var depth = 0;
        var deepest = 0;
        var runs = 0;
        var seen = new List<int>();
        using var e = new Effect(() =>
        {
            depth++;
            deepest = Math.Max(deepest, depth);
            runs++;
            var value = level.Value;
            seen.Add(value);
            // Keeps it within 0 to 10, as a slider does, and writes back what it holds.
            Reactive.Reactive.Detached((level, value), static state => state.level.Value = Math.Clamp(state.value, 0, 10));
            depth--;
        });
        Assert.Equal(1, runs);
        level.Value = 40;
        Assert.Equal([5, 40, 10], seen);
        Assert.Equal(1, deepest);

        // Outside any computation, what its writes set off runs as it returns.
        var observed = new List<int>();
        using var watcher = new Effect(() => observed.Add(level.Value));
        Reactive.Reactive.Detached(level, static l =>
        {
            l.Value = 1;
            l.Value = 2;
        });
        Assert.Equal([10, 2], observed);
    }

    [Fact]
    public void Running_detached_with_state_allocates_nothing()
    {
        var level = new Signal<int>(0);
        using var e = new Effect(() => Reactive.Reactive.Detached((level.Value, 1), static state => _ = state.Item1 + state.Item2));
        void Write() => level.Value++;
        Write();
        Assert.Equal(0, Allocations.Measure(Write));
    }

    /// <summary>
    /// An owner disposed on its own (an element the app disposes while its parent lives) is let go of by the owner it
    /// belongs to, as a computation is, so that one doesn't keep it alive; disposing that one afterwards is fine.
    /// </summary>
    [Fact]
    public void An_owner_disposed_on_its_own_is_let_go_of_by_its_parent()
    {
        var parent = new Owner();
        var weak = DisposeChildOf(parent);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.TryGetTarget(out _));
        var kept = new Owner(parent);
        parent.Dispose();
        Assert.True(kept.IsDisposed);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<Owner> DisposeChildOf(Owner parent)
    {
        var child = new Owner(parent);
        child.Dispose();
        return new WeakReference<Owner>(child);
    }

    [Fact]
    public void Cleanup_runs_before_rerun_and_on_dispose()
    {
        var s = new Signal<int>(0);
        var log = new List<string>();
        var e = new Effect(() =>
        {
            var v = s.Value;
            log.Add($"run {v}");
            Reactive.Reactive.OnCleanup(() => log.Add($"cleanup {v}"));
        });
        s.Value = 1;
        e.Dispose();
        s.Value = 2;
        Assert.Equal(["run 0", "cleanup 0", "run 1", "cleanup 1"], log);
    }

    [Fact]
    public void Disposing_owner_disposes_its_computations()
    {
        var s = new Signal<int>(0);
        var runs = 0;
        var owner = new Owner();
        owner.Run(() => _ = new Effect(() => { _ = s.Value; runs++; }));
        s.Value = 1;
        owner.Dispose();
        s.Value = 2;
        Assert.Equal(2, runs);
        Assert.Equal(0, s.ObserverCount);
    }

    [Fact]
    public void Nested_effects_are_disposed_when_parent_reruns()
    {
        var outer = new Signal<int>(0);
        var inner = new Signal<int>(0);
        var innerRuns = 0;
        using var e = new Effect(() =>
        {
            _ = outer.Value;
            _ = new Effect(() => { _ = inner.Value; innerRuns++; });
        });
        outer.Value = 1; // old inner effect disposed, new one created
        innerRuns = 0;
        inner.Value = 1;
        Assert.Equal(1, innerRuns); // only the live inner effect re-runs
    }

    [Fact]
    public void Effect_writing_its_own_dependency_settles()
    {
        var s = new Signal<int>(0);
        using var e = new Effect(() =>
        {
            if (s.Value < 5) s.Value++;
        });
        Assert.Equal(5, s.Peek());
    }

    [Fact]
    public void Infinite_effect_loop_is_detected()
    {
        var s = new Signal<int>(0);
        Assert.Throws<InvalidOperationException>(() =>
        {
            using var e = new Effect(() => ++s.Value);
        });
    }

    [Fact]
    public void An_effect_disposed_by_another_in_the_same_flush_does_not_run()
    {
        var s = new Signal<int>(0);
        var secondRuns = 0;
        Effect? second = null;
        using var first = new Effect(() =>
        {
            if (s.Value == 1) second!.Dispose();
        });
        second = new Effect(() =>
        {
            _ = s.Value;
            secondRuns++;
        });
        s.Value = 1;
        Assert.Equal(1, secondRuns);
        Assert.True(second.IsDisposed);
        s.Value = 2;
        Assert.Equal(1, secondRuns);
    }

    [Fact]
    public void An_effect_disposed_while_checking_its_sources_stops_checking_and_does_not_run()
    {
        var s = new Signal<int>(0);
        Effect? effect = null;
        var runs = 0;
        // Bringing the first computed up to date disposes the effect that is checking it, before the second is read.
        using var first = new Computed<int>(() =>
        {
            if (s.Value == 1) effect!.Dispose();
            return s.Value;
        });
        var secondEvaluations = 0;
        using var second = new Computed<int>(() =>
        {
            secondEvaluations++;
            return s.Value * 2;
        });
        effect = new Effect(() =>
        {
            _ = first.Value + second.Value;
            runs++;
        });
        s.Value = 1;
        Assert.Equal(1, runs);
        Assert.True(effect.IsDisposed);
        Assert.Equal(1, secondEvaluations);
    }

    [Fact]
    public void Writes_during_evaluation_and_nested_notification_settle_every_chain()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        using var doubled = new Computed<int>(() => a.Value * 2);
        using var quadrupled = new Computed<int>(() => doubled.Value * 2);
        // A computed that writes another signal while it evaluates, which notifies a second chain mid-pull.
        using var mirrored = new Computed<int>(() =>
        {
            var value = quadrupled.Value;
            b.Value = value + 1;
            return value;
        });
        using var fromB = new Computed<int>(() => b.Value * 10);
        var seen = new List<(int, int)>();
        using var effect = new Effect(() => seen.Add((mirrored.Value, fromB.Value)));
        using var writer = new Effect(() =>
        {
            // An effect writing during a flush notifies the chains again before the flush ends.
            if (a.Value == 1) a.Value = 2;
        });
        a.Value = 1;
        Assert.Equal((8, 90), seen[^1]);
        Assert.Equal((8, 9), (mirrored.Peek(), b.Peek()));
    }

    [Fact]
    public void An_effect_disposed_in_its_own_run_is_left_observing_nothing()
    {
        var before = new Signal<int>(0);
        var after = new Signal<int>(0);
        Effect? effect = null;
        effect = new Effect(() =>
        {
            _ = before.Value;
            if (before.Value == 1) effect!.Dispose();
            _ = after.Value;
        });
        before.Value = 1;
        Assert.True(effect.IsDisposed);
        Assert.Equal((0, 0), (before.ObserverCount, after.ObserverCount));
    }

    [Fact]
    public void Running_again_allocates_nothing()
    {
        // A signal driving computeds and effects, one of them registering a cleanup each run: a scroll offset or an
        // animated value bound to elements changes like this every frame.
        var offset = new Signal<int>(0);
        var other = new Signal<int>(0);
        using var doubled = new Computed<int>(() => offset.Value * 2);
        using var sum = new Computed<int>(() => doubled.Value + other.Value);
        var total = 0;
        using var effect = new Effect(() => total += sum.Value);
        var cleanups = 0;
        Action cleanup = () => cleanups++;
        var runs = 0;
        using var withCleanup = new Effect(() =>
        {
            _ = doubled.Value;
            Reactive.Reactive.OnCleanup(cleanup);
            runs++;
        });
        void Frames()
        {
            for (var frame = 0; frame < 20; frame++)
            {
                offset.Value++;
                Reactive.Reactive.Batch(() => other.Value++);
            }
        }

        Frames();
        // Nothing depends on the shared array pool, which a full collection under memory pressure empties: before each
        // attempt, take every small array it holds for the graph's nodes, as such a collection would drop them.
        var taken = new List<Computation[]>();
        void EmptyPool()
        {
            for (var i = 0; i <= Environment.ProcessorCount * 32; i++) taken.Add(ArrayPool<Computation>.Shared.Rent(16));
        }
        Assert.Equal(0, Allocations.Measure(Frames, EmptyPool));
        taken.ForEach(array => ArrayPool<Computation>.Shared.Return(array));
        Assert.Equal(runs - 1, cleanups);
        Assert.Equal(sum.Peek(), (2 * offset.Peek()) + other.Peek());
    }

    [Fact]
    public void A_reaction_calls_back_once_when_what_its_last_run_read_changes()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var calls = 0;
        using var reaction = new Reaction(() => calls++);
        Assert.True(reaction.IsInvalidated);
        reaction.Run(() => _ = a.Value);
        Assert.False(reaction.IsInvalidated);
        b.Value = 1;
        Assert.Equal(0, calls);
        a.Value = 1;
        a.Value = 2;
        Assert.Equal(1, calls);
        Assert.True(reaction.IsInvalidated);
        // A run tracks what it reads in place of what the last one read.
        reaction.Run(() => _ = b.Value);
        a.Value = 3;
        Assert.Equal(1, calls);
        b.Value = 2;
        Assert.Equal(2, calls);
        reaction.Dispose();
        reaction.Dispose();
        b.Value = 3;
        Assert.Equal(2, calls);
        Assert.Throws<ObjectDisposedException>(() => reaction.Run(() => { }));
    }

    [Fact]
    public void A_run_alongside_adds_its_reads_to_the_earlier_runs_until_the_reaction_is_invalidated()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var c = new Signal<int>(0);
        var calls = 0;
        using var reaction = new Reaction(() => calls++);
        // Not run yet: as Run.
        reaction.RunAlongside(() => _ = a.Value);
        reaction.RunAlongside(() =>
        {
            _ = b.Value;
            _ = a.Value;
        });
        reaction.RunAlongside(() => _ = c.Value);
        // Every run's reads count, each once.
        b.Value = 1;
        Assert.Equal(1, calls);
        reaction.RunAlongside(() => _ = c.Value);
        // Invalidated: the run starts the reads afresh.
        a.Value = 1;
        b.Value = 2;
        Assert.Equal(1, calls);
        c.Value = 1;
        Assert.Equal(2, calls);

        // A plain run lets go of what the earlier ones read.
        reaction.Run(() => _ = a.Value);
        reaction.RunAlongside(() => _ = b.Value);
        reaction.Run(() => _ = c.Value);
        a.Value = 2;
        b.Value = 3;
        Assert.Equal(2, calls);
        c.Value = 2;
        Assert.Equal(3, calls);
    }

    [Fact]
    public void A_run_alongside_with_many_reads_keeps_each_once()
    {
        var signals = Enumerable.Range(0, 100).Select(i => new Signal<int>(i)).ToArray();
        var calls = 0;
        using var reaction = new Reaction(() => calls++);
        reaction.Run(() =>
        {
            for (var i = 0; i < 60; i++) _ = signals[i].Value;
        });
        // Out of step from the start, over the earlier reads and past them.
        reaction.RunAlongside(() =>
        {
            for (var i = 99; i >= 30; i--) _ = signals[i].Value;
        });
        Assert.Equal(100, reaction.SourceCount);
        signals[0].Value = -1;
        Assert.Equal(1, calls);
        reaction.Run(() => _ = signals[99].Value);
        Assert.Equal(1, reaction.SourceCount);
        signals[0].Value = -2;
        signals[50].Value = -2;
        Assert.Equal(1, calls);
    }

    [Fact]
    public void What_a_reaction_creates_outlives_its_next_run_and_its_cleanups_do_not()
    {
        var s = new Signal<int>(0);
        var seen = new List<int>();
        var cleanups = 0;
        using var owner = new Owner();
        using var reaction = new Reaction(() => { });
        Effect? created = null;
        using (owner.Enter())
        {
            reaction.Run(() =>
            {
                _ = s.Value;
                created = new Effect(() => seen.Add(s.Value));
                Reactive.Reactive.OnCleanup(() => cleanups++);
            });
            reaction.Run(() => _ = s.Value);
        }
        Assert.Equal(1, cleanups);
        s.Value = 1;
        Assert.Equal([0, 1], seen);
        Assert.False(created!.IsDisposed);
        owner.Dispose();
        Assert.True(created.IsDisposed);
    }

    [Fact]
    public void Running_a_reaction_again_allocates_nothing()
    {
        var s = new Signal<int>(0);
        var calls = 0;
        using var reaction = new Reaction(() => calls++);
        var sum = 0;
        Action read = () => sum += s.Value;
        void Frames()
        {
            for (var i = 0; i < 20; i++)
            {
                s.Value++;
                reaction.Run(read);
            }
        }

        reaction.Run(read);
        Frames();
        Assert.Equal(0, Allocations.Measure(Frames));
        Assert.True(calls >= 20);
    }

    [Fact]
    public void Access_from_another_thread_is_rejected()
    {
        var s = new Signal<int>(0);
        // A thread of its own: a thread pool task may run on the very thread this test was running on.
        Exception? ex = null;
        var other = new Thread(() => ex = Record.Exception(() => s.Value = 1));
        other.Start();
        other.Join();
        Assert.IsType<InvalidOperationException>(ex);
    }
}
