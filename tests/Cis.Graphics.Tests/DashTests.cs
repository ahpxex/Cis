namespace Cis.Graphics.Tests;

/// <summary><see cref="Path.Dash"/>: where the dashes of a path are, and that curves stay curves.</summary>
public class DashTests
{
    private static readonly float[] s_tenFive = [10, 5];

    private static Path Line(float length) => new PathBuilder().MoveTo(0, 0).LineTo(length, 0).Build();

    /// <summary>Each dash of a path of lines along x, as where it starts and ends.</summary>
    private static string Dashes(Path path)
    {
        var text = new System.Text.StringBuilder();
        var at = 0;
        foreach (var verb in path.Verbs)
        {
            if (verb == PathVerb.MoveTo) text.Append(text.Length > 0 ? " " : "").Append(FormattableString.Invariant($"{path.Points[at++].X:0.##}"));
            else if (verb == PathVerb.LineTo) text.Append(FormattableString.Invariant($"-{path.Points[at++].X:0.##}"));
            else text.Append('z');
        }
        return text.ToString();
    }

    [Theory]
    [InlineData("10 5", 0, "0-10 15-25 30-32")]
    [InlineData("10 5", 5, "0-5 10-20 25-32")]
    [InlineData("10 5", -5, "5-15 20-30")]
    [InlineData("10 5", 12, "3-13 18-28")]
    [InlineData("10 5", 1510, "5-15 20-30")]
    [InlineData("8", 0, "0-8 16-24")]
    [InlineData("4 2 6", 0, "0-4 6-12 16-18 24-28 30-32")]
    [InlineData("0 16", 0, "0-0 16-16")]
    [InlineData("100", 0, "0-32")]
    public void Lines_are_cut_where_the_pattern_says(string pattern, float offset, string expected) =>
        Assert.Equal(expected, Dashes(Line(32).Dash([.. pattern.Split(' ').Select(p => float.Parse(p, System.Globalization.CultureInfo.InvariantCulture))], offset)));

    [Fact]
    public void A_dash_goes_round_corners()
    {
        var path = new PathBuilder().MoveTo(0, 0).LineTo(6, 0).LineTo(6, 20).Build().Dash(s_tenFive);
        Assert.Equal([PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.MoveTo, PathVerb.LineTo], path.Verbs.ToArray());
        Assert.Equal([new Point(0, 0), new Point(6, 0), new Point(6, 4), new Point(6, 9), new Point(6, 19)], path.Points.ToArray());
    }

    [Fact]
    public void The_first_and_last_dash_of_a_closed_contour_are_one()
    {
        // 80 round, in periods of 30: the dash that starts at 60 goes on past the start.
        var path = Path.Rectangle(new Rect(0, 0, 20, 20)).Dash([20, 10]);
        Assert.Equal(3, path.Verbs.ToArray().Count(v => v == PathVerb.MoveTo));
        Assert.Contains(new Point(0, 0), path.Points.ToArray());
        Assert.NotEqual(new Point(0, 0), path.Points[0]);
    }

    [Fact]
    public void Curves_stay_curves_and_their_dashes_are_as_long_as_the_pattern_says()
    {
        var circle = Path.Ellipse(new Rect(0, 0, 100, 100));
        var dashed = circle.Dash(s_tenFive);
        Assert.Contains(PathVerb.CubicTo, dashed.Verbs.ToArray());
        Assert.DoesNotContain(PathVerb.LineTo, dashed.Verbs.ToArray());
        Assert.All(dashed.Points.ToArray().Where((_, i) => i == 0), p => Assert.Equal(50, (p - new Point(50, 50)).Length, 0.05f));
        // Two thirds of the way round is dashes.
        Assert.Equal(MathF.PI * 100 * 2 / 3, Dasher.Length(dashed), 3f);
    }

    [Fact]
    public void Patterns_that_say_nothing_leave_the_path_whole()
    {
        var line = Line(10);
        Assert.Same(line, line.Dash([]));
        Assert.Same(line, line.Dash([0, 0]));
        Assert.Same(line, line.Dash([float.PositiveInfinity, 1]));
        // More dashes than can be seen apart.
        Assert.Same(line, line.Dash([1e-6f, 1e-6f]));
        Assert.Throws<ArgumentOutOfRangeException>(() => line.Dash([3, -1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => line.Dash([float.NaN]));
    }
}
