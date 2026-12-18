using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Cis.Graphics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// What clipboard content (<see cref="ClipboardContent"/>) is in Windows' clipboard formats, both ways: the formats a
/// copy or a drag offers, each rendered as the bytes of a global memory block, and the content read back from what
/// another app offered. The clipboard (<see cref="WinClipboard"/>) and drag and drop share it.
/// </summary>
/// <remarks>
/// <para>
/// Text is <c>CF_UNICODETEXT</c> (read from <c>CF_TEXT</c> in the system's code page where that is all there is),
/// files <c>CF_HDROP</c>, HTML the <c>HTML Format</c> with its header of offsets, RTF <c>Rich Text Format</c>, a URL
/// <c>UniformResourceLocatorW</c> (and the ANSI one), as browsers and the shell write them. An image is offered as
/// <c>PNG</c> (exact, with its alpha) and as a device-independent bitmap (<c>CF_DIBV5</c> with straight alpha and
/// <c>CF_DIB</c>, which every app reads); reading prefers PNG, then the bitmaps.
/// </para>
/// <para>
/// The app's own kinds of data (<see cref="ClipboardContent.Data"/>) are clipboard formats registered under their type
/// identifier, so two apps naming the same type exchange it.
/// </para>
/// <para>
/// What another app wrote is untrusted: every length and offset is checked against the block it came in, nothing is
/// read past <see cref="ClipboardContent.MaxReadBytes"/>, an image larger than the decoders allow reads as none, and
/// HTML and RTF are handed on as written.
/// </para>
/// </remarks>
internal static unsafe class DataFormats
{
    public const ushort CF_TEXT = 1;
    public const ushort CF_DIB = 8;
    public const ushort CF_UNICODETEXT = 13;
    public const ushort CF_HDROP = 15;
    public const ushort CF_DIBV5 = 17;

    private static ushort s_png;
    private static ushort s_html;
    private static ushort s_rtf;
    private static ushort s_urlW;
    private static ushort s_url;
    private static ushort s_preferredDropEffect;

    public static ushort Png => Registered(ref s_png, "PNG");

    public static ushort Html => Registered(ref s_html, "HTML Format");

    public static ushort Rtf => Registered(ref s_rtf, "Rich Text Format");

    public static ushort UrlW => Registered(ref s_urlW, "UniformResourceLocatorW");

    public static ushort Url => Registered(ref s_url, "UniformResourceLocator");

    /// <summary>What the shell reads from a drag or copy of files to know whether it was a cut (move) or a copy.</summary>
    public static ushort PreferredDropEffect => Registered(ref s_preferredDropEffect, "Preferred DropEffect");

    private static ushort Registered(ref ushort format, string name)
    {
        if (format == 0) format = Register(name);
        return format;
    }

    /// <summary>The clipboard format registered under <paramref name="name"/>: the same number in every app of the session.</summary>
    public static ushort Register(string name)
    {
        uint format;
        fixed (char* text = name)
        {
            format = RegisterClipboardFormatW(text);
        }
        return format is >= 0xC000 and <= 0xFFFF ? (ushort)format : throw new InvalidOperationException($"Windows registered no clipboard format for '{name}'.");
    }

    /// <summary>The name a registered format was registered under, or null for one of the system's predefined formats.</summary>
    public static string? NameOf(ushort format)
    {
        if (format < 0xC000) return null;
        var name = stackalloc char[256];
        var length = GetClipboardFormatNameW(format, name, 256);
        return length > 0 ? new string(name, 0, length) : null;
    }

    // ---- offering ------------------------------------------------------------------------------------------

    /// <summary>
    /// The formats <paramref name="content"/> offers, in the order an app should prefer them, each with its bytes as
    /// the global memory block holds them. <paramref name="effect"/> is what a drop or paste of its files should do
    /// (the shell's <c>Preferred DropEffect</c>), when it has files.
    /// </summary>
    public static List<(ushort Format, byte[] Bytes)> Offer(ClipboardContent content, uint effect = 0)
    {
        ArgumentNullException.ThrowIfNull(content);
        var formats = new List<(ushort, byte[])>();
        foreach (var (type, bytes) in content.Data) formats.Add((Register(type), bytes));
        if (content.Files.Count > 0)
        {
            formats.Add((CF_HDROP, FileDrop(content.Files)));
            if (effect != 0)
            {
                var bytes = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, effect);
                formats.Add((PreferredDropEffect, bytes));
            }
        }
        if (content.Html is { } html) formats.Add((Html, HtmlClipboard.Encode(html, content.Url)));
        if (content.Rtf is { } rtf) formats.Add((Rtf, Latin1(rtf)));
        if (content.Image is { } image)
        {
            formats.Add((Png, PngEncoder.Encode(image, CompressionLevel.Fastest)));
            formats.Add((CF_DIBV5, Dib.Encode(image, version5: true)));
            formats.Add((CF_DIB, Dib.Encode(image, version5: false)));
        }
        if (content.Url is { } url)
        {
            formats.Add((UrlW, Utf16(url.AbsoluteUri)));
            formats.Add((Url, Ascii(url.AbsoluteUri)));
        }
        // Plain text last but always there when there is any: the kind every app reads; a URL alone is its text too.
        if ((content.Text ?? content.Url?.AbsoluteUri) is { } text) formats.Add((CF_UNICODETEXT, Utf16(text)));
        return formats;
    }

    private static byte[] Utf16(string text)
    {
        var bytes = new byte[(text.Length + 1) * 2];
        for (var i = 0; i < text.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), text[i]);
        return bytes;
    }

    /// <summary>7-bit text, null-terminated: the ANSI URL, which a URL's escaping keeps ASCII.</summary>
    private static byte[] Ascii(string text)
    {
        var bytes = new byte[text.Length + 1];
        for (var i = 0; i < text.Length; i++) bytes[i] = text[i] < 0x80 ? (byte)text[i] : (byte)'?';
        return bytes;
    }

    /// <summary>
    /// RTF's bytes, null-terminated: 8-bit text whose other characters are escapes, each character one byte (Latin-1),
    /// as the Mac backend writes it too.
    /// </summary>
    private static byte[] Latin1(string text)
    {
        var bytes = new byte[Encoding.Latin1.GetByteCount(text) + 1];
        _ = Encoding.Latin1.GetBytes(text, bytes);
        return bytes;
    }

    /// <summary>A <c>DROPFILES</c> block: its 20-byte header, then the paths as wide strings, each null-terminated, and a final null.</summary>
    internal static byte[] FileDrop(IReadOnlyList<string> files)
    {
        var chars = 1;
        foreach (var file in files) chars += file.Length + 1;
        var bytes = new byte[20 + chars * 2];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 20); // pFiles: where the paths start
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 1); // fWide
        var at = 20;
        foreach (var file in files)
        {
            foreach (var c in file)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), c);
                at += 2;
            }
            at += 2;
        }
        return bytes;
    }

    // ---- reading -------------------------------------------------------------------------------------------

    /// <summary>
    /// The files a <c>DROPFILES</c> block names, full paths in its order; none where the block isn't well formed
    /// (an offset outside it, a path not ended in it).
    /// </summary>
    internal static List<string> ReadFileDrop(ReadOnlySpan<byte> block)
    {
        var files = new List<string>();
        if (block.Length < 20) return files;
        var start = BinaryPrimitives.ReadUInt32LittleEndian(block);
        var wide = BinaryPrimitives.ReadInt32LittleEndian(block[16..]) != 0;
        if (start < 20 || start >= (uint)block.Length) return files;
        var rest = block[(int)start..];
        while (true)
        {
            string path;
            if (wide)
            {
                var length = 0;
                while (length * 2 + 1 < rest.Length && (rest[length * 2] | rest[length * 2 + 1]) != 0) length++;
                if (length * 2 + 1 >= rest.Length || length == 0) break;
                var chars = new char[length];
                for (var i = 0; i < length; i++) chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(rest[(i * 2)..]);
                path = new string(chars);
                rest = rest[((length + 1) * 2)..];
            }
            else
            {
                var length = rest.IndexOf((byte)0);
                if (length <= 0) break;
                path = AnsiText(rest[..length]);
                rest = rest[(length + 1)..];
            }
            if (System.IO.Path.IsPathFullyQualified(path)) files.Add(path);
        }
        return files;
    }

    /// <summary>Wide text up to its terminating null, or the whole block where another app left none.</summary>
    internal static string WideText(ReadOnlySpan<byte> block)
    {
        var length = block.Length / 2;
        var chars = new char[length];
        var end = length;
        for (var i = 0; i < length; i++)
        {
            var c = (char)BinaryPrimitives.ReadUInt16LittleEndian(block[(i * 2)..]);
            if (c == '\0')
            {
                end = i;
                break;
            }
            chars[i] = c;
        }
        return new string(chars, 0, end);
    }

    /// <summary>RTF, up to its terminating null: each byte one character (see <see cref="Latin1"/>).</summary>
    internal static string RtfText(ReadOnlySpan<byte> block)
    {
        var end = block.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? block[..end] : block);
    }

    /// <summary>Text in the system's ANSI code page, up to its terminating null.</summary>
    internal static string AnsiText(ReadOnlySpan<byte> block)
    {
        var end = block.IndexOf((byte)0);
        if (end >= 0) block = block[..end];
        if (block.IsEmpty) return "";
        fixed (byte* bytes = block)
        {
            var count = Interop.Windows.Kernel32.MultiByteToWideChar(Interop.Windows.Kernel32.CP_ACP, 0, bytes, block.Length, null, 0);
            if (count <= 0) return "";
            var chars = new string('\0', count);
            fixed (char* text = chars)
            {
                _ = Interop.Windows.Kernel32.MultiByteToWideChar(Interop.Windows.Kernel32.CP_ACP, 0, bytes, block.Length, text, count);
            }
            return chars;
        }
    }

    /// <summary>A URL as content takes one: absolute, and not a file's (files are files); null otherwise.</summary>
    internal static Uri? WebUrl(string text)
    {
        // A URL format may carry a title on a second line (as some browsers write it); the URL is the first.
        var line = text.AsSpan().Trim();
        var end = line.IndexOfAny('\r', '\n');
        if (end >= 0) line = line[..end];
        return Uri.TryCreate(line.ToString(), UriKind.Absolute, out var url) && !url.IsFile ? url : null;
    }

    /// <summary>An image from the bytes of a format that holds one: PNG (or another encoded image) or a device-independent bitmap.</summary>
    internal static Bitmap? Image(ushort format, ReadOnlySpan<byte> bytes) =>
        format is CF_DIB or CF_DIBV5 ? Dib.Decode(bytes) : ImageDecoder.TryDecode(bytes, out var bitmap) ? bitmap : null;

    internal static string Describe(ushort format) => NameOf(format) ?? format.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The <c>HTML Format</c> clipboard format: a header of ASCII lines giving byte offsets into the whole block (where the
/// HTML starts and ends, and the fragment copied within it), then the HTML in UTF-8.
/// </summary>
internal static class HtmlClipboard
{
    private const string FragmentStart = "<!--StartFragment-->";
    private const string FragmentEnd = "<!--EndFragment-->";

    /// <summary>
    /// <paramref name="html"/> in the format, null-terminated: a whole document as it is, marking its body as the
    /// fragment; a fragment inside a minimal document. <paramref name="source"/>, if given, is where it came from.
    /// </summary>
    public static byte[] Encode(string html, Uri? source = null)
    {
        string document;
        var bodyAt = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        var bodyOpenEnd = bodyAt >= 0 ? html.IndexOf('>', bodyAt) : -1;
        var bodyClose = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        document = bodyOpenEnd >= 0 && bodyClose > bodyOpenEnd
            ? html[..(bodyOpenEnd + 1)] + FragmentStart + html[(bodyOpenEnd + 1)..bodyClose] + FragmentEnd + html[bodyClose..]
            : $"<html><body>{FragmentStart}{html}{FragmentEnd}</body></html>";
        var sourceLine = source is null ? "" : $"SourceURL:{source.AbsoluteUri}\r\n";
        // Every offset is ten digits, so the header's length doesn't depend on them.
        var headerLength = HeaderOf(0, 0, 0, 0).Length + sourceLine.Length;
        var body = Encoding.UTF8.GetBytes(document);
        var fragmentStart = headerLength + Encoding.UTF8.GetByteCount(document.AsSpan(0, document.IndexOf(FragmentStart, StringComparison.Ordinal) + FragmentStart.Length));
        var fragmentEnd = headerLength + Encoding.UTF8.GetByteCount(document.AsSpan(0, document.IndexOf(FragmentEnd, StringComparison.Ordinal)));
        var header = HeaderOf(headerLength, headerLength + body.Length, fragmentStart, fragmentEnd) + sourceLine;
        var bytes = new byte[headerLength + body.Length + 1];
        Encoding.ASCII.GetBytes(header, bytes);
        body.CopyTo(bytes, headerLength);
        return bytes;
    }

    private static string HeaderOf(int startHtml, int endHtml, int startFragment, int endFragment) => string.Create(CultureInfo.InvariantCulture,
        $"Version:0.9\r\nStartHTML:{startHtml:D10}\r\nEndHTML:{endHtml:D10}\r\nStartFragment:{startFragment:D10}\r\nEndFragment:{endFragment:D10}\r\n");

    /// <summary>
    /// The HTML a block of the format holds: the fragment, what was copied (<c>StartFragment</c> to <c>EndFragment</c>),
    /// not the document around it that browsers write for context; the whole HTML (<c>StartHTML</c> to <c>EndHTML</c>)
    /// where the fragment isn't marked. Decoded as UTF-8; null where the header doesn't say where it is within the block.
    /// </summary>
    /// <remarks>So what <see cref="Encode"/> wrote reads back as it was given, for a fragment; of a whole document, its body.</remarks>
    public static string? Decode(ReadOnlySpan<byte> block)
    {
        var end = block.IndexOf((byte)0);
        if (end >= 0) block = block[..end];
        var start = Offset(block, "StartFragment:");
        var stop = Offset(block, "EndFragment:");
        if (start < 0 || stop < start || stop > block.Length)
        {
            start = Offset(block, "StartHTML:");
            stop = Offset(block, "EndHTML:");
        }
        if (start < 0 || stop < start || stop > block.Length) return null;
        return Encoding.UTF8.GetString(block[start..stop]);
    }

    private static int Offset(ReadOnlySpan<byte> block, string name)
    {
        // The header is the lines before the HTML; the names are ASCII.
        var key = Encoding.ASCII.GetBytes(name);
        var at = block.IndexOf(key);
        if (at < 0) return -1;
        var value = 0L;
        var digits = 0;
        for (var i = at + key.Length; i < block.Length && block[i] is >= (byte)'0' and <= (byte)'9' && digits < 10; i++, digits++)
            value = value * 10 + (block[i] - '0');
        return digits == 0 || value > int.MaxValue ? -1 : (int)value;
    }
}

/// <summary>
/// Device-independent bitmaps as the clipboard holds them (<c>CF_DIB</c>, <c>CF_DIBV5</c>): a <c>BITMAPINFOHEADER</c>
/// (or its version 5), color masks or a palette, then rows padded to four bytes, bottom row first unless the height is
/// negative.
/// </summary>
internal static class Dib
{
    private const int BI_RGB = 0;
    private const int BI_BITFIELDS = 3;
    private const int LCS_sRGB = 0x73524742;

    /// <summary>
    /// <paramref name="image"/> as a 32-bit bitmap, bottom row first, in BGRA with masks: with straight alpha in a
    /// version 5 header, which says it has alpha; opaque against black in the plain header, as apps reading only that
    /// ignore alpha (a transparent pixel would show its color channels, which premultiplied alpha leaves black).
    /// </summary>
    public static byte[] Encode(Bitmap image, bool version5)
    {
        var headerSize = version5 ? 124 : 40;
        // The plain header says BI_RGB: 32-bit BGRX, needing no masks after it.
        var stride = image.Width * 4;
        var bytes = new byte[headerSize + stride * image.Height];
        var header = bytes.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(header, headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], image.Height);
        BinaryPrimitives.WriteInt16LittleEndian(header[12..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[14..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], version5 ? BI_BITFIELDS : BI_RGB);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], stride * image.Height);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], 2835); // 72 dpi, in pixels a metre
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], 2835);
        if (version5)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header[40..], 0x00FF0000); // red
            BinaryPrimitives.WriteUInt32LittleEndian(header[44..], 0x0000FF00); // green
            BinaryPrimitives.WriteUInt32LittleEndian(header[48..], 0x000000FF); // blue
            BinaryPrimitives.WriteUInt32LittleEndian(header[52..], 0xFF000000); // alpha
            BinaryPrimitives.WriteInt32LittleEndian(header[56..], LCS_sRGB);
            BinaryPrimitives.WriteInt32LittleEndian(header[108..], 4); // LCS_GM_IMAGES
        }
        var pixels = image.Pixels;
        var rows = bytes.AsSpan(headerSize);
        for (var y = 0; y < image.Height; y++)
        {
            var source = pixels.Slice((image.Height - 1 - y) * stride, stride);
            var row = rows.Slice(y * stride, stride);
            for (var x = 0; x < stride; x += 4)
            {
                int r = source[x], g = source[x + 1], b = source[x + 2], a = source[x + 3];
                if (version5 && a is > 0 and < 255)
                {
                    // Straight alpha, from the premultiplied pixels.
                    r = Math.Min(255, (r * 255 + a / 2) / a);
                    g = Math.Min(255, (g * 255 + a / 2) / a);
                    b = Math.Min(255, (b * 255 + a / 2) / a);
                }
                row[x] = (byte)b;
                row[x + 1] = (byte)g;
                row[x + 2] = (byte)r;
                row[x + 3] = version5 ? (byte)a : (byte)255;
            }
        }
        return bytes;
    }

    /// <summary>
    /// The image a device-independent bitmap holds, or null where it isn't one this reads or isn't well formed: 1, 4, 8,
    /// 16, 24 or 32 bits a pixel, uncompressed or with color masks, within the decoders' size limit. A 32-bit bitmap's
    /// fourth byte is straight alpha where the header gives an alpha mask, or where some pixel has one that isn't zero
    /// (apps write BGRA without saying so); a bitmap whose every fourth byte is zero is opaque (BGRX, as most write it).
    /// </summary>
    public static Bitmap? Decode(ReadOnlySpan<byte> dib)
    {
        if (dib.Length < 40) return null;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (headerSize < 40 || headerSize > dib.Length) return null;
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
        var bits = BinaryPrimitives.ReadInt16LittleEndian(dib[14..]);
        var compression = BinaryPrimitives.ReadInt32LittleEndian(dib[16..]);
        var used = BinaryPrimitives.ReadInt32LittleEndian(dib[32..]);
        var topDown = height < 0;
        if (height == int.MinValue) return null;
        height = Math.Abs(height);
        if (width <= 0 || height <= 0 || (long)width * height > ImageDecoder.DefaultMaxPixels) return null;
        if (bits is not (1 or 4 or 8 or 16 or 24 or 32)) return null;
        if (compression is not (BI_RGB or BI_BITFIELDS) || (compression == BI_BITFIELDS && bits is not (16 or 32))) return null;

        uint redMask, greenMask, blueMask, alphaMask = 0;
        var at = headerSize;
        if (compression == BI_BITFIELDS)
        {
            if (headerSize >= 52)
            {
                redMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[40..]);
                greenMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[44..]);
                blueMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[48..]);
                if (headerSize >= 56) alphaMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[52..]);
            }
            else
            {
                // The plain header: the three masks follow it.
                if (dib.Length < at + 12) return null;
                redMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[at..]);
                greenMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[(at + 4)..]);
                blueMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[(at + 8)..]);
                at += 12;
            }
        }
        else if (bits == 16)
        {
            (redMask, greenMask, blueMask) = (0x7C00, 0x03E0, 0x001F);
        }
        else
        {
            (redMask, greenMask, blueMask) = (0x00FF0000, 0x0000FF00, 0x000000FF);
            if (headerSize >= 56 && bits == 32) alphaMask = BinaryPrimitives.ReadUInt32LittleEndian(dib[52..]);
        }

        ReadOnlySpan<byte> palette = default;
        if (bits <= 8)
        {
            var colors = used is > 0 and <= 256 ? used : 1 << bits;
            if (dib.Length < at + colors * 4) return null;
            palette = dib.Slice(at, colors * 4);
            at += colors * 4;
        }
        var stride = (int)(((long)width * bits + 31) / 32 * 4);
        if ((long)stride * height > dib.Length - at) return null;
        var rows = dib.Slice(at, stride * height);

        var rgba = new byte[width * height * 4];
        var anyAlpha = false;
        for (var y = 0; y < height; y++)
        {
            var row = rows.Slice((topDown ? y : height - 1 - y) * stride, stride);
            var output = rgba.AsSpan(y * width * 4, width * 4);
            for (var x = 0; x < width; x++)
            {
                byte r, g, b, a = 255;
                switch (bits)
                {
                    case <= 8:
                        {
                            var perByte = 8 / bits;
                            var index = (row[x / perByte] >> ((perByte - 1 - x % perByte) * bits)) & ((1 << bits) - 1);
                            if (index * 4 + 3 >= palette.Length) return null;
                            (b, g, r) = (palette[index * 4], palette[index * 4 + 1], palette[index * 4 + 2]);
                            break;
                        }
                    case 24:
                        (b, g, r) = (row[x * 3], row[x * 3 + 1], row[x * 3 + 2]);
                        break;
                    default:
                        {
                            var value = bits == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                            r = Channel(value, redMask);
                            g = Channel(value, greenMask);
                            b = Channel(value, blueMask);
                            if (bits == 32)
                            {
                                a = alphaMask != 0 ? Channel(value, alphaMask) : (byte)(value >> 24);
                                anyAlpha |= a != 0;
                            }
                            break;
                        }
                }
                output[x * 4] = r;
                output[x * 4 + 1] = g;
                output[x * 4 + 2] = b;
                output[x * 4 + 3] = a;
            }
        }
        // 32 bits with no alpha mask and no alpha in any pixel: the fourth byte is unused, and the image opaque.
        if (bits == 32 && alphaMask == 0 && !anyAlpha)
        {
            for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        }
        return Bitmap.FromStraightRgba(width, height, rgba);
    }

    /// <summary>The 8-bit value of the channel <paramref name="mask"/> picks out of <paramref name="value"/>, scaled from however many bits it has.</summary>
    private static byte Channel(uint value, uint mask)
    {
        if (mask == 0) return 0;
        var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        var width = System.Numerics.BitOperations.PopCount(mask);
        var raw = (value & mask) >> shift;
        var max = (1u << width) - 1;
        return width >= 8 ? (byte)(raw >> (width - 8)) : (byte)((raw * 255 + max / 2) / max);
    }
}
