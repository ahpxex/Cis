using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using Cis.Graphics;

namespace Cis.Generators;

/// <summary>
/// Writes <c>samples/Cis.Books/walk.epub</c>, the book the books app's walk script reads: an EPUB 3 of a few short
/// chapters written for it (so it can be checked in and shared freely), with a cover, a table of contents, a link
/// between chapters and a list. The archive is the same byte for byte each time it is written.
/// </summary>
internal static class WalkBook
{
    public const string Title = "The Lamplighter's Almanac";

    private static readonly DateTimeOffset s_stamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        var path = Sources.InRepository("samples/Cis.Books/walk.epub");
        var bytes = Build();
        File.WriteAllBytes(path, bytes);
        return $"wrote {path} ({bytes.Length} bytes, {s_chapters.Length} chapters)";
    }

    private static byte[] Build()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            // The mimetype comes first, stored, as EPUB requires.
            Add(zip, "mimetype", "application/epub+zip"u8.ToArray(), CompressionLevel.NoCompression);
            Add(zip, "META-INF/container.xml", Text("""
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/package.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """));
            Add(zip, "OEBPS/package.opf", Text(Package()));
            Add(zip, "OEBPS/nav.xhtml", Text(Navigation()));
            Add(zip, "OEBPS/style.css", Text("""
                h1 { text-align: center; margin-bottom: 1.5em; }
                p.epigraph { font-style: italic; text-align: center; }
                """));
            Add(zip, "OEBPS/cover.png", Cover());
            for (var i = 0; i < s_chapters.Length; i++) Add(zip, $"OEBPS/chapter{i + 1}.xhtml", Text(Chapter(s_chapters[i])));
        }
        return stream.ToArray();
    }

    private static void Add(ZipArchive zip, string name, byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = zip.CreateEntry(name, level);
        entry.LastWriteTime = s_stamp;
        using var output = entry.Open();
        output.Write(data);
    }

    private static byte[] Text(string text) => new UTF8Encoding(false).GetBytes(text.ReplaceLineEndings("\n"));

    private static string Package()
    {
        var manifest = new StringBuilder();
        var spine = new StringBuilder();
        for (var i = 1; i <= s_chapters.Length; i++)
        {
            manifest.Append(CultureInfo.InvariantCulture, $"""    <item id="c{i}" href="chapter{i}.xhtml" media-type="application/xhtml+xml"/>""").Append('\n');
            spine.Append(CultureInfo.InvariantCulture, $"""    <itemref idref="c{i}"/>""").Append('\n');
        }
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id" xml:lang="en">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="id">urn:uuid:7c1b2f8e-3a4d-4e55-9b61-2f0c8d4a9e17</dc:identifier>
                <dc:title>{Escape(Title)}</dc:title>
                <dc:creator>Cis Samples</dc:creator>
                <dc:language>en</dc:language>
                <dc:description>Four short chapters about a lamplighter's year, written for the books app's walk script.</dc:description>
                <meta property="dcterms:modified">2026-01-01T00:00:00Z</meta>
                <meta name="cover" content="cover"/>
              </metadata>
              <manifest>
                <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="style" href="style.css" media-type="text/css"/>
                <item id="cover" href="cover.png" media-type="image/png" properties="cover-image"/>
            {manifest}  </manifest>
              <spine>
            {spine}  </spine>
            </package>
            """;
    }

    private static string Navigation()
    {
        var items = new StringBuilder();
        for (var i = 0; i < s_chapters.Length; i++)
            items.Append(CultureInfo.InvariantCulture, $"""      <li><a href="chapter{i + 1}.xhtml">{Escape(s_chapters[i].Title)}</a></li>""").Append('\n');
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="en">
            <head><title>Contents</title></head>
            <body>
              <nav epub:type="toc"><h1>Contents</h1>
                <ol>
            {items}    </ol>
              </nav>
            </body>
            </html>
            """;
    }

    private static string Chapter((string Title, string Body) chapter) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
        <head><title>{Escape(chapter.Title)}</title><link rel="stylesheet" href="style.css" type="text/css"/></head>
        <body>
        <h1>{Escape(chapter.Title)}</h1>
        {chapter.Body}
        </body>
        </html>
        """;

    private static string Escape(string text) => SecurityElement.Escape(text);

    /// <summary>A night sky darkening downward, and a lamp: drawn here, so the book needs no picture from elsewhere.</summary>
    private static byte[] Cover()
    {
        const int Width = 600, Height = 900;
        var rgba = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var t = y / (float)Height;
                float r = 30 - (18 * t), g = 52 - (30 * t), b = 96 - (50 * t);
                // The lamp's glow, then its flame.
                var dx = x - 300f;
                var dy = y - 380f;
                var distance = MathF.Sqrt((dx * dx) + (dy * dy));
                var glow = MathF.Max(0, 1 - (distance / 260));
                glow *= glow;
                r += (255 - r) * glow * 0.8f;
                g += (196 - g) * glow * 0.8f;
                b += (92 - b) * glow * 0.8f;
                if (distance < 46)
                {
                    (r, g, b) = (255, 232, 160);
                }
                // The post under it.
                if (MathF.Abs(dx) < 9 && y > 430 && y < 820) (r, g, b) = (18, 20, 28);
                if (MathF.Abs(dx) < 40 && y >= 820 && y < 840) (r, g, b) = (18, 20, 28);
                var i = ((y * Width) + x) * 4;
                rgba[i] = (byte)r;
                rgba[i + 1] = (byte)g;
                rgba[i + 2] = (byte)b;
                rgba[i + 3] = 255;
            }
        }
        return PngEncoder.Encode(Width, Height, rgba, CompressionLevel.SmallestSize);
    }

    private static readonly (string Title, string Body)[] s_chapters =
    [
        ("Winter", """
            <p class="epigraph">Every lamp is a small promise that the street will still be there in the morning.</p>
            <p>The lamplighter of Harrow Lane began his round at four o'clock in the deep of winter, when the light went out of the sky before the shops had shut. He carried a ladder over one shoulder and a long brass pole over the other, and he walked the same way every evening: down the hill, along the river, up past the chapel and home by the baker's, where the last loaves were always cooling in the window.</p>
            <p>There were forty-one lamps on the round. He knew each of them the way a shepherd knows his flock. The third one by the river smoked if the wick was trimmed too short. The one outside the chapel leaned a little to the east, and had done so for as long as anyone remembered. The lamp at the top of the hill was the oldest, and its glass had a ripple in it that threw a wavering shadow across the cobbles.</p>
            <p>Children followed him on the first cold evenings of the year. They counted the lamps as they came alight, and argued about the number, and were always wrong. He never corrected them. Counting, he thought, was a way of keeping company with the dark, and a wrong count kept company as well as a right one.</p>
            <p>On the shortest day he lit the lamps at half past three and put them out again at nine the next morning, and in between he slept very little. The snow came in January. It lay on the tops of the lanterns like small white hats, and he brushed each one clean before he opened its door, because a lamp in a hat gives a sulky sort of light.</p>
            <p>If you want to know why the lamps matter so much, you may read ahead to <a href="chapter3.xhtml#lamps">what the old lamps were made of</a>, though the lamplighter himself would tell you to take the year in order.</p>
            """),
        ("Spring", """
            <p>Spring came slowly to Harrow Lane. The evenings stretched out a minute at a time, and every week the lamplighter started his round a little later, until one evening in April he found that he could walk the whole way without his lantern and still see the cracks between the stones.</p>
            <p>This was the season for mending. He kept a list in the back of his almanac, written in pencil and rubbed out and written again:</p>
            <ul>
              <li>the hinge on the lamp by the ferry steps, which squealed;</li>
              <li>a pane on the chapel lamp, cracked by a thrown stone;</li>
              <li>new wicks for all of them, cut from the good cotton;</li>
              <li>paint for the posts, green, as the council insisted.</li>
            </ul>
            <p>He did the mending in the mornings, when the light was good and the street was quiet. People stopped to talk to him while he worked. The baker told him about the price of flour, and the ferryman told him about the river, and the schoolmistress asked him, every year, whether he had ever thought of writing his almanac down properly so that it could be printed and sold. He always said that he would think about it.</p>
            <p>In May the swifts came back and screamed around the chapel tower in the long blue evenings. He lit the lamps at nine now, and the first stars came out with them, and it seemed to him that the lamps and the stars were having a quiet conversation over the roofs of the town.</p>
            """),
        ("Summer", """
            <p id="lamps">The old lamps were made of iron, brass and glass, and they were made to last. The iron came from a foundry upriver that had closed long ago; the brass was polished by the lamplighter every summer until it shone; and the glass was blown by hand, which is why no two panes were quite alike.</p>
            <p>Summer was the easiest season and the strangest. The nights were so short that the lamps were hardly worth lighting, and yet he lit them, because the town expected it. Lovers walked under them. Old men played cards beneath the one by the ferry steps until the moths drove them indoors. Once, on the warmest night of the year, he found a fox asleep at the foot of the lamp on the hill, curled up in the pool of light as if it were the hearth of a house.</p>
            <p>He liked to sit on the chapel wall after his round and watch the river go by. The water took the lamplight and broke it into a hundred pieces and carried them away downstream, and the lamps went on making more, as if they had an endless supply. He thought that this was a good way to be: to give away light without running out of it.</p>
            <p>In August a man from the council came to measure the lamps. He wrote numbers in a small black book and asked how much oil they burned and how many hours the lamplighter worked. He was polite and he did not say why he wanted to know. The lamplighter answered every question, and after the man had gone, he sat for a long time on the chapel wall without watching the river at all.</p>
            """),
        ("Autumn", """
            <p>In autumn the council's letter came. The town would have electric lamps by the spring: tall grey posts with switches in a box by the town hall, so that one clerk could light the whole of Harrow Lane at once by turning a handle.</p>
            <p>The lamplighter read the letter twice, folded it, and put it in the back of his almanac with the list of mending. Then he went out on his round as usual, because it was four o'clock and the dark was coming, and the dark does not read letters.</p>
            <p>The children followed him again that year. They counted the lamps and argued about the number, and this time he told them: forty-one. They were astonished, and then delighted, and then they asked him to tell them about each one, and so he did, all the way down the hill and along the river and up past the chapel to the baker's door.</p>
            <p>On the last evening of the old lamps he took the schoolmistress's advice at last. He sat at his kitchen table with the almanac open in front of him, and he began to write it down properly: the smoking wick by the river, the lamp that leaned to the east, the ripple in the glass at the top of the hill, the fox asleep in the light. He wrote until the oil in his own lamp ran low, and then he trimmed the wick, and went on writing.</p>
            <p class="epigraph">The end.</p>
            """),
    ];
}
