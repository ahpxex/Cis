using System.Buffers.Binary;
using System.Diagnostics;

namespace Cis.Text.Tests;

/// <summary>
/// Structures that many records may share by offset, which a reader must not process once per reference: a few
/// hundred kilobytes would otherwise cost billions of steps. Each test builds such data by hand and requires it to
/// load quickly.
/// </summary>
/// <remarks>
/// The limit tells work bounded by a budget (a few hundred milliseconds unoptimized) from work per reference (minutes),
/// but it is wall-clock time: beside other test assemblies on a busy machine the bounded work took over two seconds, so
/// these run with the timed tests.
/// </remarks>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public sealed class AmplificationTests
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(2);

    [Fact]
    public void Variation_data_shared_by_every_entry_is_checked_once()
    {
        // 65535 entries all pointing at one data set with 65535 region indices: 4 billion checks if done per entry.
        var count = 65535;
        var regionList = 8 + (4 * count);
        var regions = count;
        var data = regionList + 4 + (6 * regions);
        var store = new byte[data + 6 + (2 * regions)];
        BinaryPrimitives.WriteUInt16BigEndian(store, 1);
        BinaryPrimitives.WriteUInt32BigEndian(store.AsSpan(2), (uint)regionList);
        BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(6), (ushort)count);
        for (var i = 0; i < count; i++) BinaryPrimitives.WriteUInt32BigEndian(store.AsSpan(8 + (4 * i)), (uint)data);
        BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(regionList), 1);
        BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(regionList + 2), (ushort)regions);
        // Item count 0, no word deltas, and every region index 0 (already zero).
        BinaryPrimitives.WriteUInt16BigEndian(store.AsSpan(data + 4), (ushort)regions);

        var watch = Stopwatch.StartNew();
        var parsed = new ItemVariationStore(new FontBytes(store), axisCount: 1);
        Assert.True(watch.Elapsed < s_limit, $"Loading took {watch.Elapsed}.");
        Assert.Equal(count, parsed.DataCount);
        Assert.Equal(regions, parsed.RegionIndices(count - 1).Length);
    }

    [Fact]
    public void A_private_dict_shared_by_every_font_dict_is_parsed_once()
    {
        // 4096 font dicts all naming one 200 KB private dict: 400 million entries if each parsed it again.
        var font = SfntBuilder.Build(SfntBuilder.MinimalTables(glyphCount: 1, ("CFF2", Cff2WithSharedPrivate(fontDicts: 4096, privateSize: 200_000))));
        var watch = Stopwatch.StartNew();
        var face = FontFile.Load(font).Faces[0];
        Assert.True(watch.Elapsed < s_limit, $"Loading took {watch.Elapsed}.");
        Assert.False(new Typeface(face).TryGetGlyphOutline(0, new OutlineRecorder()));
    }

    [Fact]
    public void Many_small_kerning_subtables_cannot_allocate_far_more_than_the_table()
    {
        // 20000 format 3 subtables of 16 bytes, each of which may kern every glyph: collecting each one's glyphs page
        // by page would allocate some 400 MB for a 320 KB table.
        const int Count = 20000, Size = 16;
        var table = new byte[8 + (Count * Size)];
        BinaryPrimitives.WriteUInt16BigEndian(table, 1);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4), Count);
        for (var i = 0; i < Count; i++)
        {
            var at = table.AsSpan(8 + (i * Size));
            BinaryPrimitives.WriteUInt32BigEndian(at, Size);
            at[5] = 3;
            BinaryPrimitives.WriteUInt16BigEndian(at[8..], 1);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        var kerning = KerningTable.Read(new FontBytes(table), numGlyphs: 65535);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Null(kerning);
        Assert.True(allocated < 80L * table.Length, $"Reading allocated {allocated} bytes for a {table.Length}-byte table.");

        // A few such subtables are well within the budget.
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4), 4);
        Assert.NotNull(KerningTable.Read(new FontBytes(table.AsMemory(0, 8 + (4 * Size))), numGlyphs: 65535));
    }

    [Fact]
    public void Lookup_segments_sharing_one_array_are_not_checked_glyph_by_glyph_without_bound()
    {
        // An ankr whose lookup has some 10900 segments each covering every glyph, all pointing at one array of 65535
        // values: checking each glyph's anchors segment by segment would take 700 million steps for 200 KB.
        var lookup = SharedSegmentsLookup(out var count);
        var anchorData = 12 + lookup.Length;
        var ankr = new byte[anchorData + 4];
        BinaryPrimitives.WriteUInt32BigEndian(ankr.AsSpan(4), 12);
        BinaryPrimitives.WriteUInt32BigEndian(ankr.AsSpan(8), (uint)anchorData);
        lookup.CopyTo(ankr, 12);

        var watch = Stopwatch.StartNew();
        var anchors = AnchorTable.Read(new FontBytes(ankr), numGlyphs: 65535);
        Assert.True(watch.Elapsed < s_limit, $"Reading {count} segments took {watch.Elapsed}.");
        Assert.Null(anchors);
    }

    [Fact]
    public void Glyphs_starting_a_state_machine_are_not_collected_glyph_by_glyph_without_bound()
    {
        // A kerx state machine whose class lookup is the same: collecting the glyphs that can start it would check
        // every glyph's class once per segment.
        var lookup = SharedSegmentsLookup(out _);
        const int Header = 8 + 12, Machine = 16 + 4, Classes = 5;
        var states = Machine + lookup.Length;
        var entries = states + (2 * 2 * Classes);
        var length = entries + 6;
        var kerx = new byte[Header + length];
        var s = kerx.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(s, 2);
        BinaryPrimitives.WriteUInt32BigEndian(s[4..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(s[8..], (uint)(12 + length));
        BinaryPrimitives.WriteUInt32BigEndian(s[12..], 1);
        var machine = s[Header..];
        BinaryPrimitives.WriteUInt32BigEndian(machine, Classes);
        BinaryPrimitives.WriteUInt32BigEndian(machine[4..], Machine);
        BinaryPrimitives.WriteUInt32BigEndian(machine[8..], (uint)states);
        BinaryPrimitives.WriteUInt32BigEndian(machine[12..], (uint)entries);
        BinaryPrimitives.WriteUInt32BigEndian(machine[16..], (uint)length);
        lookup.CopyTo(machine[Machine..]);
        // Every state goes to entry 0, which stays in the start state and does nothing.
        BinaryPrimitives.WriteUInt16BigEndian(machine[(entries + 4)..], 0xFFFF);

        var watch = Stopwatch.StartNew();
        var table = KerningTable.ReadExtended(new FontBytes(kerx), numGlyphs: 65535);
        Assert.True(watch.Elapsed < s_limit, $"Reading took {watch.Elapsed}.");
        Assert.Null(table);
    }

    [Fact]
    public void Contextual_substitution_lookups_sharing_one_lookup_are_not_checked_without_bound()
    {
        // A morx contextual subtable whose one entry names lookup 65534, so that all 65535 lookups must be there, and
        // every one is the same lookup of some 10900 segments: checking each would take 700 million steps for 460 KB.
        var lookup = SharedSegmentsLookup(out _);
        const int Lookups = 65535;
        const int Header = 8 + 16 + 12, Machine = 16 + 4, ClassLookup = 8, Classes = 4;
        var states = Machine + ClassLookup;
        var entries = states + (2 * 2 * Classes);
        var substitutions = entries + 8;
        var shared = substitutions + (4 * Lookups);
        var length = shared + lookup.Length;
        var morx = new byte[Header + length];
        var s = morx.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(s, 2);
        BinaryPrimitives.WriteUInt32BigEndian(s[4..], 1);
        // The chain: default flags, length, no features, one subtable.
        BinaryPrimitives.WriteUInt32BigEndian(s[8..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(s[12..], (uint)(16 + 12 + length));
        BinaryPrimitives.WriteUInt32BigEndian(s[20..], 1);
        // The subtable: length, contextual, flags.
        BinaryPrimitives.WriteUInt32BigEndian(s[24..], (uint)(12 + length));
        BinaryPrimitives.WriteUInt32BigEndian(s[28..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(s[32..], 1);
        var machine = s[Header..];
        BinaryPrimitives.WriteUInt32BigEndian(machine, Classes);
        BinaryPrimitives.WriteUInt32BigEndian(machine[4..], Machine);
        BinaryPrimitives.WriteUInt32BigEndian(machine[8..], (uint)states);
        BinaryPrimitives.WriteUInt32BigEndian(machine[12..], (uint)entries);
        BinaryPrimitives.WriteUInt32BigEndian(machine[16..], (uint)substitutions);
        // A format 8 class lookup of one glyph.
        BinaryPrimitives.WriteUInt16BigEndian(machine[Machine..], 8);
        BinaryPrimitives.WriteUInt16BigEndian(machine[(Machine + 4)..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(machine[(Machine + 6)..], 1);
        // Every state goes to entry 0, which substitutes the marked glyph by the last lookup.
        BinaryPrimitives.WriteUInt16BigEndian(machine[(entries + 4)..], Lookups - 1);
        BinaryPrimitives.WriteUInt16BigEndian(machine[(entries + 6)..], 0xFFFF);
        for (var i = 0; i < Lookups; i++) BinaryPrimitives.WriteUInt32BigEndian(machine[(substitutions + (4 * i))..], (uint)(shared - substitutions));
        lookup.CopyTo(machine[shared..]);

        var watch = Stopwatch.StartNew();
        var table = MetamorphosisTable.Read(new FontBytes(morx), extended: true, numGlyphs: 65535);
        Assert.True(watch.Elapsed < s_limit, $"Reading took {watch.Elapsed}.");
        Assert.Null(table);
    }

    [Fact]
    public void Many_small_metamorphosis_subtables_cannot_allocate_far_more_than_the_table()
    {
        // 20000 glyph-for-glyph subtables of 36 bytes, each substituting every glyph: the glyphs that start each one
        // would allocate some 50 MB for a 720 KB table if their sets weren't bounded by the table's size.
        const int Count = 20000, Size = 36;
        var morx = new byte[8 + 16 + (Count * Size)];
        var s = morx.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(s, 2);
        BinaryPrimitives.WriteUInt32BigEndian(s[4..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(s[8..], 1);
        BinaryPrimitives.WriteUInt32BigEndian(s[12..], (uint)(16 + (Count * Size)));
        BinaryPrimitives.WriteUInt32BigEndian(s[20..], Count);
        for (var i = 0; i < Count; i++)
        {
            var at = s[(24 + (i * Size))..];
            BinaryPrimitives.WriteUInt32BigEndian(at, Size);
            BinaryPrimitives.WriteUInt32BigEndian(at[4..], 4);
            BinaryPrimitives.WriteUInt32BigEndian(at[8..], 1);
            // A format 2 lookup with one segment, glyphs 0 to 65534, and the terminating one.
            var lookup = at[12..];
            BinaryPrimitives.WriteUInt16BigEndian(lookup, 2);
            BinaryPrimitives.WriteUInt16BigEndian(lookup[2..], 6);
            BinaryPrimitives.WriteUInt16BigEndian(lookup[4..], 2);
            BinaryPrimitives.WriteUInt16BigEndian(lookup[12..], 65534);
            BinaryPrimitives.WriteUInt16BigEndian(lookup[16..], 1);
            BinaryPrimitives.WriteUInt32BigEndian(lookup[18..], 0xFFFFFFFF);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        var table = MetamorphosisTable.Read(new FontBytes(morx), extended: true, numGlyphs: 65535);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Null(table);
        Assert.True(allocated < 80L * morx.Length, $"Reading allocated {allocated} bytes for a {morx.Length}-byte table.");

        // A few such subtables are well within the budget, and substitute every glyph.
        BinaryPrimitives.WriteUInt32BigEndian(s[12..], 16 + (4 * Size));
        BinaryPrimitives.WriteUInt32BigEndian(s[20..], 4);
        var few = MetamorphosisTable.Read(new FontBytes(morx.AsMemory(0, 8 + 16 + (4 * Size))), extended: true, numGlyphs: 65535);
        Assert.NotNull(few);
        Assert.True(few.Chains[0].Subtables[3].FirstSet.Contains(65534));
    }

    /// <summary>
    /// A format 4 lookup of 16-bit values with as many segments as 16-bit offsets allow, each covering glyphs 0 to
    /// 65534 with the one array of zeros after them.
    /// </summary>
    private static byte[] SharedSegmentsLookup(out int count)
    {
        count = (0xFFFF - 12 - 6) / 6;
        var array = 12 + (6 * (count + 1));
        var lookup = new byte[array + (2 * 65535)];
        var s = lookup.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(s, 4);
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], 6);
        BinaryPrimitives.WriteUInt16BigEndian(s[4..], (ushort)(count + 1));
        for (var i = 0; i < count; i++)
        {
            var unit = s[(12 + (6 * i))..];
            BinaryPrimitives.WriteUInt16BigEndian(unit, 65534);
            BinaryPrimitives.WriteUInt16BigEndian(unit[2..], 0);
            BinaryPrimitives.WriteUInt16BigEndian(unit[4..], (ushort)array);
        }
        // The terminating segment.
        BinaryPrimitives.WriteUInt32BigEndian(s[(12 + (6 * count))..], 0xFFFFFFFF);
        return lookup;
    }

    [Fact]
    public void Character_map_records_sharing_one_variation_subtable_are_not_checked_without_bound()
    {
        // 65535 records all naming one format 14 subtable of 100000 selector records: 6.5 billion checks if each
        // record's subtable were checked in full.
        const int Records = 65535;
        var variations = VariationSubtable(selectors: 100000);
        var cmap = new byte[4 + (8 * Records) + variations.Length];
        BinaryPrimitives.WriteUInt16BigEndian(cmap.AsSpan(2), Records);
        for (var i = 0; i < Records; i++)
        {
            // Platform 0, encoding 5: variation sequences.
            BinaryPrimitives.WriteUInt16BigEndian(cmap.AsSpan(4 + (8 * i) + 2), 5);
            BinaryPrimitives.WriteUInt32BigEndian(cmap.AsSpan(4 + (8 * i) + 4), (uint)(4 + (8 * Records)));
        }
        variations.CopyTo(cmap.AsSpan(4 + (8 * Records)));

        var watch = Stopwatch.StartNew();
        var map = new CharacterMap(new FontBytes(cmap), glyphCount: 2, default);
        Assert.True(watch.Elapsed < s_limit, $"Loading took {watch.Elapsed}.");
        // Past the budget the table is dropped, as HarfBuzz drops a table its sanitizer gives up on.
        Assert.False(map.TryMapVariation(0x41, 0xFE00, out _));

        // The same subtable named once is within the budget, and read.
        var once = new byte[12 + variations.Length];
        BinaryPrimitives.WriteUInt16BigEndian(once.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(once.AsSpan(6), 5);
        BinaryPrimitives.WriteUInt32BigEndian(once.AsSpan(8), 12);
        variations.CopyTo(once.AsSpan(12));
        Assert.True(new CharacterMap(new FontBytes(once), glyphCount: 2, default).TryMapVariation(0x41, 0xFE00, out var glyph));
        Assert.Equal(1, glyph);
    }

    /// <summary>
    /// A format 14 subtable whose selector records are 0, 1, 2 and so on, without variants but for U+FE00's, which
    /// gives U+0041 glyph 1.
    /// </summary>
    private static byte[] VariationSubtable(int selectors)
    {
        var list = 10 + (11 * selectors);
        var table = new byte[list + 4 + 5];
        BinaryPrimitives.WriteUInt16BigEndian(table, 14);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(2), (uint)table.Length);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(6), (uint)selectors);
        for (var i = 0; i < selectors; i++)
        {
            var record = table.AsSpan(10 + (11 * i));
            record[0] = (byte)(i >> 16);
            record[1] = (byte)(i >> 8);
            record[2] = (byte)i;
            if (i == 0xFE00) BinaryPrimitives.WriteUInt32BigEndian(record[7..], (uint)list);
        }
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(list), 1);
        table[list + 6] = 0x41;
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(list + 7), 1);
        return table;
    }

    [Fact]
    public void A_glyph_set_shares_the_pages_a_range_covers()
    {
        var set = new GlyphSet();
        Assert.True(set.IsEmpty);
        Assert.Equal(0, set.Cost);
        set.AddRange(0, 65534);
        Assert.False(set.IsEmpty);
        // The directory and the one partial page at the end; the 255 full pages are shared.
        Assert.True(set.Cost < 300, $"The set cost {set.Cost} words.");
        Assert.True(set.Contains(0) && set.Contains(256) && set.Contains(65534));
        Assert.False(set.Contains(65535) || set.Contains(-1) || set.Contains(65536));

        // Adding into a shared full page writes nothing, so another set's page stays full.
        var other = new GlyphSet();
        other.AddRange(512, 767);
        set.Add(600);
        Assert.True(other.Contains(600) && other.Contains(767) && !other.Contains(768));
        var sparse = new GlyphSet();
        sparse.AddRange(10, 20);
        sparse.Add(300);
        Assert.True(sparse.Contains(10) && sparse.Contains(20) && sparse.Contains(300));
        Assert.False(sparse.Contains(9) || sparse.Contains(21) || sparse.Contains(299));
    }

    [Fact]
    public void Color_bitmap_strikes_naming_every_glyph_over_shared_images_are_rejected()
    {
        // 13000 strikes, each one index subtable of 20 bytes (format 2: images of one size) for all 65535 glyphs, all
        // over the same 650 KB of images: 850 million records in a 1.6 MB font, each to be found and bounded.
        var font = CbdtStrikes(_ => 10);
        var watch = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load(font));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(watch.Elapsed < s_limit, $"Loading took {watch.Elapsed}.");
        Assert.True(allocated < 4L * font.Length, $"Loading allocated {allocated} bytes for a {font.Length}-byte font.");
        Assert.Equal("The CBDT images of the CBLC's ranges of images of one size overlap.", error.Message);
    }

    [Fact]
    public void A_bitmap_glyph_costs_its_records_not_the_strikes_that_lack_it()
    {
        // The same 13000 strikes of 255 sizes, only the first of which has images: drawing and bounding a glyph would
        // look in each of the 255 read, 17 million lookups for all of them; it looks in the one that has it.
        var font = CbdtStrikes(i => i == 0 ? 10 : 0);
        var watch = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var typeface = new Typeface(FontFile.Load(font).Faces[0]);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var loaded = watch.Elapsed;
        // What it keeps of each glyph's strikes is a byte for each record: proportional to the font, not to the 850
        // million records it would name over shared images.
        Assert.True(allocated < 4L * font.Length, $"Loading allocated {allocated} bytes for a {font.Length}-byte font.");
        var bounds = Rect.Empty;
        for (var g = 0; g < 65535; g++) bounds = bounds.Union(typeface.GetGlyphBounds((ushort)g));
        var recorder = new PaintRecorder();
        for (var g = 0; g < 65535; g += 7) Assert.True(typeface.TryGetColorGlyph((ushort)g, 9.5f, recorder));
        Assert.True(watch.Elapsed < s_limit, $"Loading took {loaded}, then bounding and drawing every glyph {watch.Elapsed - loaded}.");
        // Every glyph is a color one, its images lying where the one strike with images, at 1 pixel per em, puts them.
        Assert.True(typeface.IsColorGlyph(0) && typeface.IsColorGlyph(65534));
        Assert.Equal(Rect.FromLTRB(0, 0, 1000, 2000), bounds);
        // None decodes, and there are no outlines: nothing is drawn.
        Assert.Empty(recorder.Lines);
    }

    /// <summary>
    /// A font of 65535 glyphs whose CBLC has 13000 strikes, of sizes 1 to 255 in turn, each one index subtable of format
    /// 2 for every glyph, with images of <paramref name="imageSize"/> bytes for each strike (none for 0), all over the
    /// same images in CBDT: small metrics of 1 by 2 pixels, then one byte of data, which is no PNG.
    /// </summary>
    private static byte[] CbdtStrikes(Func<int, int> imageSize)
    {
        const int Glyphs = 65535, Strikes = 13000, Size = 10;
        var cbdt = new byte[4 + (Glyphs * Size)];
        BinaryPrimitives.WriteUInt16BigEndian(cbdt, 3);
        for (var g = 0; g < Glyphs; g++)
        {
            // Small metrics: height, width, bearing x, bearing y, advance; then the data's length.
            var record = cbdt.AsSpan(4 + (g * Size));
            (record[0], record[1], record[2], record[3], record[4]) = (2, 1, 0, 2, 1);
            BinaryPrimitives.WriteUInt32BigEndian(record[5..], 1);
        }
        const int Arrays = 8 + (48 * Strikes), Each = 8 + 20;
        var cblc = new byte[Arrays + (Strikes * Each)];
        BinaryPrimitives.WriteUInt16BigEndian(cblc, 3);
        BinaryPrimitives.WriteUInt32BigEndian(cblc.AsSpan(4), Strikes);
        for (var i = 0; i < Strikes; i++)
        {
            var size = cblc.AsSpan(8 + (48 * i));
            var array = Arrays + (i * Each);
            BinaryPrimitives.WriteUInt32BigEndian(size, (uint)array);
            BinaryPrimitives.WriteUInt32BigEndian(size[4..], Each);
            BinaryPrimitives.WriteUInt32BigEndian(size[8..], 1);
            (size[44], size[45], size[46]) = ((byte)(1 + (i % 255)), (byte)(1 + (i % 255)), 32);
            var record = cblc.AsSpan(array);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], Glyphs - 1);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], 8);
            var subtable = record[8..];
            BinaryPrimitives.WriteUInt16BigEndian(subtable, 2);
            BinaryPrimitives.WriteUInt16BigEndian(subtable[2..], 17);
            BinaryPrimitives.WriteUInt32BigEndian(subtable[4..], 4);
            BinaryPrimitives.WriteUInt32BigEndian(subtable[8..], (uint)imageSize(i));
        }
        return SfntBuilder.Build(SfntBuilder.MinimalTables(Glyphs, ("CBLC", cblc), ("CBDT", cbdt)));
    }

    [Fact]
    public void A_bitmap_glyph_in_one_of_many_strikes_is_found_once_not_each_time_it_is_drawn()
    {
        // An sbix table of 100000 strikes of one glyph, only the smallest of which has an image for it: drawing it at
        // a large size would look in all the others each time.
        const int Strikes = 100_000, Header = 4 + 8;
        var record = 8 + 4 + 1;
        var table = new byte[8 + (4 * Strikes) + (Strikes * Header) + record];
        BinaryPrimitives.WriteUInt16BigEndian(table, 1);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4), Strikes);
        var strikes = 8 + (4 * Strikes);
        for (var i = 0; i < Strikes; i++)
        {
            var strike = strikes + (i * Header);
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8 + (4 * i)), (uint)strike);
            // The last strike, at 1 pixel per em, holds the record after its header; the others, from 2 up, none.
            var last = i == Strikes - 1;
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(strike), (ushort)(last ? 1 : 2 + (i % 60000)));
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(strike + 4), Header);
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(strike + 8), (uint)(last ? Header + record : Header));
        }
        var data = table.AsSpan(strikes + ((Strikes - 1) * Header) + Header);
        "png "u8.CopyTo(data[4..]);
        var font = SfntBuilder.Build(SfntBuilder.MinimalTables(1, ("sbix", table)));

        var watch = Stopwatch.StartNew();
        var typeface = new Typeface(FontFile.Load(font).Faces[0]);
        Assert.True(typeface.IsColorGlyph(0));
        var recorder = new PaintRecorder();
        for (var i = 0; i < 20_000; i++) Assert.True(typeface.TryGetColorGlyph(0, 500, recorder));
        Assert.True(watch.Elapsed < s_limit, $"Drawing took {watch.Elapsed}.");
        // Its one byte of image data is no PNG, and there is no outline: nothing is drawn.
        Assert.Empty(recorder.Lines);
    }

    /// <summary>A CFF2 table with one empty glyph and many font dicts sharing a large private dict.</summary>
    private static byte[] Cff2WithSharedPrivate(int fontDicts, int privateSize)
    {
        var topLength = 20;
        var globalSubrs = 5 + topLength;
        var charStrings = globalSubrs + 4;
        var fdSelect = charStrings + 7;
        var fdArray = fdSelect + 8;
        var fdData = fdArray + 4 + 1 + (4 * (fontDicts + 1));
        var privateDict = fdData + (11 * fontDicts);
        var table = new byte[privateDict + privateSize];
        var s = table.AsSpan();

        (s[0], s[1], s[2]) = (2, 0, 5);
        BinaryPrimitives.WriteUInt16BigEndian(s[3..], (ushort)topLength);
        var at = 5;
        void Operand(Span<byte> span, ref int position, int value)
        {
            span[position] = 29;
            BinaryPrimitives.WriteInt32BigEndian(span[(position + 1)..], value);
            position += 5;
        }
        Operand(s, ref at, charStrings);
        s[at++] = 17;
        Operand(s, ref at, fdArray);
        (s[at], s[at + 1]) = (12, 36);
        at += 2;
        Operand(s, ref at, fdSelect);
        (s[at], s[at + 1]) = (12, 37);
        at += 2;
        Assert.Equal(globalSubrs, at);

        // Global subroutines: none. CharStrings: one empty charstring.
        BinaryPrimitives.WriteUInt32BigEndian(s[charStrings..], 1);
        (s[charStrings + 4], s[charStrings + 5], s[charStrings + 6]) = (1, 1, 1);
        // FDSelect format 3: one range, glyph 0 in font dict 0, sentinel 1.
        s[fdSelect] = 3;
        BinaryPrimitives.WriteUInt16BigEndian(s[(fdSelect + 1)..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(s[(fdSelect + 3)..], 0);
        s[fdSelect + 5] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(s[(fdSelect + 6)..], 1);

        // FDArray: every font dict is "size offset Private".
        BinaryPrimitives.WriteUInt32BigEndian(s[fdArray..], (uint)fontDicts);
        s[fdArray + 4] = 4;
        for (var i = 0; i <= fontDicts; i++) BinaryPrimitives.WriteUInt32BigEndian(s[(fdArray + 5 + (4 * i))..], (uint)(1 + (11 * i)));
        for (var i = 0; i < fontDicts; i++)
        {
            var dict = fdData + (11 * i);
            Operand(s, ref dict, privateSize);
            Operand(s, ref dict, privateDict);
            s[dict] = 18;
        }
        // The private dict: StdHW 0, over and over.
        for (var i = 0; i + 1 < privateSize; i += 2) (s[privateDict + i], s[privateDict + i + 1]) = (139, 10);
        return table;
    }
}

/// <summary>Assembles font files from raw tables, for inputs no font tool would write.</summary>
internal static class SfntBuilder
{
    public static byte[] Build(IReadOnlyList<(string Tag, byte[] Data)> tables)
    {
        var sorted = tables.OrderBy(t => t.Tag, StringComparer.Ordinal).ToList();
        var offset = 12 + (16 * sorted.Count);
        var size = offset + sorted.Sum(t => (t.Data.Length + 3) & ~3);
        var font = new byte[size];
        var cff = sorted.Any(t => t.Tag is "CFF " or "CFF2");
        BinaryPrimitives.WriteUInt32BigEndian(font, cff ? 0x4F54544Fu : 0x00010000u);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)sorted.Count);
        for (var i = 0; i < sorted.Count; i++)
        {
            var (tag, data) = sorted[i];
            var record = font.AsSpan(12 + (16 * i));
            System.Text.Encoding.ASCII.GetBytes(tag, record);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)data.Length);
            data.CopyTo(font, offset);
            offset += (data.Length + 3) & ~3;
        }
        return font;
    }

    /// <summary>The tables of a font file that isn't a collection.</summary>
    public static List<(string Tag, byte[] Data)> Tables(byte[] font)
    {
        var tables = new List<(string, byte[])>();
        var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var i = 0; i < count; i++)
        {
            var record = font.AsSpan(12 + (16 * i));
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables.Add((System.Text.Encoding.ASCII.GetString(record[..4]), font.AsSpan(offset, length).ToArray()));
        }
        return tables;
    }

    /// <summary>head, maxp, hhea, hmtx and an empty cmap, plus <paramref name="extra"/>.</summary>
    public static List<(string, byte[])> MinimalTables(int glyphCount, params (string Tag, byte[] Data)[] extra)
    {
        var head = new byte[54];
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), 1000);
        var maxp = new byte[6];
        BinaryPrimitives.WriteUInt32BigEndian(maxp, 0x00005000);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), (ushort)glyphCount);
        var hhea = new byte[36];
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(4), 800);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(6), -200);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), 1);
        var hmtx = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(hmtx, 500);
        // cmap: one format 4 subtable holding only the closing 0xFFFF segment.
        var cmap = new byte[12 + 24];
        BinaryPrimitives.WriteUInt16BigEndian(cmap.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(cmap.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt16BigEndian(cmap.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32BigEndian(cmap.AsSpan(8), 12);
        var sub = cmap.AsSpan(12);
        BinaryPrimitives.WriteUInt16BigEndian(sub, 4);
        BinaryPrimitives.WriteUInt16BigEndian(sub[2..], 24);
        BinaryPrimitives.WriteUInt16BigEndian(sub[6..], 2);
        BinaryPrimitives.WriteUInt16BigEndian(sub[14..], 0xFFFF);
        BinaryPrimitives.WriteUInt16BigEndian(sub[18..], 0xFFFF);
        BinaryPrimitives.WriteUInt16BigEndian(sub[20..], 1);
        return [("head", head), ("maxp", maxp), ("hhea", hhea), ("hmtx", hmtx), ("cmap", cmap), .. extra];
    }
}
