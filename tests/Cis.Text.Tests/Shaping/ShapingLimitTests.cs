using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// The limits that stop a font from multiplying glyphs without end: where shaping stops depends on the text alone, not
/// on what the same shaper shaped before.
/// </summary>
public class ShapingLimitTests
{
    // AatTest-Morx.ttf has insertions that don't advance, and so repeat until a limit stops them; with this text, the
    // length limit. The subtable that runs into it then leaves the text as it found it. (HarfBuzz goes past the limit,
    // up to the room it happened to allocate: 68223 glyphs.)
    private const string Runaway = "cdefghijklmnopqrstuvwxyz Wave AVATAR eat bet nmnmu";

    [Fact]
    public void A_runaway_font_stops_at_the_length_limit_however_much_room_earlier_text_made()
    {
        var typeface = new Typeface(FontFile.Load(File.ReadAllBytes(TestFonts.Font("AatTest-Morx.ttf"))).Faces[0]);
        var limit = GlyphBuffer.MaxLengthFor(Runaway.Length);

        var fresh = new TextShaper();
        fresh.Shape(typeface, Runaway, 0, Runaway.Length, Script.Latin, TextDirection.LeftToRight, default, []);
        var expected = fresh.Glyphs.ToArray();
        // Stopped by the length limit, not the operation budget: the subtable's output is gone, not cut short.
        Assert.InRange(expected.Length, 1, 2 * Runaway.Length);

        // A text long enough that its own limit lets the buffer grow far past the runaway's.
        var used = new TextShaper();
        var longText = new string('a', 2 * limit);
        used.Shape(typeface, longText, 0, longText.Length, Script.Latin, TextDirection.LeftToRight, default, []);
        used.Shape(typeface, Runaway, 0, Runaway.Length, Script.Latin, TextDirection.LeftToRight, default, []);
        Assert.Equal(expected, used.Glyphs.ToArray());
    }
}
