namespace Cis.Platform;

/// <summary>
/// What an app needs of a HID report descriptor, the bytes a device describes its reports with (USB HID 1.11, section
/// 6.2.2): what the device is for, how long its reports are, and whether they carry a number. It comes from the device,
/// so anything may be in it: what makes no sense ends the reading, and what was read until there stands.
/// </summary>
internal sealed class HidReportDescriptor
{
    /// <summary>The longest report taken for one, in bytes: USB's length field allows no more.</summary>
    private const int MaxReportBytes = ushort.MaxValue;

    /// <summary>How deep Push items nest at most.</summary>
    private const int MaxStack = 32;

    private HidReportDescriptor()
    {
    }

    /// <summary>The usage of each top-level collection, each once, in order.</summary>
    public required IReadOnlyList<HidUsage> Usages { get; init; }

    /// <summary>Whether each report starts with its number.</summary>
    public required bool HasReportIds { get; init; }

    /// <summary>The longest input, output and feature report, in bytes, without the number.</summary>
    public required int MaxInput { get; init; }

    /// <inheritdoc cref="MaxInput"/>
    public required int MaxOutput { get; init; }

    /// <inheritdoc cref="MaxInput"/>
    public required int MaxFeature { get; init; }

    public static HidReportDescriptor Parse(ReadOnlySpan<byte> bytes)
    {
        var usages = new List<HidUsage>();
        // The bits of each report so far, by kind (input, output, feature) and number.
        var bits = new long[3, 256];
        var stack = new Stack<(uint Page, uint Size, uint Count, byte Id)>();
        uint page = 0, size = 0, count = 0;
        byte id = 0;
        var hasIds = false;
        uint? usage = null;
        var depth = 0;
        var at = 0;
        while (at < bytes.Length)
        {
            var prefix = bytes[at++];
            if (prefix == 0xFE)
            {
                // A long item: its length, its tag, its data. None is defined.
                if (at >= bytes.Length) break;
                at += 2 + bytes[at];
                continue;
            }
            var length = (prefix & 3) == 3 ? 4 : prefix & 3;
            if (at + length > bytes.Length) break;
            var value = 0u;
            for (var i = 0; i < length; i++) value |= (uint)bytes[at + i] << (8 * i);
            at += length;
            var sane = true;
            switch (prefix & 0xFC)
            {
                case 0x80: Add(0); break;
                case 0x90: Add(1); break;
                case 0xB0: Add(2); break;
                case 0xA0:
                    // A usage of four bytes carries its own page.
                    if (depth++ == 0 && usage is { } top)
                    {
                        var named = new HidUsage((ushort)(top > ushort.MaxValue ? top >> 16 : page), (ushort)top);
                        if (!usages.Contains(named)) usages.Add(named);
                    }
                    break;
                case 0xC0: sane = --depth >= 0; break;
                case 0x04: page = value; break;
                case 0x74: size = value; break;
                case 0x94: count = value; break;
                case 0x84:
                    // The number 0 is reserved.
                    sane = value is > 0 and < 256;
                    id = (byte)value;
                    hasIds |= sane;
                    break;
                case 0xA4:
                    sane = stack.Count < MaxStack;
                    if (sane) stack.Push((page, size, count, id));
                    break;
                case 0xB4:
                    sane = stack.Count > 0;
                    if (sane) (page, size, count, id) = stack.Pop();
                    break;
                case 0x08:
                    usage ??= value;
                    break;
            }
            if (!sane) break;
            // Usages are for the next main item only.
            if ((prefix & 0x0C) == 0) usage = null;
        }
        return new HidReportDescriptor { Usages = usages, HasReportIds = hasIds, MaxInput = Longest(0), MaxOutput = Longest(1), MaxFeature = Longest(2) };

        void Add(int kind) => bits[kind, id] = Math.Min(bits[kind, id] + (long)Math.Min((ulong)size * count, MaxReportBytes * 8UL), MaxReportBytes * 8L);

        int Longest(int kind)
        {
            var most = 0L;
            for (var i = 0; i < 256; i++) most = Math.Max(most, bits[kind, i]);
            return (int)((most + 7) / 8);
        }
    }
}
