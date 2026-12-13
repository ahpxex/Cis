using Cis.Reactive;
using Cis.Testing;

namespace Cis.Core.Tests;

/// <summary>
/// How a computation records what it reads (matched by position against the last run, the rest collected and checked
/// for repeats), how a computed nobody watches lets go of its sources and still sees changes, and how an owner lets go
/// of a child disposed on its own.
/// </summary>
public class ReactiveTrackingTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(40)] // past the reads looked through one by one: repeats are found in a set
    public void Reads_in_another_order_with_repeats_and_dropped_sources_rewire_exactly(int count)
    {
        var signals = Enumerable.Range(0, count).Select(i => new Signal<int>(i)).ToArray();
        // Which signals the effect reads, in order, repeats included: changed between runs.
        var order = new Signal<int[]>(Enumerable.Range(0, count).ToArray());
        var runs = 0;
        using var effect = new Effect(() =>
        {
            runs++;
            foreach (var i in order.Value) _ = signals[i].Value;
        });
        var random = new Random(count);
        for (var round = 0; round < 200; round++)
        {
            // Some of the signals, shuffled, some read twice or three times.
            var picked = signals.Select((_, i) => i).Where(_ => random.Next(3) > 0).ToList();
            var reads = picked.Concat(picked.Where(_ => random.Next(4) == 0)).Concat(picked.Where(_ => random.Next(8) == 0)).OrderBy(_ => random.Next()).ToArray();
            order.Value = reads;
            var read = reads.ToHashSet();
            // Subscribed to exactly what the last run read, once each.
            for (var i = 0; i < count; i++) Assert.Equal(read.Contains(i) ? 1 : 0, signals[i].ObserverCount);
            Assert.Equal(read.Count + 1, effect.SourceCount);
            // A change to each of them runs it again; to the others, not.
            var target = random.Next(count);
            var before = runs;
            signals[target].Value += 1000;
            Assert.Equal(before + (read.Contains(target) ? 1 : 0), runs);
        }
    }

    [Fact]
    public void A_write_to_a_source_later_in_the_same_run_runs_the_effect_again()
    {
        var a = new Signal<int>(0);
        var b = new Signal<int>(0);
        var seen = new List<(int, int)>();
        using var effect = new Effect(() =>
        {
            // Out of step with the first run from the start: b is read first only after the first run.
            var first = seen.Count == 0 ? a.Value : b.Value;
            var second = seen.Count == 0 ? b.Value : a.Value;
            seen.Add((first, second));
            if (seen.Count == 2) a.Value = 5; // read earlier in this run
        });
        b.Value = 1;
        Assert.Equal([(0, 0), (1, 0), (1, 5)], seen);
    }

    [Fact]
    public void Re_running_over_ten_thousand_sources_in_a_new_order_allocates_nothing_once_warm()
    {
        var signals = Enumerable.Range(0, 10_000).Select(i => new Signal<int>(i)).ToArray();
        var reversed = new Signal<bool>(false);
        var sum = 0;
        using var effect = new Effect(() =>
        {
            sum = 0;
            if (reversed.Value)
            {
                for (var i = signals.Length - 1; i >= 0; i--) sum += signals[i].Value;
            }
            else
            {
                foreach (var s in signals) sum += s.Value;
            }
        });
        void Flip()
        {
            for (var i = 0; i < 4; i++)
            {
                reversed.Value = !reversed.Peek();
                signals[i].Value++;
            }
        }
        Flip();
        Assert.Equal(0, Allocations.Measure(Flip));
        Assert.Equal(signals.Sum(s => s.Peek()), sum);
    }

    [Fact]
    public void A_computed_nobody_watches_lets_go_of_its_sources_and_is_collected()
    {
        var store = new Signal<int>(1);
        var references = Enumerable.Range(0, 100).Select(_ => Read(store)).ToList();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(0, store.ObserverCount);
        Assert.DoesNotContain(references, r => r.IsAlive);

        static WeakReference Read(Signal<int> store)
        {
            var doubled = new Computed<int>(() => store.Value * 2);
            Assert.Equal(2, doubled.Value);
            return new WeakReference(doubled);
        }
    }

    [Fact]
    public void A_computed_nobody_watches_sees_changes_through_a_chain_and_runs_only_when_one_moved()
    {
        var a = new Signal<int>(1);
        var other = new Signal<int>(0);
        var parityRuns = 0;
        var labelRuns = 0;
        var parity = new Computed<bool>(() =>
        {
            parityRuns++;
            return a.Value % 2 == 0;
        });
        var label = new Computed<string>(() =>
        {
            labelRuns++;
            return parity.Value ? "even" : "odd";
        });
        Assert.Equal("odd", label.Value);
        Assert.Equal((0, 0), (a.ObserverCount, parity.ObserverCount));

        // Nothing moved: no source is even looked at again.
        Assert.Equal("odd", label.Value);
        Assert.Equal((1, 1), (parityRuns, labelRuns));
        // Something else moved: the chain is checked, and nothing runs.
        other.Value = 1;
        Assert.Equal("odd", label.Value);
        Assert.Equal((1, 1), (parityRuns, labelRuns));
        // A source moved but the parity didn't: only the parity runs.
        a.Value = 3;
        Assert.Equal("odd", label.Value);
        Assert.Equal((2, 1), (parityRuns, labelRuns));
        a.Value = 4;
        Assert.Equal("even", label.Peek());
        Assert.Equal((3, 2), (parityRuns, labelRuns));
    }

    [Fact]
    public void A_computed_watched_again_is_up_to_date_and_pushed_to()
    {
        var a = new Signal<int>(1);
        var doubled = new Computed<int>(() => a.Value * 2);
        var seen = new List<int>();
        var first = new Effect(() => seen.Add(doubled.Value));
        Assert.Equal(1, a.ObserverCount);
        first.Dispose();
        // Unwatched: let go of, and a change goes nowhere.
        Assert.Equal(0, a.ObserverCount);
        a.Value = 2;
        // Watched again: subscribed, with the value as it is now.
        using var second = new Effect(() => seen.Add(doubled.Value));
        Assert.Equal(1, a.ObserverCount);
        a.Value = 3;
        Assert.Equal([2, 4, 6], seen);
    }

    [Fact]
    public void A_computed_unwatched_with_a_change_on_its_way_finds_it_when_read()
    {
        var a = new Signal<int>(1);
        var doubled = new Computed<int>(() => a.Value * 2);
        var quadrupled = new Computed<int>(() => doubled.Value * 2);
        var on = new Signal<bool>(true);
        var effect = new Effect(() =>
        {
            if (on.Value) _ = quadrupled.Value;
        });
        Reactive.Reactive.Batch(() =>
        {
            // Marked to check, then left before anything pulled it.
            a.Value = 5;
            effect.Dispose();
        });
        Assert.Equal((0, 0, 0), (a.ObserverCount, doubled.ObserverCount, quadrupled.ObserverCount));
        Assert.Equal(20, quadrupled.Value);
    }

    [Fact]
    public void Unwatched_computeds_in_a_diamond_agree()
    {
        var a = new Signal<int>(1);
        var left = new Computed<int>(() => a.Value + 1);
        var right = new Computed<int>(() => a.Value * 10);
        var both = new Computed<(int, int)>(() => (left.Value, right.Value));
        for (var i = 0; i < 20; i++)
        {
            a.Value = i;
            Assert.Equal((i + 1, i * 10), both.Value);
        }
    }

    [Fact]
    public void An_owner_lets_go_of_children_in_any_order_and_disposes_the_rest_newest_first()
    {
        var random = new Random(7);
        for (var round = 0; round < 50; round++)
        {
            var parent = new Owner();
            var disposed = new List<int>();
            var children = new List<(int Id, Owner Child)>();
            for (var i = 0; i < 200; i++)
            {
                var child = new Owner(parent);
                var id = i;
                child.Run(() => Reactive.Reactive.OnCleanup(() => disposed.Add(id)));
                children.Add((id, child));
            }
            // Let go of most of them on their own, in any order (closing up the list on the way).
            var kept = children.OrderBy(_ => random.Next()).Skip(random.Next(150, 200)).Select(c => c.Id).ToHashSet();
            foreach (var (id, child) in children.OrderBy(_ => random.Next()))
            {
                if (!kept.Contains(id)) child.Dispose();
            }
            Assert.Equal(kept.Count, parent.Owned.ToArray().Count(o => o is not null));
            disposed.Clear();
            parent.Dispose();
            Assert.Equal(kept.OrderDescending(), disposed);
        }
    }
}
