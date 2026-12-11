using Cis.Platform.Headless;

namespace Cis.UI.Tests;

/// <summary>
/// A stack panel is a <see cref="Flex"/> set up as a stack, and places everything exactly where its own layout did
/// (kept as <see cref="ReferenceStackPanel"/>): random trees are built twice from one seed, once with each, laid out in
/// the same windows, and every element compared.
/// </summary>
/// <remarks>
/// The trees put stacks where they are laid out in other room than they were measured in (aligned across inside wider
/// boxes, squeezed into windows too small for them, along a scroll view with unlimited room), with wrapping text,
/// margins, padding, limits and hidden children, nested, at three scales and through several window sizes.
/// <c>CIS_FUZZ_SEED</c> runs only that seed and <c>CIS_FUZZ_SEEDS</c> seeds 1 to that many, as in <see cref="FuzzTests"/>.
/// </remarks>
public class StackPresetTests
{
    private static readonly float[] s_scales = [1, 1.5f, 2];

    private static readonly Size[] s_sizes = [new(320, 240), new(57, 31), new(1000, 90), new(140, 700), new(233.5f, 177.25f)];

    private static readonly string[] s_texts =
    [
        "",
        "Hi",
        "A few words",
        "A sentence long enough to wrap onto a second line in most of the room it gets.",
        "Longwordthatcannotbreak and more",
        "Line one\nline two, a little longer",
    ];

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        if (int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_SEED"), out var seed))
        {
            data.Add(seed);
        }
        else
        {
            var count = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_SEEDS"), out var c) ? c : 40;
            for (var i = 1; i <= count; i++) data.Add(i);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_stack_places_everything_where_the_stack_panels_own_layout_did(int seed)
    {
        foreach (var scale in s_scales)
        {
            var reference = new TreeBuilder(seed, preset: false).Build();
            var preset = new TreeBuilder(seed, preset: true).Build();
            var options = new HeadlessOptions { Scale = scale };
            // Overflow is the point of some trees; each window's audit is compared instead.
            using var expected = new UIHarness(reference, s_sizes[0], options, auditLayout: false);
            using var actual = new UIHarness(preset, s_sizes[0], options, auditLayout: false);
            foreach (var size in s_sizes)
            {
                expected.View.Resize(size);
                actual.View.Resize(size);
                expected.Frames();
                actual.Frames();
                var where = $"seed {seed}, scale {scale}, window {size.Width}×{size.Height}";
                Compare(reference, preset, "content", where);
                CompareAudits(expected.Window, actual.Window, where);
            }
        }
    }

    [Fact]
    public void A_stacks_children_keep_their_lengths_unless_told_to_shrink_and_grow_into_room_over_when_told_to()
    {
        // Too little room: they overflow at the lengths they ask for, as the stack panel always had them.
        var a = new ScrollView(new TestBox(10, 60));
        var b = new TestBox(10, 60);
        var stack = new StackPanel { a, b };
        using var ui = new UIHarness(stack, new Size(50, 100), auditLayout: false);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 50, 60), a.Bounds);
        Assert.Equal(new Rect(0, 60, 50, 60), b.Bounds);

        // One told to shrink gives way: a scroll view, which can be as short as anything.
        stack.SetShrink(a, 1);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 50, 40), a.Bounds);
        Assert.Equal(new Rect(0, 40, 50, 60), b.Bounds);

        // Room over: one told to grow takes it, and a spacer pushes what follows it to the end.
        var top = new TestBox(10, 10);
        var bottom = new TestBox(10, 10);
        var grown = new TestBox(10, 10);
        var row = new StackPanel(Orientation.Horizontal) { grown, new TestBox(10, 10) };
        row.SetGrow(grown, 1);
        ui.Window.Content = new StackPanel { top, new Spacer(), row, bottom };
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 50, 10), top.Bounds);
        Assert.Equal(new Rect(0, 90, 50, 10), bottom.Bounds);
        Assert.Equal(new Rect(0, 0, 40, 10), grown.Bounds);
    }

    private static void Compare(Element expected, Element actual, string path, string where)
    {
        Assert.True(expected.IsVisible == actual.IsVisible, $"{where}: {path} is {(actual.IsVisible ? "shown" : "hidden")}.");
        // A hidden element is neither drawn nor hit, and takes no room: where it is put doesn't matter.
        if (!expected.IsVisible) return;
        Assert.True(expected.Bounds == actual.Bounds, $"{where}: {path} is at {actual.Bounds}, not {expected.Bounds}.");
        Assert.True(expected.DesiredSize == actual.DesiredSize, $"{where}: {path} asked for {actual.DesiredSize}, not {expected.DesiredSize}.");
        if (expected is Label a && actual is Label b)
        {
            Assert.True(a.Layout?.Lines.Length == b.Layout?.Lines.Length, $"{where}: {path} has {b.Layout?.Lines.Length} lines, not {a.Layout?.Lines.Length}.");
            Assert.True(a.IsTruncated == b.IsTruncated, $"{where}: {path} is {(b.IsTruncated ? "" : "not ")}truncated.");
        }
        Assert.True(expected.ChildCount == actual.ChildCount, $"{where}: {path} has {actual.ChildCount} children, not {expected.ChildCount}.");
        for (var i = 0; i < expected.ChildCount; i++)
        {
            Compare(expected.GetChild(i), actual.GetChild(i), $"{path}/{i}:{expected.GetChild(i).GetType().Name}", where);
        }
    }

    private static void CompareAudits(Window expected, Window actual, string where)
    {
        // Paths name the panels' types, which differ; the faults found are the same.
        static string Describe(IReadOnlyList<LayoutProblem> problems) =>
            string.Join("\n", problems.Select(p => $"{p.Kind} {p.Bounds} within {p.Limit}"));
        Assert.True(Describe(expected.AuditLayout()) == Describe(actual.AuditLayout()),
            $"{where}: the audits differ.\nexpected:\n{Describe(expected.AuditLayout())}\nactual:\n{Describe(actual.AuditLayout())}");
    }

    /// <summary>
    /// Builds a random tree from a seed, drawing the same numbers whichever stacks it makes, so the two trees of a seed
    /// match element for element.
    /// </summary>
    private sealed class TreeBuilder(int seed, bool preset)
    {
        private readonly Random _random = new(seed);

        public Box Build()
        {
            var root = new Box { Padding = Next(0, 12) };
            var stack = NewStack(0);
            // Laid out in other room than measured: at its size across (or along) inside a bigger box.
            stack.HorizontalAlignment = NextAlignment();
            stack.VerticalAlignment = NextAlignment();
            root.Add(stack);
            return root;
        }

        private Panel NewStack(int depth)
        {
            var orientation = _random.Next(2) == 0 ? Orientation.Vertical : Orientation.Horizontal;
            var spacing = _random.Next(3) switch { 0 => 0, 1 => Next(1, 12), _ => Next(0, 8) + 0.5f };
            var children = new List<Element>();
            for (var i = _random.Next(6); i > 0; i--) children.Add(NewElement(depth + 1));
            var stack = NewPreset(orientation, spacing, children);
            Decorate(stack);
            return stack;
        }

        private Panel NewPreset(Orientation orientation, float spacing, List<Element> children)
        {
            if (!preset)
            {
                var reference = new ReferenceStackPanel(orientation, spacing);
                foreach (var child in children) reference.Add(child);
                return reference;
            }
            var stack = new StackPanel(orientation) { Spacing = spacing };
            foreach (var child in children) stack.Add(child);
            return stack;
        }

        private Element NewElement(int depth)
        {
            Element element = (depth >= 3 ? _random.Next(3) : _random.Next(7)) switch
            {
                0 => NewBox(),
                1 => NewLabel(),
                2 => NewLabel(),
                3 => NewStack(depth),
                4 => NewStack(depth),
                5 => new Box(NewStack(depth)) { Padding = Next(0, 8), BorderWidth = _random.Next(3) },
                _ => new ScrollView(NewStack(depth)) { Height = Next(20, 200) },
            };
            Decorate(element);
            return element;
        }

        private TestBox NewBox() => new(_random.Next(4) == 0 ? 0 : Next(1, 90), _random.Next(4) == 0 ? 0 : Next(1, 60));

        private Label NewLabel() => new(s_texts[_random.Next(s_texts.Length)])
        {
            Wrapping = _random.Next(3) == 0 ? TextWrapping.NoWrap : TextWrapping.Wrap,
            FontSize = _random.Next(3) switch { 0 => 9, 1 => 14, _ => 17.5f },
            MaxLines = _random.Next(4) == 0 ? 1 + _random.Next(2) : 0,
        };

        private void Decorate(Element element)
        {
            if (_random.Next(3) == 0) element.Margin = new Thickness(Next(0, 8), Next(0, 8), Next(0, 8), Next(0, 8));
            if (_random.Next(4) == 0) element.Padding = new Thickness(Next(0, 6), Next(0, 6));
            if (_random.Next(2) == 0) element.HorizontalAlignment = NextAlignment();
            if (_random.Next(2) == 0) element.VerticalAlignment = NextAlignment();
            switch (_random.Next(10))
            {
                case 0: element.Width = Next(5, 150); break;
                case 1: element.Height = Next(5, 100); break;
                case 2: element.MinWidth = Next(10, 120); break;
                case 3: element.MaxWidth = Next(10, 120); break;
                case 4: element.MinHeight = Next(10, 80); break;
                case 5: element.MaxHeight = Next(10, 80); break;
            }
            if (_random.Next(8) == 0) element.IsVisible = false;
        }

        private Alignment NextAlignment() => (Alignment)_random.Next(4);

        // Sizes off the device pixel now and then (a third or a half), as fonts and scales make them.
        private float Next(int min, int max) => _random.Next(min, max) + (_random.Next(3) switch { 0 => 0, 1 => 0.5f, _ => 1 / 3f });
    }
}
