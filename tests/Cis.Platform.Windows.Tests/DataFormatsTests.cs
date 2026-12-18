using System.Buffers.Binary;
using System.Text;
using Cis.Graphics;
using static Cis.Interop.Windows.Ole32;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.Tests;

public class DataFormatsTests
{
    [Fact]
    public void Html_reads_back_as_written_and_its_offsets_point_at_the_utf8_bytes()
    {
        const string Fragment = "<p>caf\u00e9 <b>\u4e2d\u6587</b> \U0001F600</p>";
        var block = HtmlClipboard.Encode(Fragment, new Uri("https://example.com/page"));
        Assert.Equal(0, block[^1]);
        var text = Encoding.UTF8.GetString(block);
        Assert.StartsWith("Version:0.9\r\nStartHTML:", text, StringComparison.Ordinal);
        Assert.Contains("SourceURL:https://example.com/page\r\n", text, StringComparison.Ordinal);
        int Offset(string name)
        {
            var at = text.IndexOf(name, StringComparison.Ordinal) + name.Length;
            return int.Parse(text.AsSpan(at, 10), provider: System.Globalization.CultureInfo.InvariantCulture);
        }
        // Byte offsets, not characters: the fragment is exactly the UTF-8 of what was given.
        Assert.Equal(Fragment, Encoding.UTF8.GetString(block.AsSpan(Offset("StartFragment:")..Offset("EndFragment:"))));
        Assert.StartsWith("<html>", Encoding.UTF8.GetString(block.AsSpan(Offset("StartHTML:"))), StringComparison.Ordinal);
        Assert.Equal(block.Length - 1, Offset("EndHTML:"));
        Assert.Equal(Fragment, HtmlClipboard.Decode(block));
    }

    [Fact]
    public void Html_of_a_whole_document_marks_its_body_and_reads_back_as_the_body()
    {
        var block = HtmlClipboard.Encode("<html><head><title>t</title></head><body class=\"x\"><p>one</p></body></html>");
        var text = Encoding.UTF8.GetString(block);
        Assert.Contains("<body class=\"x\"><!--StartFragment--><p>one</p><!--EndFragment--></body>", text, StringComparison.Ordinal);
        Assert.Equal("<p>one</p>", HtmlClipboard.Decode(block));
    }

    [Fact]
    public void Html_another_app_wrote_is_read_by_its_header_and_never_past_its_block()
    {
        // As some writers leave it: the whole HTML marked, no fragment.
        var html = "Version:1.0\r\nStartHTML:0000000089\r\nEndHTML:0000000103\r\nStartFragment:-1\r\nEndFragment:-1\r\n<b>written</b>";
        Assert.Equal("<b>written</b>", HtmlClipboard.Decode(Encoding.ASCII.GetBytes(html + "\0junk")));
        // Offsets outside the block, or none: no HTML.
        Assert.Null(HtmlClipboard.Decode(Encoding.ASCII.GetBytes("Version:1.0\r\nStartHTML:0000000010\r\nEndHTML:0000099999\r\n")));
        Assert.Null(HtmlClipboard.Decode(Encoding.ASCII.GetBytes("<b>no header</b>")));
        Assert.Null(HtmlClipboard.Decode([]));
    }

    [Fact]
    public void A_file_drop_lists_full_paths_in_order_wide_or_ansi()
    {
        string[] files = [@"C:\one.txt", @"C:\Users\someone\caf\u00e9 \u4e2d\u6587.txt", @"\\server\share\three"];
        var block = DataFormats.FileDrop(files);
        Assert.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(block));
        Assert.Equal(files, DataFormats.ReadFileDrop(block));

        // ANSI, as an old app writes it.
        var ansi = new byte[20 + 9 + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(ansi, 20);
        Encoding.ASCII.GetBytes(@"C:\a.txt").CopyTo(ansi, 20);
        Assert.Equal([@"C:\a.txt"], DataFormats.ReadFileDrop(ansi));
    }

    [Fact]
    public void A_file_drop_not_well_formed_reads_as_what_of_it_is()
    {
        var block = DataFormats.FileDrop([@"C:\one.txt", "relative.txt", @"C:\two.txt"]);
        // A relative path isn't a file to hand on.
        Assert.Equal([@"C:\one.txt", @"C:\two.txt"], DataFormats.ReadFileDrop(block));
        // Cut short: what was ended within the block.
        Assert.Equal([@"C:\one.txt"], DataFormats.ReadFileDrop(block.AsSpan(0, 20 + (11 * 2) + 6)));
        // An offset outside the block, or a header cut short.
        var outside = (byte[])block.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(outside, 4000);
        Assert.Empty(DataFormats.ReadFileDrop(outside));
        Assert.Empty(DataFormats.ReadFileDrop(block.AsSpan(0, 12)));
    }

    [Fact]
    public void A_bitmap_reads_back_from_both_headers_the_plain_one_opaque()
    {
        var image = Bitmap.FromStraightRgba(3, 2, [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 255, 10, 20, 30, 255, 40, 50, 60, 0, 255, 255, 255, 255]);
        var v5 = Dib.Decode(Dib.Encode(image, version5: true));
        Assert.NotNull(v5);
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 3; x++) Assert.Equal(image.GetPixel(x, y), v5.GetPixel(x, y));
        }
        var plain = Dib.Decode(Dib.Encode(image, version5: false));
        Assert.NotNull(plain);
        Assert.Equal(image.GetPixel(0, 0), plain.GetPixel(0, 0));
        // The plain header has no alpha: every pixel opaque, the half-transparent green its color.
        Assert.Equal(1f, plain.GetPixel(1, 0).A);
        Assert.Equal(1f, plain.GetPixel(1, 1).A);
    }

    [Fact]
    public void A_bitmap_another_app_wrote_is_read_top_down_and_paletted()
    {
        // Two by two, 8 bits to a pixel with a palette of two colors, top-down (a negative height).
        var dib = new byte[40 + 8 + 8];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), -2);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(14), 8);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(32), 2);
        // The palette: blue, green, red, reserved.
        dib[40] = 255; // blue
        dib[44 + 2] = 255; // red
        // Rows padded to four bytes: the first row blue then red, the second red then blue.
        dib[48] = 0;
        dib[49] = 1;
        dib[52] = 1;
        dib[53] = 0;
        var image = Dib.Decode(dib);
        Assert.NotNull(image);
        Assert.Equal(Color.FromRgba(0, 0, 255, 255), image.GetPixel(0, 0));
        Assert.Equal(Color.FromRgba(255, 0, 0, 255), image.GetPixel(1, 0));
        Assert.Equal(Color.FromRgba(255, 0, 0, 255), image.GetPixel(0, 1));
    }

    [Fact]
    public void A_bitmap_not_well_formed_reads_as_none()
    {
        var dib = Dib.Encode(Bitmap.FromStraightRgba(2, 2, new byte[16]), version5: false);
        Assert.Null(Dib.Decode(dib.AsSpan(0, dib.Length - 1)));
        Assert.Null(Dib.Decode(dib.AsSpan(0, 20)));
        var huge = (byte[])dib.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(huge.AsSpan(4), 100_000);
        BinaryPrimitives.WriteInt32LittleEndian(huge.AsSpan(8), 100_000);
        Assert.Null(Dib.Decode(huge));
        var zero = (byte[])dib.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(zero.AsSpan(4), 0);
        Assert.Null(Dib.Decode(zero));
    }

    [Fact]
    public void Content_offers_every_kind_it_has_plain_text_last()
    {
        var content = new ClipboardContent
        {
            Text = "t",
            Files = [@"C:\f"],
            Html = "<b>h</b>",
            Rtf = @"{\rtf1 caf\'e9}",
            Url = new Uri("https://example.com/"),
            Image = Bitmap.FromStraightRgba(1, 1, [1, 2, 3, 255]),
            Data = new Dictionary<string, byte[]> { ["com.example.app.kind"] = [1] },
        };
        var formats = DataFormats.Offer(content, DROPEFFECT_COPY).Select(f => f.Format).ToList();
        Assert.Equal(
            [DataFormats.Register("com.example.app.kind"), DataFormats.CF_HDROP, DataFormats.PreferredDropEffect, DataFormats.Html, DataFormats.Rtf,
             DataFormats.Png, DataFormats.CF_DIBV5, DataFormats.CF_DIB, DataFormats.UrlW, DataFormats.Url, DataFormats.CF_UNICODETEXT],
            formats);
        // RTF is a byte to each character, as written.
        var rtf = DataFormats.Offer(content).Single(f => f.Format == DataFormats.Rtf).Bytes;
        Assert.Equal(content.Rtf, DataFormats.RtfText(rtf));
        // A URL alone is its text too.
        var url = DataFormats.Offer(new ClipboardContent { Url = new Uri("https://example.com/a") });
        Assert.Equal("https://example.com/a", DataFormats.WideText(url.Single(f => f.Format == DataFormats.CF_UNICODETEXT).Bytes));
    }

    [Fact]
    public void A_url_is_one_that_isnt_a_files()
    {
        Assert.Equal(new Uri("https://example.com/a"), DataFormats.WebUrl("https://example.com/a\r\nA title"));
        Assert.Null(DataFormats.WebUrl("file:///C:/Windows/"));
        Assert.Null(DataFormats.WebUrl("not a url"));
    }

    [Fact]
    public void The_keys_held_narrow_what_a_drop_may_do_and_the_answer_is_one_allowed()
    {
        const uint All = DROPEFFECT_COPY | DROPEFFECT_MOVE | DROPEFFECT_LINK;
        Assert.Equal(DropEffects.Copy | DropEffects.Move | DropEffects.Link, WinView.Allowed(All, 0));
        Assert.Equal(DropEffects.Copy, WinView.Allowed(All, MK_CONTROL));
        Assert.Equal(DropEffects.Move, WinView.Allowed(All, MK_SHIFT));
        Assert.Equal(DropEffects.Link, WinView.Allowed(All, MK_CONTROL | MK_SHIFT));
        Assert.Equal(DropEffects.Link, WinView.Allowed(All, MK_ALT));
        Assert.Equal(DropEffects.None, WinView.Allowed(DROPEFFECT_COPY, MK_SHIFT));
        // The mouse buttons in the key state don't narrow it.
        Assert.Equal(DropEffects.Copy | DropEffects.Move, WinView.Allowed(DROPEFFECT_COPY | DROPEFFECT_MOVE, MK_LBUTTON));

        Assert.Equal(DROPEFFECT_COPY, WinView.Native(DropEffects.Copy | DropEffects.Move, DropEffects.Copy | DropEffects.Move));
        Assert.Equal(DROPEFFECT_MOVE, WinView.Native(DropEffects.Copy | DropEffects.Move, DropEffects.Move));
        Assert.Equal(DROPEFFECT_NONE, WinView.Native(DropEffects.Link, DropEffects.Copy));
    }
}
