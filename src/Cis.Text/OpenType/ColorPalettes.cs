namespace Cis.Text;

/// <summary>The <c>CPAL</c> table: palettes of sRGB colors with straight alpha that color glyphs refer to by index.</summary>
internal sealed class ColorPalettes
{
    private readonly FontBytes _cpal;
    private readonly long _records;

    public ColorPalettes(FontBytes cpal)
    {
        EntryCount = cpal.U16(2);
        PaletteCount = cpal.U16(4);
        var recordCount = cpal.U16(6);
        _records = cpal.U32(8);
        if (PaletteCount == 0) InvalidFontException.Throw("CPAL has no palettes.");
        cpal.CheckArray(12, PaletteCount, 2, "CPAL palette list");
        cpal.CheckArray(_records, recordCount, 4, "CPAL color records");
        for (var p = 0; p < PaletteCount; p++)
        {
            if (cpal.U16(12 + (2L * p)) + EntryCount > recordCount) InvalidFontException.Throw("A CPAL palette runs past the color records.");
        }
        _cpal = cpal;
    }

    /// <summary>The number of colors in each palette.</summary>
    public int EntryCount { get; }

    public int PaletteCount { get; }

    /// <summary>Entry <paramref name="entry"/> of palette <paramref name="palette"/> (both checked by the caller).</summary>
    public Color Get(int palette, int entry)
    {
        var at = _records + (4L * (_cpal.U16(12 + (2L * palette)) + entry));
        // Records are stored blue, green, red, alpha.
        return Color.FromRgba(_cpal.U8(at + 2), _cpal.U8(at + 1), _cpal.U8(at), _cpal.U8(at + 3));
    }
}
