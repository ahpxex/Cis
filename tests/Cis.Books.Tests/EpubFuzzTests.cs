using System.Diagnostics;
using System.Globalization;
using System.Text;
using Cis.Books.Epub;

namespace Cis.Books.Tests;

/// <summary>
/// Feeds damaged books to the reader: their XML mutated before they are packed (so the parsing of the container, the
/// package, the contents and the chapters is reached), and their archives' bytes changed or cut short. A book may be
/// refused, but only with <see cref="InvalidBookException"/>; one that opens must answer everything asked of it (its
/// metadata, the reading order, the contents, the cover, every file and chapter) the same way, within a time limit.
/// </summary>
/// <remarks>
/// Inputs are seeded, so a failure names the seed that reproduces it. Set <c>CIS_FUZZ_ITERATIONS</c> to run more
/// mutants than the default (for a long local run).
/// </remarks>
public sealed class EpubFuzzTests
{
    private const int DefaultIterations = 400;

    /// <summary>How long one input may take before it counts as a hang (generous: CI machines are slow).</summary>
    private static readonly TimeSpan s_inputTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Pieces of markup inserted, and values put in attributes: what makes parsers and resolvers go wrong.</summary>
    private static readonly string[] s_fragments =
    [
        "<", ">", "\"", "'", "&", "&amp;", "&#0;", "&#xD800;", "&#x10FFFF;", "&unknown;", "]]>", "<![CDATA[", "<!--", "-->",
        "\0", "\uFFFF", "\uD800", "é", "𝔘", "\u202E",
        """<item id="x" href="../../../../etc/passwd" media-type="application/xhtml+xml"/>""",
        """<item id="ch1" href="text/chapter2.xhtml" media-type="application/xhtml+xml"/>""",
        """<item id="cover-img" href="" media-type="image/png" properties="cover-image nav"/>""",
        """<itemref idref="ch1"/>""", """<itemref idref="nope" linear="no"/>""", """<itemref/>""",
        """<meta name="cover" content="nope"/>""", """<meta refines="#creator0" property="role">aut</meta>""",
        """<dc:creator>Someone</dc:creator>""", """<dc:title/>""",
        """<ol><li><a href="#">x</a><ol><li><span>y</span></li></ol></li></ol>""", """<li><a/></li>""",
        """<navPoint><content/></navPoint>""", """<navPoint><navPoint><navPoint/></navPoint></navPoint>""",
        """<!DOCTYPE x [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;">]>""", "&a;&b;",
        """<!DOCTYPE html SYSTEM "http://example.com/x.dtd">""", """<?xml-stylesheet href="x"?>""",
        """ xmlns="urn:other" """, """ xmlns:dc="urn:other" """, """ xml:lang="zz-Zzzz-001" """,
    ];

    private static readonly string[] s_values =
    [
        "", " ", "#", "#frag", "..", "../..", "../../../x", "/abs", "//host/x", "http://example.com/x", "file:///etc/passwd",
        "data:,x", "%2e%2e/%2e%2e/x", "%", "%zz", "a%00b", "C:\\x", "\\\\server\\x", "text/chapter1.xhtml#x#y",
        "text//chapter1.xhtml", "./text/./chapter1.xhtml", "ch1", "nav", "cover-image", "nav cover-image", "no", "yes",
        "application/xhtml+xml", "image/png", "application/x-dtbncx+xml", new string('a', 5000), "\t\n",
    ];

    public static TheoryData<bool> Versions { get; } = new(false, true);

    [Theory]
    [MemberData(nameof(Versions))]
    public void Books_with_mutated_markup_fail_only_with_InvalidBookException(bool epub2)
    {
        var iterations = Iterations();
        var opened = 0;
        for (var i = 0; i < iterations; i++)
        {
            var seed = (epub2 ? 0x20000 : 0x30000) + i;
            var random = new Random(seed);
            var description = new StringBuilder();
            var builder = Sample(epub2);
            builder.EditText = (path, text) =>
            {
                // Each file is changed with some chance; the package, which everything hangs off, most often.
                if (random.NextDouble() > (path.EndsWith(".opf", StringComparison.Ordinal) ? 0.6 : 0.25)) return text;
                var edits = random.Next(1, 4);
                for (var e = 0; e < edits; e++) text = MutateText(text, random, path, description);
                return text;
            };
            if (Exercise(builder.Build(), seed, description.ToString())) opened++;
        }
        // Most mutants should still open, or the fuzzer only ever tests refusing.
        Assert.True(opened >= iterations / 4, $"Only {opened} of {iterations} mutants opened; the fuzzer barely reaches past the package.");
    }

    [Fact]
    public void Books_with_damaged_archives_fail_only_with_InvalidBookException()
    {
        var original = Sample(epub2: false).Build();
        var iterations = Iterations();
        for (var i = 0; i < iterations; i++)
        {
            var seed = 0x40000 + i;
            var random = new Random(seed);
            byte[] mutant;
            string description;
            if (random.Next(4) == 0)
            {
                var length = random.Next(original.Length);
                mutant = original[..length];
                description = $"cut to {length} bytes";
            }
            else
            {
                mutant = (byte[])original.Clone();
                var changes = random.Next(1, 9);
                for (var c = 0; c < changes; c++) mutant[random.Next(mutant.Length)] = (byte)random.Next(256);
                description = $"{changes} bytes changed";
            }
            Exercise(mutant, seed, description);
        }
    }

    /// <summary>A book with a little of everything: chapters that link to each other, nested contents, a cover.</summary>
    private static EpubBuilder Sample(bool epub2)
    {
        var builder = new EpubBuilder
        {
            Epub2 = epub2,
            Description = "A book for <testing> & fuzzing.",
            Cover = ([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13], "image/png"),
        };
        builder.Authors.Add("Second Author");
        builder.Chapter("One", """<h1 id="one">One</h1><p>See <a href="chapter2.xhtml#two">two</a> and <img src="../images/cover.png" alt="cover"/>.</p>""")
            .Chapter("Two", """<h1 id="two">Two</h1><blockquote><p>Quoted <em>text</em>.</p></blockquote><ol><li>A</li><li>B</li></ol>""")
            .Chapter("Three", """<section><h2>Three</h2><p>Back to <a href="../text/chapter1.xhtml">one</a>.</p></section>""");
        return builder;
    }

    private static string MutateText(string text, Random random, string path, StringBuilder description)
    {
        if (text.Length == 0) return text;
        var at = random.Next(text.Length);
        var length = Math.Min(text.Length - at, random.Next(1, 40));
        switch (random.Next(5))
        {
            case 0:
                description.Append(CultureInfo.InvariantCulture, $"{path}: deleted {length} at {at}; ");
                return text.Remove(at, length);
            case 1:
                description.Append(CultureInfo.InvariantCulture, $"{path}: repeated {length} at {at}; ");
                return text.Insert(at, text.Substring(at, length));
            case 2:
                {
                    var fragment = s_fragments[random.Next(s_fragments.Length)];
                    description.Append(CultureInfo.InvariantCulture, $"{path}: inserted {fragment} at {at}; ");
                    return text.Insert(at, fragment);
                }
            case 3:
                {
                    // An attribute's value replaced.
                    var quote = text.IndexOf("=\"", at, StringComparison.Ordinal);
                    if (quote < 0) return text;
                    var end = text.IndexOf('"', quote + 2);
                    if (end < 0) return text;
                    var value = s_values[random.Next(s_values.Length)];
                    description.Append(CultureInfo.InvariantCulture, $"{path}: attribute at {quote} set to {value}; ");
                    return string.Concat(text.AsSpan(0, quote + 2), value.Replace("\"", "&quot;", StringComparison.Ordinal), text.AsSpan(end));
                }
            default:
                {
                    // A stretch nested many times over (start tags only, so the depth grows).
                    var open = text.IndexOf('<', at);
                    if (open < 0 || open + 1 >= text.Length || !char.IsLetter(text[open + 1])) return text;
                    var close = text.IndexOf('>', open);
                    if (close < 0) return text;
                    var times = random.Next(2, 400);
                    description.Append(CultureInfo.InvariantCulture, $"{path}: tag at {open} repeated {times} times; ");
                    var tag = text.Substring(open, close - open + 1).Replace("/>", ">", StringComparison.Ordinal);
                    return text.Insert(open, string.Concat(Enumerable.Repeat(tag, times)));
                }
        }
    }

    /// <summary>
    /// Opens the book and asks it everything; true if it opened. Anything thrown other than
    /// <see cref="InvalidBookException"/>, or taking too long, fails the test.
    /// </summary>
    private static bool Exercise(byte[] data, int seed, string description)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            using var book = EpubBook.Open(new MemoryStream(data));
            _ = book.Metadata.Title.Length + book.Metadata.Authors.Length;
            foreach (var item in book.Manifest.Values)
            {
                if (!book.Contains(item.Path)) continue;
                Survive(() => book.ReadBytes(item.Path, 1 << 20));
            }
            foreach (var spine in book.Spine)
            {
                Survive(() =>
                {
                    var document = book.LoadXml(spine.Item.Path);
                    foreach (var element in document.Descendants())
                    {
                        if ((string?)element.Attribute("href") is { } href) _ = book.Contains(EpubBook.ResolvePath(spine.Item.Path, href));
                    }
                });
            }
            Walk(book, book.Toc);
            if (book.Cover is { } cover && book.Contains(cover.Path)) Survive(() => book.ReadBytes(cover.Path, 1 << 20));
            return true;
        }
        catch (InvalidBookException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Assert.Fail($"Seed {seed} ({description}) threw {ex.GetType().Name}: {ex}");
            return false;
        }
        finally
        {
            Assert.True(clock.Elapsed < s_inputTimeout, $"Seed {seed} ({description}) took {clock.Elapsed.TotalSeconds:F1} s.");
        }
    }

    private static void Walk(EpubBook book, IEnumerable<TocEntry> entries)
    {
        foreach (var entry in entries)
        {
            _ = entry.Title.Length + (entry.Fragment?.Length ?? 0);
            _ = book.ItemAt(entry.Path);
            Walk(book, entry.Children);
        }
    }

    /// <summary>Runs a query that may refuse a damaged file, as the reader allows.</summary>
    private static void Survive(Action query)
    {
        try
        {
            query();
        }
        catch (InvalidBookException)
        {
        }
    }

    private static int Iterations() =>
        int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_ITERATIONS"), CultureInfo.InvariantCulture, out var n) ? n : DefaultIterations;
}
