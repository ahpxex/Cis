using Cis.Reactive;

namespace Cis.UI.Tests;

/// <summary>
/// An element that isn't dirty keeps what it found for the last few spaces it was measured in, so a panel that measures
/// its children more than once (a flex panel: for the length each asks for, then the least it can be, then the length it
/// gets) measures again only the children that changed.
/// </summary>
public class MeasureCacheTests
{
    /// <summary>
    /// A list sizing its rows by the tallest it has made, in a flex row that measures it in several spaces, while its
    /// rows' text is long and again once it is short: what was kept for those spaces answers as measuring again would.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_list_sizing_its_rows_by_the_tallest_answers_as_measuring_again_once_its_rows_change(bool keeps)
    {
        var text = new Signal<string>("Hello world, hello world, hello world");
        var width = new Signal<float>(120);
        var list = new VirtualList(_ =>
        {
            var label = new Label { Wrapping = TextWrapping.Wrap };
            label.Bind(() => text.Value, value => label.Text = value);
            return label;
        })
        { Count = 4, RowHeight = float.NaN, MinRowWidth = 70, HorizontalScroll = true };
        var side = new Box();
        side.Bind(() => width.Value, value => side.Width = value);
        var row = new Flex { side, list };
        row.SetGrow(list, 1);
        row.SetShrink(list, 1);
        using var ui = new UIHarness(row, new Size(240, 400));
        ui.Window.KeepsMeasures = keeps;
        ui.Frames();
        width.Value = 200;
        ui.Frames();
        width.Value = 120;
        ui.Frames();
        Assert.Equal(4 * 36, list.Extent.Height);

        // Shorter, the rows are only laid out again: as tall as before, until the list is measured again.
        text.Value = "Hi";
        ui.Frames();
        Assert.Equal(4 * 36, list.Extent.Height);
        // The row measures it again for the length it wants and the least it can be, then for the same length it got
        // before: kept or not, what it found for those spaces is for the rows as they are now.
        side.Height = 50;
        ui.Frames();
        Assert.Equal(4 * 18, list.Extent.Height);
    }

    [Fact]
    public void A_grown_sibling_of_a_changed_child_is_not_measured_again()
    {
        var words = new Words(3, 20, 10);
        var leaf = new Probe(40, 20);
        var row = new Flex { words, leaf };
        row.SetGrow(words, 1);
        using var ui = new UIHarness(row, new Size(300, 200));
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 260, 200), words.Bounds);
        var wordsBefore = words.Measures;
        leaf.Forget();

        // Taller: the row asks the same of its other child, which gets the same length.
        leaf.Size = new Size(40, 25);
        ui.Frames();

        Assert.Equal(0, words.Measures - wordsBefore);
        Assert.Equal(1, leaf.Measures);
        Assert.Equal(new Rect(0, 0, 260, 200), words.Bounds);
        Assert.Equal(new Rect(260, 0, 40, 200), leaf.Bounds);
    }

    [Fact]
    public void A_shrunk_sibling_of_a_changed_child_is_not_measured_again()
    {
        var words = new Words(10, 30, 10);
        var leaf = new Probe(40, 20);
        var row = new Flex { words, leaf };
        using var ui = new UIHarness(row, new Size(200, 200));
        ui.Frames();
        Assert.Equal(160, words.Bounds.Width);
        var wordsBefore = words.Measures;
        leaf.Forget();

        leaf.Size = new Size(40, 25);
        ui.Frames();

        // Measured for the length it asks for, the least it can be and the length it gets, as before: all three kept.
        // The leaf, which changed, is measured once in each space it is offered (the least it can be is its length, so it
        // gets the length it asks for), and once more as it is arranged: last measured for the least it can be, it lays
        // out again for the space its answer is for.
        Assert.Equal(0, words.Measures - wordsBefore);
        Assert.Equal([(new Size(float.PositiveInfinity, 200), false), (new Size(0, 200), true)], leaf.Spaces);
        Assert.Equal(3, leaf.Measures);
        Assert.Equal((new Size(float.PositiveInfinity, 200), false), leaf.Last);
        Assert.Equal(new Rect(0, 0, 160, 200), words.Bounds);
    }

    [Fact]
    public void Siblings_along_the_way_up_from_a_changed_child_in_nested_panels_are_not_measured_again()
    {
        var outerWords = new Words(8, 30, 10);
        var innerWords = new Words(6, 20, 10);
        var leaf = new Probe(30, 20);
        var column = new Flex { leaf, innerWords };
        column.Orientation = Orientation.Vertical;
        var row = new Flex { outerWords, column };
        row.SetGrow(outerWords, 1);
        var root = new Flex { row, new Words(4, 25, 10) };
        root.Orientation = Orientation.Vertical;
        using var ui = new UIHarness(root, new Size(220, 300));
        ui.Frames();
        var before = (outerWords.Measures, innerWords.Measures);
        leaf.Forget();

        leaf.Size = new Size(30, 26);
        ui.Frames();

        // The leaf is measured once for each different space it is offered on the way up; the rest not at all.
        Assert.Equal(0, outerWords.Measures - before.Item1);
        Assert.Equal(0, innerWords.Measures - before.Item2);
        Assert.Equal(leaf.Spaces.Count, leaf.Measures);
        AssertSameLayout(ui, new Size(220, 300), Nested(new Size(30, 26)));
    }

    [Fact]
    public void A_signal_read_only_in_an_earlier_space_still_measures_again_when_it_changes()
    {
        var unlimited = new Signal<float>(50);
        var limited = new Signal<float>(10);
        // Reads one signal when offered unlimited width, another otherwise: measured for both in one layout, the
        // element depends on both.
        var probe = new TestBox();
        probe.MeasureWith = () => new Size(0, 10);
        var reads = new Reader(unlimited, limited);
        var row = new Flex { reads, probe };
        row.SetGrow(reads, 1);
        using var ui = new UIHarness(row, new Size(300, 100));
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 300, 100), reads.Bounds);
        Assert.Equal(10, reads.DesiredSize.Height);

        // Read only for the unlimited width, which the row asks first: the length the row gives it follows.
        unlimited.Value = 320;
        ui.Frames();
        Assert.Equal(320, reads.Basis);
        Assert.Equal(300, reads.Bounds.Width);

        // Read for the length it gets, the last space it was measured in.
        limited.Value = 40;
        ui.Frames();
        Assert.Equal(40, reads.DesiredSize.Height);
    }

    [Fact]
    public void An_element_measured_again_after_it_changed_forgets_what_it_found_before()
    {
        var height = new Signal<float>(10);
        var reads = new Reader(new Signal<float>(50), height);
        var leaf = new Probe(40, 20);
        var row = new Flex { reads, leaf };
        row.SetGrow(reads, 1);
        using var ui = new UIHarness(row, new Size(300, 100));
        ui.Frames();

        // Each change measures it again in both spaces; neither keeps the height from before.
        height.Value = 30;
        ui.Frames();
        Assert.Equal(30, reads.DesiredSize.Height);
        leaf.Size = new Size(40, 21);
        ui.Frames();
        Assert.Equal(30, reads.DesiredSize.Height);
        height.Value = 10;
        ui.Frames();
        Assert.Equal(10, reads.DesiredSize.Height);
    }

    private static Flex Nested(Size leafSize)
    {
        var outerWords = new Words(8, 30, 10);
        var innerWords = new Words(6, 20, 10);
        var leaf = new Probe(leafSize.Width, leafSize.Height);
        var column = new Flex { leaf, innerWords };
        column.Orientation = Orientation.Vertical;
        var row = new Flex { outerWords, column };
        row.SetGrow(outerWords, 1);
        var root = new Flex { row, new Words(4, 25, 10) };
        root.Orientation = Orientation.Vertical;
        return root;
    }

    /// <summary>Checks the window lays out as a fresh window of the same size laid out from nothing does.</summary>
    private static void AssertSameLayout(UIHarness ui, Size size, Element fresh)
    {
        using var other = new UIHarness(fresh, size);
        other.Frames();
        Assert.Equal(other.Window.DescribeLayout(), ui.Window.DescribeLayout());
    }

    /// <summary>
    /// Text as boxes (as <c>FlexTests</c> has it): <c>count</c> words of one width, as many to a line as fit, and a count
    /// of the times it was measured.
    /// </summary>
    private sealed class Words(int count, float wordWidth, float lineHeight) : Element
    {
        public int Measures { get; private set; }

        protected override Size MeasureOverride(Size available)
        {
            Measures++;
            if (IsMeasuringLeast) return new Size(wordWidth, count * lineHeight);
            var perLine = float.IsFinite(available.Width) ? Math.Clamp((int)(available.Width / wordWidth), 1, count) : count;
            var lines = (count + perLine - 1) / perLine;
            return new Size(perLine * wordWidth, lines * lineHeight);
        }
    }

    /// <summary>A fixed size to ask for, and how many times it was measured and in which spaces since it last forgot them.</summary>
    private sealed class Probe(float width, float height) : Element
    {
        private Size _size = new(width, height);

        public int Measures { get; private set; }

        public HashSet<(Size Available, bool Least)> Spaces { get; } = [];

        /// <summary>The space it was last measured in.</summary>
        public (Size Available, bool Least) Last { get; private set; }

        public Size Size
        {
            get => _size;
            set
            {
                _size = value;
                InvalidateMeasure();
            }
        }

        /// <summary>Starts counting afresh.</summary>
        public void Forget()
        {
            Measures = 0;
            Spaces.Clear();
        }

        protected override Size MeasureOverride(Size available)
        {
            Measures++;
            Last = (available, IsMeasuringLeast);
            Spaces.Add(Last);
            return _size;
        }
    }

    /// <summary>Asks for the width in one signal when offered unlimited width, and the height in another otherwise.</summary>
    private sealed class Reader(Signal<float> unlimited, Signal<float> limited) : Element
    {
        /// <summary>The width it last asked for with unlimited width.</summary>
        public float Basis { get; private set; }

        protected override Size MeasureOverride(Size available)
        {
            if (!float.IsFinite(available.Width))
            {
                Basis = unlimited.Value;
                return new Size(Basis, 10);
            }
            return new Size(available.Width, limited.Value);
        }
    }
}
