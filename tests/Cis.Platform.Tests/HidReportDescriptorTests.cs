namespace Cis.Platform.Tests;

/// <summary>What is read of a HID report descriptor: known devices' and the specification's rules, and that nothing a device may send breaks it.</summary>
public class HidReportDescriptorTests
{
    // The boot keyboard of the USB HID specification 1.11, appendix E.6.
    private static readonly byte[] s_keyboard =
    [
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08,
        0x81, 0x02, 0x95, 0x01, 0x75, 0x08, 0x81, 0x01, 0x95, 0x05, 0x75, 0x01, 0x05, 0x08, 0x19, 0x01, 0x29, 0x05, 0x91, 0x02,
        0x95, 0x01, 0x75, 0x03, 0x91, 0x01, 0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25, 0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65,
        0x81, 0x00, 0xC0,
    ];

    [Fact]
    public void A_keyboard_sends_eight_bytes_takes_one_and_is_protected()
    {
        var read = HidReportDescriptor.Parse(s_keyboard);
        var usage = Assert.Single(read.Usages);
        Assert.Equal(new HidUsage(HidUsage.GenericDesktopPage, 0x06), usage);
        Assert.True(usage.IsProtected);
        Assert.False(read.HasReportIds);
        Assert.Equal((8, 1, 0), (read.MaxInput, read.MaxOutput, read.MaxFeature));
    }

    [Fact]
    public void Each_kind_is_as_long_as_its_longest_report_and_each_collection_is_named_once()
    {
        byte[] descriptor =
        [
            0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, // Vendor page FF00, usage 1.
            0x85, 0x01, 0x75, 0x08, 0x95, 0x3F, 0x09, 0x02, 0x81, 0x02, // Report 1: 63 bytes in,
            0x95, 0x07, 0x09, 0x03, 0x91, 0x02, // and 7 out.
            0x85, 0x02, 0x95, 0x0C, 0x09, 0x04, 0x81, 0x02, // Report 2: 12 bytes in,
            0x75, 0x01, 0x95, 0x09, 0x09, 0x05, 0xB1, 0x02, // and 9 bits, so 2 bytes, of feature.
            0xA1, 0x02, 0xC0, // A collection within, which isn't one of the device's parts.
            0xC0,
            0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0xC0, // The same usage again.
            0x0B, 0x01, 0x00, 0x0C, 0x00, 0xA1, 0x01, 0xC0, // Usage 1 of page 0C in one item: consumer control.
        ];
        var read = HidReportDescriptor.Parse(descriptor);
        Assert.Equal([new HidUsage(0xFF00, 1), new HidUsage(0x0C, 1)], read.Usages);
        Assert.DoesNotContain(read.Usages, static u => u.IsProtected);
        Assert.True(read.HasReportIds);
        Assert.Equal((63, 7, 2), (read.MaxInput, read.MaxOutput, read.MaxFeature));
    }

    [Fact]
    public void Pushed_state_comes_back_and_long_items_are_passed_over()
    {
        byte[] descriptor =
        [
            0x05, 0x01, 0x09, 0x04, 0xA1, 0x01,
            0x75, 0x08, 0x95, 0x02, 0xA4, 0x95, 0x10, 0xB4, // Count 2 pushed, 16 set, 2 again.
            0xFE, 0x03, 0xF0, 0x81, 0x81, 0x81, // A long item of three bytes, none of them items.
            0x81, 0x02, 0xC0,
        ];
        var read = HidReportDescriptor.Parse(descriptor);
        Assert.Equal(2, read.MaxInput);
        Assert.False(Assert.Single(read.Usages).IsProtected);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xC0 })]
    [InlineData(new byte[] { 0xB4 })]
    [InlineData(new byte[] { 0x85, 0x00 })]
    [InlineData(new byte[] { 0x27, 0x01 })]
    [InlineData(new byte[] { 0xFE })]
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00 })]
    public void What_makes_no_sense_reads_as_nothing(byte[] descriptor)
    {
        var read = HidReportDescriptor.Parse(descriptor);
        Assert.Empty(read.Usages);
        Assert.False(read.HasReportIds);
        Assert.Equal((0, 0, 0), (read.MaxInput, read.MaxOutput, read.MaxFeature));
    }

    [Fact]
    public void A_report_is_never_longer_than_usb_allows()
    {
        byte[] descriptor = [0x77, 0xFF, 0xFF, 0xFF, 0xFF, 0x97, 0xFF, 0xFF, 0xFF, 0xFF, 0x81, 0x02, 0x81, 0x02];
        Assert.Equal(ushort.MaxValue, HidReportDescriptor.Parse(descriptor).MaxInput);
    }

    [Fact]
    public void Random_descriptors_are_read_without_failing()
    {
        var random = new Random(20261225);
        var bytes = new byte[512];
        for (var i = 0; i < 20_000; i++)
        {
            var length = random.Next(bytes.Length);
            // Half of them a real one with bytes changed, so that reading gets far.
            if (i % 2 == 0)
            {
                length = s_keyboard.Length;
                s_keyboard.CopyTo(bytes, 0);
                for (var changed = random.Next(1, 6); changed > 0; changed--) bytes[random.Next(length)] = (byte)random.Next(256);
            }
            else
            {
                random.NextBytes(bytes.AsSpan(0, length));
            }
            var read = HidReportDescriptor.Parse(bytes.AsSpan(0, length));
            Assert.InRange(read.MaxInput, 0, ushort.MaxValue);
            Assert.InRange(read.MaxOutput, 0, ushort.MaxValue);
            Assert.InRange(read.MaxFeature, 0, ushort.MaxValue);
        }
    }
}
