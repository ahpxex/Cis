using System.Diagnostics;
using System.Numerics;
using System.Text;
using Cis.Graphics;
using Cis.Testing;
using Cis.Text;

namespace Cis.Pdf.Tests;

/// <summary>The file itself: well-formed, compressed, deterministic, and saying what the document is.</summary>
public class StructureTests
{
    public static TheoryData<string> Names => [.. ReferenceScenes.Names];

    [Theory]
    [MemberData(nameof(Names))]
    public void A_reference_scene_makes_a_well_formed_file(string name)
    {
        var structure = PdfStructure.Read(Pdfs.Write(ReferenceScenes.Get(name)));
        var catalog = structure.TrailerRef("Root");
        Assert.Contains("/Type /Catalog", structure.Objects[catalog], StringComparison.Ordinal);
        var page = Assert.Single(structure.With("/Type /Page "));
        // Every stream compressed (font programs, images, content, CMaps alike).
        Assert.All(structure.Objects.Where(o => structure.Streams.ContainsKey(o.Key)), o => Assert.Contains("/Filter /FlateDecode", o.Value, StringComparison.Ordinal));
        // The page's content starts by turning the page's space into the scene's: points, y down from the top.
        var content = Encoding.Latin1.GetString(structure.Streams[structure.Ref(page, "Contents")]);
        var height = ReferenceScenes.Get(name).Height;
        Assert.StartsWith($"1 0 0 -1 0 {height.ToString(System.Globalization.CultureInfo.InvariantCulture)} cm\n", content, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_pages_make_the_same_bytes()
    {
        static byte[] Write()
        {
            using var stream = new MemoryStream();
            var writer = new PdfWriter(stream, new PdfDocumentInfo { Title = "Same" });
            foreach (var scene in ReferenceScenes.All) writer.AddPage(scene.Record(), scene.Size);
            writer.Finish();
            return stream.ToArray();
        }
        Assert.Equal(Write(), Write());
    }

    [Fact]
    public void Pages_come_in_order_each_its_own_size()
    {
        using var stream = new MemoryStream();
        var writer = new PdfWriter(stream);
        writer.AddPage(ReferenceScenes.Get("rectangles").Record(), new Size(595.5f, 842));
        writer.AddPage(ReferenceScenes.Get("text").Record(), new Size(200, 100));
        writer.AddPage(ReferenceScenes.Get("bitmaps").Record(), new Size(120, 48));
        Assert.Equal(3, writer.PageCount);
        writer.Finish();
        var structure = PdfStructure.Read(stream.ToArray());
        var pages = structure.Objects[structure.Ref(structure.TrailerRef("Root"), "Pages")];
        Assert.Contains("/Count 3", pages, StringComparison.Ordinal);
        var kids = System.Text.RegularExpressions.Regex.Matches(pages, @"(\d+) 0 R").Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(3, kids.Length);
        Assert.Contains("/MediaBox [0 0 595.5 842]", structure.Objects[kids[0]], StringComparison.Ordinal);
        Assert.Contains("/MediaBox [0 0 200 100]", structure.Objects[kids[1]], StringComparison.Ordinal);
        Assert.Contains("/MediaBox [0 0 120 48]", structure.Objects[kids[2]], StringComparison.Ordinal);
    }

    [Fact]
    public void The_document_says_what_it_is()
    {
        var info = new PdfDocumentInfo
        {
            Title = "Résumé 简历",
            Author = "Ada (Lovelace)",
            Subject = "Notes",
            Keywords = "engine, notes",
            Creator = "Cis Gallery",
            CreationDate = new DateTimeOffset(2026, 12, 15, 9, 30, 5, TimeSpan.FromHours(8)),
            Language = "en-GB",
        };
        var structure = PdfStructure.Read(Pdfs.Write(ReferenceScenes.Get("rectangles").Record(), new Size(96, 48), info));
        var dictionary = structure.Objects[structure.TrailerRef("Info")];
        // Text outside printable ASCII as UTF-16BE after a byte order mark; the rest literal, parentheses escaped.
        var title = "FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes("Résumé 简历"));
        Assert.Contains($"/Title <{title}>", dictionary, StringComparison.Ordinal);
        Assert.Contains(@"/Author (Ada \(Lovelace\))", dictionary, StringComparison.Ordinal);
        Assert.Contains("/Subject (Notes)", dictionary, StringComparison.Ordinal);
        Assert.Contains("/Keywords (engine, notes)", dictionary, StringComparison.Ordinal);
        Assert.Contains("/Creator (Cis Gallery)", dictionary, StringComparison.Ordinal);
        Assert.Contains("/Producer (Cis)", dictionary, StringComparison.Ordinal);
        Assert.Contains("/CreationDate (D:20261215093005+08'00')", dictionary, StringComparison.Ordinal);
        Assert.Contains("/Lang (en-GB)", structure.Objects[structure.TrailerRef("Root")], StringComparison.Ordinal);

        // Nothing given: no date (the file is the same whenever it is made), Cis as the producer.
        var plain = PdfStructure.Read(Pdfs.Write(ReferenceScenes.Get("rectangles").Record(), new Size(96, 48)));
        Assert.DoesNotContain("/CreationDate", plain.Objects[plain.TrailerRef("Info")], StringComparison.Ordinal);
    }

    /// <summary>
    /// The structure reader's text (which other projects' tests read the PDFs they make with) is the text shown: each
    /// page's own, each piece of text shown (a run of one font) a line of its own, the text inside a layer too.
    /// </summary>
    [Fact]
    public void The_reader_gets_each_pages_text()
    {
        using var stream = new MemoryStream();
        var writer = new PdfWriter(stream);
        writer.AddPage(Layouts.Page("First page", new Size(200, 60)), new Size(200, 60));
        writer.AddPage(Layouts.Page("Hello world, 汉字排版测试.", new Size(300, 60)), new Size(300, 60));
        var faded = new DrawingContext();
        var layout = new TextLayout(Layouts.Library) { MaxWidth = 184 };
        layout.SetText("In a layer", new TextStyle(FontDescription.Default, 16, ""));
        using (faded.PushOpacity(0.5f))
        {
            // Overlapping, so the group is a layer of its own.
            faded.FillRectangle(new Rect(0, 0, 100, 40), Colors.Red);
            layout.Draw(faded, new Point(8, 8), Colors.Black);
        }
        var layer = new Scene();
        faded.FinishScene(layer, Colors.White);
        writer.AddPage(layer, new Size(200, 60));
        writer.Finish();

        var texts = PdfStructure.Read(stream.ToArray()).PageTexts();
        Assert.Equal(3, texts.Count);
        Assert.Equal("First page", texts[0]);
        // Latin and CJK are set in fonts of their own: two pieces, in order.
        Assert.Equal("Hello world, 汉字排版测试.", texts[1].Replace("\n", "", StringComparison.Ordinal));
        Assert.Contains('\n', texts[1]);
        Assert.Equal("In a layer", texts[2]);
    }

    [Fact]
    public void What_a_page_cuts_out_of_something_taller_is_all_it_holds()
    {
        // Three lines of text, each recorded as a list of its own, as elements are; each page shows a third of them.
        var lines = new DisplayList[3];
        for (var i = 0; i < lines.Length; i++)
        {
            var recorder = new DrawingContext();
            var layout = new TextLayout(Layouts.Library) { MaxWidth = 184 };
            layout.SetText($"Line {i + 1}", new TextStyle(FontDescription.Default, 16, ""));
            layout.Draw(recorder, new Point(8, 8), Colors.Black);
            lines[i] = recorder.FinishDisplayList();
        }
        using var stream = new MemoryStream();
        var writer = new PdfWriter(stream);
        for (var page = 0; page < lines.Length; page++)
        {
            var context = new DrawingContext();
            using (context.PushClip(new Rect(10, 10, 180, 40)))
            {
                for (var i = 0; i < lines.Length; i++) context.DrawDisplayList(lines[i], Matrix3x2.CreateTranslation(10, 10 + ((i - page) * 40)));
            }
            var scene = new Scene();
            context.FinishScene(scene, Colors.White);
            writer.AddPage(scene, new Size(200, 60));
        }
        writer.Finish();

        Assert.Equal(["Line 1", "Line 2", "Line 3"], PdfStructure.Read(stream.ToArray()).PageTexts());
    }

    [Fact]
    public void Dates_are_written_with_their_offset()
    {
        Assert.Equal("D:20261215093005Z", PdfWriter.Date(new DateTimeOffset(2026, 12, 15, 9, 30, 5, TimeSpan.Zero)));
        Assert.Equal("D:19991231235959-05'30'", PdfWriter.Date(new DateTimeOffset(1999, 12, 31, 23, 59, 59, TimeSpan.FromMinutes(-330))));
    }

    [Fact]
    public void A_stream_that_cannot_seek_is_written_the_same()
    {
        var scene = ReferenceScenes.Get("everything_1x");
        using var forwardOnly = new ForwardOnlyStream();
        var writer = new PdfWriter(forwardOnly);
        writer.AddPage(scene.Record(), scene.Size);
        writer.Finish();
        Assert.Equal(Pdfs.Write(scene), forwardOnly.Written.ToArray());
    }

    [Fact]
    public void A_document_is_one_page_or_more_and_finished_once()
    {
        using var stream = new MemoryStream();
        var writer = new PdfWriter(stream);
        Assert.Throws<InvalidOperationException>(writer.Finish);
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AddPage(new Scene(), new Size(0, 10)));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AddPage(new Scene(), new Size(10, float.PositiveInfinity)));
        writer.AddPage(new Scene(), new Size(10, 10));
        writer.Finish();
        Assert.Throws<InvalidOperationException>(() => writer.AddPage(new Scene(), new Size(10, 10)));
        Assert.Throws<InvalidOperationException>(writer.Finish);
        // An empty scene is a blank page.
        PdfStructure.Read(stream.ToArray());
    }

    /// <summary>qpdf's own check of every reference scene's file, where qpdf is installed.</summary>
    [Fact]
    public void Qpdf_finds_nothing_wrong()
    {
        var qpdf = Tools.Find("qpdf");
        if (qpdf is null) Assert.Skip("qpdf isn't installed.");
        foreach (var scene in ReferenceScenes.All)
        {
            var path = System.IO.Path.Combine(Directory.CreateTempSubdirectory("cis-pdf-qpdf-").FullName, scene.Name + ".pdf");
            File.WriteAllBytes(path, Pdfs.Write(scene));
            var (exit, output) = Tools.Run(qpdf, "--check", path);
            Assert.True(exit == 0, $"qpdf --check {scene.Name}: {output}");
            Directory.Delete(System.IO.Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    private sealed class ForwardOnlyStream : Stream
    {
        public MemoryStream Written { get; } = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Written.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => Written.Write(buffer);

        protected override void Dispose(bool disposing)
        {
            if (disposing) Written.Dispose();
            base.Dispose(disposing);
        }
    }
}

/// <summary>Command-line tools a test uses where they are installed (poppler's, qpdf).</summary>
internal static class Tools
{
    /// <summary>The path of <paramref name="name"/> on the PATH or in Homebrew's directory; null when it isn't installed.</summary>
    public static string? Find(string name)
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator).Append("/opt/homebrew/bin").Append("/usr/local/bin");
        return directories.Select(d => System.IO.Path.Combine(d, name)).FirstOrDefault(File.Exists);
    }

    public static (int Exit, string Output) Run(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, output.Result + error.Result);
    }
}
