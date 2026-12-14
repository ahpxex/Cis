using System.Numerics;
using System.Runtime.CompilerServices;
using Cis.Reactive;

namespace Cis.UI;

public static partial class Markup
{
    /// <summary>
    /// A value worked out from reactive values, kept up to date: for a parameter that changes
    /// (<c>enabled: Bind(() => form.IsValid)</c>), or a value several places read.
    /// </summary>
    public static Computed<T> Bind<T>(Func<T> compute) => new(compute);

    /// <summary>
    /// A value worked out from the theme of the block being built, kept up to date as the theme changes (and as any
    /// other reactive value <paramref name="pick"/> reads does): <c>Label("Due", foreground: Themed(t =&gt; t.SecondaryForeground))</c>,
    /// <c>Box(background: Themed(t =&gt; chosen.Value ? t.Accent : t.Surface))</c>, or a method of the app's own palette,
    /// <c>Box(background: Themed(Palette.Sidebar))</c>.
    /// </summary>
    /// <remarks>
    /// It reads the theme where it is called, as <see cref="UseTheme"/> does: the block's, which an element's own
    /// <c>theme:</c> parameter doesn't change (that one is the theme of the element's content). Call it while the block
    /// is built, not in a callback that runs later.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static Computed<T> Themed<T>(Func<Theme, T> pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        var theme = UseTheme();
        return new Computed<T>(() => pick(theme.Value));
    }

    /// <summary>
    /// A number that moves to the value <paramref name="target"/> works out, over <paramref name="duration"/>, whenever
    /// that changes: <c>opacity: Animate(() =&gt; toolbar.Shown.Value ? 1 : 0, TimeSpan.FromSeconds(0.2))</c>. It starts at
    /// the first value, and each change starts a transition from where it is (part way through the last one or not).
    /// </summary>
    /// <remarks>
    /// It moves with the window's frames, asking for them only while it moves (see <see cref="Animation{T}"/>), and stops
    /// when what the block built goes. Call it while the block is built, not in a callback that runs later.
    /// </remarks>
    /// <param name="target">Where the number goes; the signals it reads start a transition when they change.</param>
    /// <param name="duration">How long a transition takes.</param>
    /// <param name="easing">How it moves over the duration: CSS's default, <see cref="Easing.Ease"/>, unless given.</param>
    /// <param name="motion">
    /// Whether it moves something across the window (a position, an offset), so that it goes straight to each target
    /// while the user asks for less motion (<see cref="Window.ReducesMotion"/>); not for a fade.
    /// </param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one that isn't built for a window.</exception>
    [RequiresContentBlock]
    public static Computed<float> Animate(Func<float> target, TimeSpan duration, Easing? easing = null, bool motion = false,
        [CallerArgumentExpression(nameof(target))] string? what = null) =>
        Animate(target, static (from, to, fraction) => Interpolate.Number(from, to, fraction), duration, easing, motion, what);

    /// <summary>
    /// A color that moves to the one <paramref name="target"/> works out, over <paramref name="duration"/>, whenever that
    /// changes, mixed as <see cref="Interpolate.Color"/> says: <c>background: Animate(() =&gt; hovered.Value ? hover : rest, TimeSpan.FromSeconds(0.15))</c>.
    /// </summary>
    /// <inheritdoc cref="Animate(Func{float}, TimeSpan, Easing?, bool, string?)"/>
    [RequiresContentBlock]
    public static Computed<Color> Animate(Func<Color> target, TimeSpan duration, Easing? easing = null, bool motion = false,
        [CallerArgumentExpression(nameof(target))] string? what = null) =>
        Animate(target, static (from, to, fraction) => Interpolate.Color(from, to, fraction), duration, easing, motion, what);

    /// <summary>
    /// A value of any type that moves to the one <paramref name="target"/> works out, over <paramref name="duration"/>,
    /// whenever that changes, by <paramref name="interpolate"/>: the value a fraction of the way from one to another
    /// (pass a static lambda, so a frame allocates nothing).
    /// </summary>
    /// <inheritdoc cref="Animate(Func{float}, TimeSpan, Easing?, bool, string?)"/>
    [RequiresContentBlock]
    public static Computed<T> Animate<T>(Func<T> target, Func<T, T, float, T> interpolate, TimeSpan duration, Easing? easing = null,
        bool motion = false, [CallerArgumentExpression(nameof(target))] string? what = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(interpolate);
        var window = UseWindow();
        return Follow(target, value => new Animation<T>(window, value, duration, easing ?? Easing.Ease, interpolate, what) { IsMotion = motion });
    }

    /// <summary>
    /// A number that a spring carries to the value <paramref name="target"/> works out, whenever that changes: <c>x:
    /// Animate(() =&gt; open.Value ? 240 : 0, Spring.Snappy, motion: true)</c>. A change on the way turns it toward the
    /// new value at the speed it goes, rather than starting again from still.
    /// </summary>
    /// <remarks>
    /// It moves with the window's frames, asking for them only while it moves (see <see cref="Animation{T}"/>), and stops
    /// when what the block built goes. Call it while the block is built, not in a callback that runs later.
    /// </remarks>
    /// <param name="target">Where the number goes; the signals it reads send it there when they change.</param>
    /// <param name="spring">How it moves: <see cref="Spring.Smooth"/>, <see cref="Spring.Snappy"/>, <see cref="Spring.Bouncy"/> or one of the app's.</param>
    /// <param name="motion">
    /// Whether it moves something across the window (a position, an offset), so that it goes straight to each target
    /// while the user asks for less motion (<see cref="Window.ReducesMotion"/>); not for a fade.
    /// </param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one that isn't built for a window.</exception>
    [RequiresContentBlock]
    public static Computed<float> Animate(Func<float> target, Spring spring, bool motion = false,
        [CallerArgumentExpression(nameof(target))] string? what = null) =>
        Animate(target, spring, static value => AnimationVector.FromNumber(value), static vector => AnimationVector.ToNumber(vector), motion, what);

    /// <summary>
    /// A color that a spring carries to the one <paramref name="target"/> works out, whenever that changes, its channels
    /// premultiplied by alpha as <see cref="Interpolate.Color"/> mixes them.
    /// </summary>
    /// <inheritdoc cref="Animate(Func{float}, Spring, bool, string?)"/>
    [RequiresContentBlock]
    public static Computed<Color> Animate(Func<Color> target, Spring spring, bool motion = false,
        [CallerArgumentExpression(nameof(target))] string? what = null) =>
        Animate(target, spring, static color => AnimationVector.FromColor(color), static vector => AnimationVector.ToColor(vector), motion, what);

    /// <summary>
    /// A value of any type that a spring carries to the one <paramref name="target"/> works out, whenever that changes,
    /// as the up to four numbers <paramref name="toVector"/> gives for it (pass static lambdas, so a frame allocates nothing).
    /// </summary>
    /// <param name="toVector">The value as numbers that move apart from each other.</param>
    /// <param name="fromVector">The value those numbers stand for, also past a target's, as a spring that bounces overshoots.</param>
    /// <inheritdoc cref="Animate(Func{float}, Spring, bool, string?)"/>
    [RequiresContentBlock]
    public static Computed<T> Animate<T>(Func<T> target, Spring spring, Func<T, Vector4> toVector, Func<Vector4, T> fromVector,
        bool motion = false, [CallerArgumentExpression(nameof(target))] string? what = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(spring);
        ArgumentNullException.ThrowIfNull(toVector);
        ArgumentNullException.ThrowIfNull(fromVector);
        var window = UseWindow();
        return Follow(target, value => new Animation<T>(window, value, spring, toVector, fromVector, what) { IsMotion = motion });
    }

    /// <summary>
    /// The value of an animation that <paramref name="make"/> makes at the first value <paramref name="target"/> gives,
    /// sent to each value it gives after; the animation stops with the block.
    /// </summary>
    private static Computed<T> Follow<T>(Func<T> target, Func<T, Animation<T>> make)
    {
        Animation<T>? animation = null;
        _ = new Effect(() =>
        {
            var value = target();
            if (animation is null) animation = make(value);
            // Applied as a binding applies its value: the transition it starts is no part of this computation.
            else Reactive.Reactive.Detached((animation, value), static state => state.animation.Target = state.value);
        });
        var started = animation!;
        Reactive.Reactive.OnCleanup(started.Dispose);
        return new Computed<T>(() => started.Value.Value);
    }

    /// <summary>
    /// A value loaded for the key <paramref name="key"/> works out, loaded again whenever that gives another:
    /// <c>var details = Load(() =&gt; selected.Value, (id, cancel) =&gt; store.FetchAsync(id, cancel)); Label(() =&gt;
    /// details.Current.Value?.Name ?? "")</c>. A load for a new key takes the place of the one under way, which is
    /// cancelled and never shown; <see cref="Resource{TKey, TValue}"/> tells the rest (loading, failures, reloads).
    /// </summary>
    /// <remarks>
    /// It belongs to the block: when what the block built goes, the load under way is cancelled and whatever it
    /// answers is dropped. Its outcomes are applied on the window's thread. Built before the window opens, it loads
    /// when the window opens (before its first frame), as only then is the window's thread known; till then its values
    /// are <paramref name="initial"/>.
    /// </remarks>
    /// <param name="key">What to load for: a function of signals.</param>
    /// <param name="load">Loads the value for a key; the token is cancelled when the load is superseded or the block goes.</param>
    /// <param name="initial">The value before anything was loaded, and while a new key's value loads.</param>
    /// <param name="describe">The text telling why a load failed, for an exception the app expects; null for one that is a bug, which fails the app.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static Resource<TKey, TValue> Load<TKey, TValue>(Func<TKey> key, Func<TKey, CancellationToken, Task<TValue>> load,
        TValue initial, Func<Exception, string?>? describe = null)
    {
        var window = UseWindow();
        // Created with the block's owner current, so disposed with it; disposed before the window opens, it never starts.
        var resource = Resource<TKey, TValue>.Unstarted(key, load, initial, describe);
        window.WhenOpened(resource.Start);
        return resource;
    }

    /// <summary>
    /// Items loaded a page at a time for the key <paramref name="key"/> works out, as a search's results or a feed are:
    /// <c>var found = LoadPages(() =&gt; query.Value, (q, cancel) =&gt; api.SearchAsync(q, cancel), (q, next, cancel) =&gt;
    /// api.PageAsync(next, cancel)); VirtualList(found.Items, template: ...)</c>, with <c>found.More()</c> called as the
    /// list's end comes into view. A new key clears the items and loads its first page, in place of what was loading;
    /// <see cref="PagedResource{TKey, TItem, TCursor}"/> tells the rest (loading, failures, reloads, retries).
    /// </summary>
    /// <remarks>
    /// It belongs to the block as <see cref="Load{TKey, TValue}"/> does: when what the block built goes, the load under
    /// way is cancelled and whatever it answers is dropped; its outcomes are applied on the window's thread; built before
    /// the window opens, it loads when the window opens, and till then has no items.
    /// </remarks>
    /// <param name="key">What to load for: a function of signals.</param>
    /// <param name="first">Loads the first page for a key; the token is cancelled when the load is superseded or the block goes.</param>
    /// <param name="next">Loads the page a cursor of the one before gives, for the same key.</param>
    /// <param name="describe">The text telling why a load failed, for an exception the app expects; null for one that is a bug, which fails the app.</param>
    /// <param name="itemKey">What tells an item from the others: one whose key an item shown has is left out of a page.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static PagedResource<TKey, TItem, TCursor> LoadPages<TKey, TItem, TCursor>(Func<TKey> key,
        Func<TKey, CancellationToken, Task<Page<TItem, TCursor>>> first, Func<TKey, TCursor, CancellationToken, Task<Page<TItem, TCursor>>> next,
        Func<Exception, string?>? describe = null, Func<TItem, object?>? itemKey = null)
        where TCursor : notnull
    {
        var window = UseWindow();
        // Created with the block's owner current, so disposed with it; disposed before the window opens, it never starts.
        var resource = PagedResource<TKey, TItem, TCursor>.Unstarted(key, first, next, describe, itemKey);
        window.WhenOpened(resource.Start);
        return resource;
    }

    /// <summary>
    /// The theme of the block being built, as a signal: the <c>theme:</c> of the nearest enclosing element given one,
    /// else its window's. A component reads it in what it binds, to follow a change of theme (<see cref="Themed{T}"/>
    /// does that for a single value): <c>var theme = UseTheme(); Paint((context, size) =&gt; context.FillRectangle(...,
    /// theme.Value.Accent))</c>.
    /// </summary>
    /// <remarks>
    /// It is the theme the control functions passed down, so an element's <see cref="Element.Theme"/> set later by
    /// assignment, rather than through <c>theme:</c>, isn't in it. Parts built later (a <see cref="Show"/>'s branch, a
    /// list's row) see the theme of the block they were declared in.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static IReadOnlySignal<Theme> UseTheme() => Builder.Target.Theme;

    /// <summary>
    /// Builds <paramref name="content"/> with <paramref name="value"/> provided for <paramref name="context"/>: what it
    /// builds, and the parts built later that it declares, read it with <see cref="Use{T}"/>. It adds no element: what
    /// the block builds goes where <c>Provide</c> is called, between the same neighbors.
    /// </summary>
    /// <remarks>See <see cref="Context{T}"/>.</remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static void Provide<T>(Context<T> context, T value, Content content)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(content);
        var target = Builder.Target;
        var region = new Region(target, new ContextValues(context, value, target.Values));
        Builder.Fill(region, content);
    }

    /// <summary>
    /// The value the nearest block around this one provided for <paramref name="context"/> (<see cref="Provide{T}"/>),
    /// or its <see cref="Context{T}.Default"/> if none did.
    /// </summary>
    /// <remarks>See <see cref="Context{T}"/>.</remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static T Use<T>(Context<T> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ContextValues.TryFind(Builder.Target.Values, context, out var value) ? (T)value! : context.Default;
    }

    /// <summary>
    /// The window the block is built for: to read its <see cref="Window.SafeArea"/> or <see cref="Window.ColorScheme"/>
    /// while tracking, or to act on it. Parts built later (a <see cref="Show"/>'s branch, a list's row) see the window
    /// of the block they were declared in.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Called outside a content block, or in one that isn't built for a window (content built straight into an
    /// element made apart).
    /// </exception>
    [RequiresContentBlock]
    public static Window UseWindow() => Builder.Target.Window ??
        throw new InvalidOperationException("This block isn't built for a window: UseWindow works in what a Window(content: ...) block builds.");

    /// <summary>
    /// Runs <paramref name="cleanup"/> when what the block being built goes: when the <see cref="Show"/> branch or the
    /// <see cref="Switch"/> case it is in is replaced, the <see cref="For{T}(Func{IEnumerable{T}}, Action{T}, Func{T, object}?)"/> item it was built for goes, the element it
    /// is built into is disposed, or its window closes. For what a component starts that isn't an element or a binding,
    /// which go by themselves: a timer, a subscription to something outside the tree, a file it holds open.
    /// </summary>
    /// <remarks>Call it while the block is built, not in a callback that runs later (an event handler has no block).</remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block.</exception>
    [RequiresContentBlock]
    public static void OnCleanup(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        // Outside a block this throws, rather than tie the cleanup to whatever scope happens to be current.
        _ = Builder.Target;
        Reactive.Reactive.OnCleanup(cleanup);
    }

    /// <summary>
    /// Builds <paramref name="then"/> while <paramref name="when"/> holds and <paramref name="otherwise"/> while it
    /// doesn't, where this call is among its siblings. Switching disposes what the other side built, with the state and
    /// bindings it made: at once, or once it has faded out with a <paramref name="transition"/>.
    /// </summary>
    /// <param name="when">The condition; it is read again when the reactive values it reads change.</param>
    /// <param name="transition">
    /// How what comes and goes does (<see cref="Transition.Fade"/>): faded in, and faded out before it is disposed,
    /// inert meanwhile. Null, the default, for at once.
    /// </param>
    /// <remarks>
    /// A branch is built without tracking: reading a signal while building it (to start a text box with a value) doesn't
    /// rebuild it when that signal changes. Only the condition changing does.
    /// </remarks>
    [RequiresContentBlock]
    public static void Show(Func<bool> when, Content then, Content? otherwise = null, Transition? transition = null)
    {
        ArgumentNullException.ThrowIfNull(when);
        ArgumentNullException.ThrowIfNull(then);
        var region = new Region(Builder.Target);
        var condition = new Computed<bool>(when);
        if (transition is not null)
        {
            var presence = new Presence(region, transition);
            var first = true;
            _ = new Effect(() =>
            {
                var content = condition.Value ? then : otherwise;
                Reactive.Reactive.Untracked(() => presence.Show(content, fades: !first));
                first = false;
            });
            return;
        }
        // What a run builds belongs to the run: the next run disposes it first.
        _ = new Effect(() =>
        {
            var content = condition.Value ? then : otherwise;
            region.Clear();
            if (content is not null) Reactive.Reactive.Untracked(() => Builder.Fill(region, content));
        });
    }

    /// <summary>
    /// Builds <paramref name="build"/> for <paramref name="value"/>, where this call is among its siblings, and builds
    /// it again when the value changes: a page for each tab, a view for each state. Switching disposes what was built
    /// for the old value, with the state and bindings it made: at once, or once it has faded out with a
    /// <paramref name="transition"/>.
    /// </summary>
    /// <param name="value">What to build for; it is read again when the reactive values it reads change, and only a
    /// different value (by its <see cref="object.Equals(object?)"/>) builds again.</param>
    /// <param name="build">Builds for a value, typically a <c>switch</c> calling one component per case.</param>
    /// <param name="transition">
    /// How what comes and goes does (<see cref="Transition.Fade"/>): faded in, and faded out before it is disposed,
    /// inert meanwhile. Null, the default, for at once.
    /// </param>
    /// <remarks>
    /// Like <see cref="Show"/>'s branches, what is built isn't tracked: reading a signal while building doesn't build
    /// again when it changes.
    /// </remarks>
    [RequiresContentBlock]
    public static void Switch<T>(Func<T> value, [ContentBlock] Action<T> build, Transition? transition = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(build);
        var region = new Region(Builder.Target);
        var current = new Computed<T>(value);
        if (transition is not null)
        {
            var presence = new Presence(region, transition);
            var first = true;
            _ = new Effect(() =>
            {
                var shown = current.Value;
                Reactive.Reactive.Untracked(() => presence.Show(() => build(shown), fades: !first));
                first = false;
            });
            return;
        }
        // What a run builds belongs to the run: the next run disposes it first.
        _ = new Effect(() =>
        {
            var shown = current.Value;
            region.Clear();
            Reactive.Reactive.Untracked(() => Builder.Fill(region, () => build(shown)));
        });
    }

    /// <summary>
    /// Builds <paramref name="template"/> for each item, where this call is among its siblings, and keeps that up to
    /// date as <paramref name="items"/> changes: an item that stays keeps what was built for it (moved into its new
    /// place), one that goes has it disposed, and one that comes is built.
    /// </summary>
    /// <param name="items">The items; it is read again when the reactive values it reads change.</param>
    /// <param name="key">Tells items apart across changes: what was built for an item goes to the next item with the
    /// same key. Items are their own keys if not given. Keys must be unique.</param>
    [RequiresContentBlock]
    public static void For<T>(Func<IEnumerable<T>> items, [ContentBlock] Action<T> template, Func<T, object>? key = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(template);
        var region = new Region(Builder.Target);
        var owner = Owner.Current;
        var built = new Dictionary<object, (Owner Owner, Region Region)>();
        var order = new List<Region>();
        var keys = new HashSet<object>();
        var current = new List<T>();
        _ = new Effect(() =>
        {
            // Enumerated while tracking: a lazy sequence (a Where over items' signals) reads as it is enumerated, and
            // what it reads then must update the list too.
            current.Clear();
            current.AddRange(items());
            Reactive.Reactive.Untracked(() =>
            {
                keys.Clear();
                var pending = new List<(T Item, Owner Owner, Region Region)>();
                order.Clear();
                foreach (var item in current)
                {
                    var itemKey = key is null ? item! : key(item);
                    if (!keys.Add(itemKey)) throw new InvalidOperationException($"Two items have the key {itemKey}; keys must be unique.");
                    if (!built.TryGetValue(itemKey, out var entry))
                    {
                        entry = (new Owner(owner), new Region(region));
                        built.Add(itemKey, entry);
                        pending.Add((item, entry.Owner, entry.Region));
                    }
                    order.Add(entry.Region);
                }
                // The items aren't kept past the run: one that goes isn't held on to.
                current.Clear();
                // Items that went: what was built for them goes too.
                List<object>? gone = null;
                foreach (var (itemKey, entry) in built)
                {
                    if (keys.Contains(itemKey)) continue;
                    entry.Owner.Dispose();
                    (gone ??= []).Add(itemKey);
                }
                if (gone is not null)
                {
                    foreach (var itemKey in gone) built.Remove(itemKey);
                }
                // Items that stayed move into their new order; new ones are built in their places.
                region.Reorder(order);
                foreach (var (item, itemOwner, itemRegion) in pending)
                {
                    itemOwner.Run(() => Builder.Fill(itemRegion, () => template(item)));
                }
            });
        });
        // Items built belong to the scope the list does; going with it, they don't need disposing one by one.
    }

    /// <summary>
    /// Builds <paramref name="template"/> for each item of <paramref name="items"/>, where this call is among its
    /// siblings, and keeps that up to date change by change: an item inserted is built where it went, one removed has
    /// what was built for it disposed, one moved has it moved, and one replaced is built afresh. The other items are
    /// left alone, so one item added to a long list builds one item, with no pass over the rest.
    /// </summary>
    /// <param name="items">The list; its changes are followed until what the block built goes.</param>
    /// <param name="key">Used when the list is reset (<see cref="ReactiveList{T}.Reset"/>): what was built for an item
    /// goes to the next item with the same key. Items are their own keys if not given. Items may share a key: then the
    /// first keeps what was built and the others are built afresh.</param>
    [RequiresContentBlock]
    public static void For<T>(ReactiveList<T> items, [ContentBlock] Action<T> template, Func<T, object>? key = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(template);
        _ = new ListFor<T>(new Region(Builder.Target), items, template, key);
    }

    /// <inheritdoc cref="For{T}(Func{IEnumerable{T}}, Action{T}, Func{T, object}?)"/>
    /// <remarks>
    /// A list written out in place (<c>For([a, b], ...)</c>) is made into a <see cref="ReactiveList{T}"/>, as C# picks
    /// the more specific overload: built once, it is no different, but it may hold one key twice, as a reactive list
    /// may (its keys tell items apart only when it is reset), where a sequence's keys must be unique.
    /// </remarks>
    [RequiresContentBlock]
    public static void For<T>(IEnumerable<T> items, [ContentBlock] Action<T> template, Func<T, object>? key = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        For(() => items, template, key);
    }
}
