namespace Cis.Graphics.Tests;

/// <summary>SVG path data, read as the SVG 2 grammar has it.</summary>
public class PathDataTests
{
    private static void Same(Path expected, Path actual)
    {
        Assert.Equal(expected.Verbs.ToArray(), actual.Verbs.ToArray());
        Assert.Equal(expected.Points.Length, actual.Points.Length);
        for (var i = 0; i < expected.Points.Length; i++)
        {
            Assert.Equal(expected.Points[i].X, actual.Points[i].X, 4);
            Assert.Equal(expected.Points[i].Y, actual.Points[i].Y, 4);
        }
    }

    [Fact]
    public void Absolute_commands_build_what_the_builder_would()
    {
        var parsed = Path.Parse("M1 2 L3 4 H5 V6 C7 8 9 10 11 12 Q13 14 15 16 A2 3 0 0 1 19 16 Z");
        var built = new PathBuilder()
            .MoveTo(1, 2).LineTo(3, 4).LineTo(5, 4).LineTo(5, 6)
            .CubicTo(new Point(7, 8), new Point(9, 10), new Point(11, 12))
            .QuadTo(new Point(13, 14), new Point(15, 16))
            .ArcTo(2, 3, 0, false, true, new Point(19, 16))
            .Close()
            .Build();
        Same(built, parsed);
    }

    [Fact]
    public void Relative_commands_are_from_the_current_point_and_after_a_close_from_the_subpaths_start()
    {
        var parsed = Path.Parse("m10 10 l5 0 h-2 v3 c1 1 2 2 3 3 q1 0 2 2 a1 1 0 0 0 2 0 z m1 1 l1 0");
        var built = new PathBuilder()
            .MoveTo(10, 10).LineTo(15, 10).LineTo(13, 10).LineTo(13, 13)
            .CubicTo(new Point(14, 14), new Point(15, 15), new Point(16, 16))
            .QuadTo(new Point(17, 16), new Point(18, 18))
            .ArcTo(1, 1, 0, false, false, new Point(20, 18))
            .Close()
            // After the close the current point is the start, (10, 10).
            .MoveTo(11, 11).LineTo(12, 11)
            .Build();
        Same(built, parsed);
    }

    [Fact]
    public void Repeated_arguments_repeat_the_command_and_after_a_move_draw_lines()
    {
        Same(new PathBuilder().MoveTo(0, 0).LineTo(1, 1).LineTo(2, 0).Build(), Path.Parse("M0 0 1 1 2 0"));
        Same(new PathBuilder().MoveTo(1, 1).LineTo(2, 2).LineTo(3, 1).Build(), Path.Parse("m1 1 1 1 1 -1"));
        Same(new PathBuilder().MoveTo(0, 0).LineTo(2, 0).LineTo(2, 3).LineTo(5, 3).Build(), Path.Parse("M0,0 H2 V3 H5"));
        Same(new PathBuilder().MoveTo(0, 0).LineTo(1, 0).LineTo(3, 0).Build(), Path.Parse("M0 0h1 2"));
    }

    [Fact]
    public void Smooth_curves_reflect_the_last_control_point_or_start_at_the_current_point_after_anything_else()
    {
        var cubic = Path.Parse("M0 0 C1 2 3 2 4 0 S7 -2 8 0");
        Same(new PathBuilder().MoveTo(0, 0)
            .CubicTo(new Point(1, 2), new Point(3, 2), new Point(4, 0))
            .CubicTo(new Point(5, -2), new Point(7, -2), new Point(8, 0))
            .Build(), cubic);
        var quad = Path.Parse("M0 0 Q2 2 4 0 T8 0 t4 0");
        Same(new PathBuilder().MoveTo(0, 0)
            .QuadTo(new Point(2, 2), new Point(4, 0))
            .QuadTo(new Point(6, -2), new Point(8, 0))
            .QuadTo(new Point(10, 2), new Point(12, 0))
            .Build(), quad);
        // After a line, S's first control point is the current point, and T's only one.
        Same(new PathBuilder().MoveTo(0, 0).LineTo(1, 0).CubicTo(new Point(1, 0), new Point(2, 1), new Point(3, 0)).Build(), Path.Parse("M0 0 L1 0 S2 1 3 0"));
        Same(new PathBuilder().MoveTo(0, 0).LineTo(1, 0).QuadTo(new Point(1, 0), new Point(3, 0)).Build(), Path.Parse("M0 0 L1 0 T3 0"));
        // A quadratic's control point doesn't carry to S, nor a cubic's to T.
        Same(new PathBuilder().MoveTo(0, 0).QuadTo(new Point(1, 1), new Point(2, 0)).CubicTo(new Point(2, 0), new Point(3, 1), new Point(4, 0)).Build(),
            Path.Parse("M0 0 Q1 1 2 0 S3 1 4 0"));
    }

    [Theory]
    [InlineData("M1.5.5L-1-2", 1.5f, 0.5f, -1f, -2f)]
    [InlineData("M1e1,2E-1 l+3 .5", 10f, 0.2f, 13f, 0.7f)]
    [InlineData("  M 1 , 2\n\tL\r3,4  ", 1f, 2f, 3f, 4f)]
    public void Numbers_part_at_commas_spaces_signs_and_second_decimal_points(string data, float x1, float y1, float x2, float y2) =>
        Same(new PathBuilder().MoveTo(x1, y1).LineTo(x2, y2).Build(), Path.Parse(data));

    [Fact]
    public void An_arcs_flags_need_nothing_between_them_and_what_follows()
    {
        var compact = Path.Parse("M0 0a5 5 0 1110 0");
        var spaced = Path.Parse("M0 0 a 5 5 0 1 1 10 0");
        Same(spaced, compact);
        Same(new PathBuilder().MoveTo(0, 0).ArcTo(5, 5, 0, true, true, new Point(10, 0)).Build(), compact);
    }

    [Fact]
    public void Empty_data_is_an_empty_path() => Assert.True(Path.Parse(" \n").IsEmpty);

    [Theory]
    [InlineData("L1 1", 0)]
    [InlineData("M1", 2)]
    [InlineData("M1 1 X2 2", 5)]
    [InlineData("M0 0 A1 1 0 2 0 3 3", 12)]
    [InlineData("M0 0 Z 1 1", 7)]
    [InlineData("M0 0 L1 .", 8)]
    [InlineData("M0 0 L1e40 0", 6)]
    public void Invalid_data_is_a_format_error_that_says_where(string data, int at)
    {
        var error = Assert.Throws<FormatException>(() => Path.Parse(data));
        Assert.Contains($"at character {at}:", error.Message);
    }
}
