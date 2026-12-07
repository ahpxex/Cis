using Cis.Graphics;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// <see cref="Cis.Graphics.IGlyphTypeface"/> promises concurrent use: a render thread draws glyphs while the UI
/// thread lays out text with the same typeface, both filling its lazy caches.
/// </summary>
public sealed class ConcurrencyTests
{
    public static TheoryData<string> Fonts { get; } = new(TestFonts.All.Select(System.IO.Path.GetFileName)!);

    [Theory]
    [MemberData(nameof(Fonts))]
    public void A_fresh_typeface_answers_threads_racing_on_it_as_it_answers_one(string font)
    {
        var face = FontFile.Load(TestFonts.Font(font)).Faces[0];
        var variations = face.Axes.Select(a => new FontVariation(a.Tag, (a.Default + a.Maximum) / 2)).ToArray();
        var expected = Snapshot(new Typeface(face, variations), Enumerable.Range(0, face.GlyphCount));

        // Several rounds, each on a new typeface so its caches start empty, with threads released together.
        for (var round = 0; round < 4; round++)
        {
            var shared = new Typeface(face, variations);
            const int Threads = 8;
            using var start = new Barrier(Threads);
            var results = new GlyphAnswers[Threads][];
            var workers = Enumerable.Range(0, Threads).Select(t => new Thread(() =>
            {
                // Each thread walks the glyphs in its own order, so they collide on different entries and pages.
                var order = Enumerable.Range(0, face.GlyphCount).OrderBy(g => (g * (2 * t + 1) * 7919) % face.GlyphCount).ToList();
                start.SignalAndWait();
                var answers = Snapshot(shared, order);
                results[t] = [.. answers.OrderBy(a => a.Glyph)];
            })).ToList();
            workers.ForEach(w => w.Start());
            workers.ForEach(w => Assert.True(w.Join(TimeSpan.FromSeconds(60))));
            foreach (var result in results) Assert.Equal(expected, result);
        }
    }

    private readonly record struct GlyphAnswers(int Glyph, Rect Bounds, float Advance, string Outline);

    private static GlyphAnswers[] Snapshot(Typeface typeface, IEnumerable<int> glyphs) =>
        [.. glyphs.Select(g => new GlyphAnswers(g, typeface.GetGlyphBounds((ushort)g), typeface.GetAdvanceWidth((ushort)g), OutlineRecorder.Of(typeface, (ushort)g)))];
}
