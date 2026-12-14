using System.Buffers.Binary;

namespace Cis.Text.Tests;

/// <summary>
/// The checks on <c>trak</c> and <c>STAT</c> that decide whether a face is tracked, part by part. The shaping reference
/// shows HarfBuzz rejecting a whole table for one bad part of each kind (Cis.Generators' AatTestFonts); these reach
/// every bound.
/// </summary>
public class TrackingTableTests
{
    // One track (0) at 10 and 20 points, with values 100 and 200: the header, the horizontal data at 12, its track
    // record at 20, its sizes at 28 and its values at 36.
    private static byte[] Trak()
    {
        var data = new byte[40];
        Put16(data, 0, 1);
        Put16(data, 6, 12);
        Put16(data, 12, 1);
        Put16(data, 14, 2);
        Put32(data, 16, 28);
        Put16(data, 24, 256);
        Put16(data, 26, 36);
        Put32(data, 28, 10 << 16);
        Put32(data, 32, 20 << 16);
        Put16(data, 36, 100);
        Put16(data, 38, 200);
        return data;
    }

    [Fact]
    public void Tracking_is_interpolated_between_sizes_and_taken_at_12_points_without_a_size()
    {
        var table = TrackingTable.Read(new FontBytes(Trak()))!;
        Assert.Equal(150, table.GetTracking(15f));
        Assert.Equal(100, table.GetTracking(1f));
        Assert.Equal(200, table.GetTracking(30f));
        Assert.Equal(120, table.GetTracking(0f));
        Assert.Equal(120, table.GetTracking(-4f));
        Assert.Equal(120, table.GetTracking(float.NaN));
    }

    [Fact]
    public void A_table_without_horizontal_data_tracks_by_nothing()
    {
        var data = Trak();
        Put16(data, 6, 0);
        Assert.Equal(0, TrackingTable.Read(new FontBytes(data))!.GetTracking(15f));
    }

    public static TheoryData<string> BrokenTrak { get; } = new(
        "short", "version 2", "horizontal data past the end", "sizes past the end", "tracks past the end",
        "values past the end", "vertical data past the end");

    [Theory]
    [MemberData(nameof(BrokenTrak))]
    public void A_tracking_table_with_any_part_out_of_bounds_is_not_read(string broken)
    {
        var data = Trak();
        switch (broken)
        {
            case "short": data = data[..11]; break;
            case "version 2": Put16(data, 0, 2); break;
            case "horizontal data past the end": Put16(data, 6, 34); break;
            case "sizes past the end": Put32(data, 16, 34); break;
            case "tracks past the end": Put16(data, 12, 3); break;
            case "values past the end": Put16(data, 26, 38); break;
            case "vertical data past the end": Put16(data, 8, 36); break;
        }
        Assert.Null(TrackingTable.Read(new FontBytes(data)));
    }

    // STAT 1.2 with one design axis (at 20) and one axis value of format 1 (its offset at 28, the value at 30).
    private static byte[] Stat(int format = 1, int size = 12)
    {
        var data = new byte[30 + size];
        Put16(data, 0, 1);
        Put16(data, 2, 2);
        Put16(data, 4, 8);
        Put16(data, 6, 1);
        Put32(data, 8, 20);
        Put16(data, 12, 1);
        Put32(data, 14, 28);
        Put16(data, 28, 2);
        Put16(data, 30, format);
        return data;
    }

    [Theory]
    [InlineData(1, 12)]
    [InlineData(2, 20)]
    [InlineData(3, 16)]
    [InlineData(4, 8)]
    [InlineData(5, 2)]
    public void A_style_attributes_table_holds_its_axis_values_by_format(int format, int size)
    {
        Assert.True(StyleAttributesTable.HasData(new FontBytes(Stat(format, size))));
        if (format <= 4) Assert.False(StyleAttributesTable.HasData(new FontBytes(Stat(format, size - 1))));
    }

    [Fact]
    public void A_format_4_axis_value_holds_its_axes()
    {
        var data = Stat(4, 8 + 6);
        Put16(data, 32, 1);
        Assert.True(StyleAttributesTable.HasData(new FontBytes(data)));
        Put16(data, 32, 2);
        Assert.False(StyleAttributesTable.HasData(new FontBytes(data)));
    }

    public static TheoryData<string> BrokenStat { get; } = new(
        "absent", "short", "version 1.0", "version 2.1", "design axes past the end", "axis value offsets past the end",
        "axis value past the end");

    [Theory]
    [MemberData(nameof(BrokenStat))]
    public void A_style_attributes_table_with_any_part_out_of_bounds_or_too_old_has_no_data(string broken)
    {
        var data = Stat();
        switch (broken)
        {
            case "absent": data = []; break;
            case "short": data = data[..19]; break;
            case "version 1.0": Put16(data, 2, 0); break;
            case "version 2.1": Put16(data, 0, 2); break;
            case "design axes past the end": Put16(data, 6, 4); break;
            case "axis value offsets past the end": Put32(data, 14, 41); break;
            case "axis value past the end": Put16(data, 28, 13); break;
        }
        Assert.False(StyleAttributesTable.HasData(new FontBytes(data)));
    }

    [Fact]
    public void A_null_axis_value_offset_is_no_value()
    {
        var data = Stat();
        Put16(data, 28, 0);
        Assert.True(StyleAttributesTable.HasData(new FontBytes(data.AsMemory(0, 30))));
    }

    private static void Put16(byte[] data, int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)value);

    private static void Put32(byte[] data, int at, int value) => BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(at), value);
}
