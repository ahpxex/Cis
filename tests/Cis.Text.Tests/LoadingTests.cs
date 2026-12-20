using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cis.Graphics;

namespace Cis.Text.Tests;

/// <summary>
/// Loading one face out of a font file by the names platforms list installed fonts with, and reading files mapped
/// into memory. <c>instances.ttc</c> holds Source Sans 3 (static), Noto Sans (variable, 9 named instances) and Noto
/// Sans CJK SC (variable, 7 named instances).
/// </summary>
public class LoadingTests
{
    private static readonly string s_collection = System.IO.Path.Combine(SyntheticTests.Directory, "instances.ttc");

    [Fact]
    public void A_face_is_found_by_its_PostScript_name()
    {
        var data = File.ReadAllBytes(s_collection);
        var face = FontFile.LoadFace(data, "NotoSans-Regular");
        Assert.Equal(1, face.Index);
        Assert.Equal("Noto Sans", face.FamilyName);
        Assert.Equal(0, FontFile.LoadFace(data, "SourceSans3-Regular").Index);
        Assert.Equal(2, FontFile.LoadFace(data, "NotoSansCJKsc-Thin").Index);
    }

    [Fact]
    public void A_named_instance_finds_its_face_and_gives_its_axis_values()
    {
        var face = FontFile.LoadFace(File.ReadAllBytes(s_collection), "NotoSansCJKsc-Bold");
        Assert.Equal(2, face.Index);
        var bold = Assert.Single(face.NamedInstances, i => i.PostScriptName == "NotoSansCJKsc-Bold");
        Assert.Equal("Bold", bold.Name);
        Assert.Equal([new FontVariation("wght", 700)], bold.Variations);

        var noto = FontFile.LoadFace(File.ReadAllBytes(s_collection), "NotoSans-Light");
        Assert.Equal(1, noto.Index);
        Assert.Equal(9, noto.NamedInstances.Count);
        var thin = noto.NamedInstances[0];
        Assert.Equal(("Thin", "NotoSans-Thin"), (thin.Name, thin.PostScriptName));
        // In the order of the face's axes.
        Assert.Equal([new FontVariation("wght", 100), new FontVariation("wdth", 100)], thin.Variations);
        Assert.Equal(noto.Axes.Select(a => a.Tag), thin.Variations.Select(v => v.Tag));

        Assert.Empty(FontFile.LoadFace(File.ReadAllBytes(s_collection), "SourceSans3-Regular").NamedInstances);
    }

    [Fact]
    public void Names_a_platform_made_up_find_the_only_face_or_one_of_the_family()
    {
        // Platforms name instances a font leaves unnamed themselves (CoreText: "Skia-Regular_Bold").
        var single = File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "composites.ttf"));
        Assert.Equal(0, FontFile.LoadFace(single, "Composites-Regular_Bold").Index);

        var data = File.ReadAllBytes(s_collection);
        Assert.Equal(1, FontFile.LoadFace(data, "NotoSans-Regular_Wide", "noto sans").Index);
        Assert.Equal(2, FontFile.LoadFace(data, "Made-Up", "Noto Sans CJK SC").Index);
        var error = Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(data, "NotoSans-Regular_Wide"));
        Assert.Equal("The font has no face named NotoSans-Regular_Wide.", error.Message);
        Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(data, "Made-Up", "Noto Serif"));
    }

    [Fact]
    public void A_malformed_face_keeps_only_itself_from_loading()
    {
        // The first face's head table claims 10 bytes (it needs 54): that face cannot load, but its names can be read.
        var shortHead = File.ReadAllBytes(s_collection);
        BinaryPrimitives.WriteUInt32BigEndian(shortHead.AsSpan(TableRecord(shortHead, 0, "head") + 12), 10);
        Assert.Throws<InvalidFontException>(() => FontFile.Load(shortHead));
        Assert.Equal(1, FontFile.LoadFace(shortHead, "NotoSans-Bold").Index);
        var error = Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(shortHead, "SourceSans3-Regular"));
        Assert.Equal("The head table is too short.", error.Message);

        // A face whose table directory is not one matches nothing, and the faces after it still do.
        var noDirectory = File.ReadAllBytes(s_collection);
        BinaryPrimitives.WriteUInt32BigEndian(noDirectory.AsSpan(FaceOffset(noDirectory, 1)), 0xDEADBEEF);
        Assert.Equal(2, FontFile.LoadFace(noDirectory, "NotoSansCJKsc-Bold").Index);
        Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(noDirectory, "NotoSans-Bold", "Noto Sans"));
    }

    [Fact]
    public void A_mapped_file_reads_the_same_as_one_read_into_memory()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-mapped-{Guid.NewGuid():N}.ttc");
        File.Copy(s_collection, path);
        try
        {
            var mapped = FontFile.LoadFace(path, "NotoSans-Bold", mapped: true);
            var read = FontFile.LoadFace(path, "NotoSans-Bold");
            var bold = mapped.NamedInstances.Single(i => i.PostScriptName == "NotoSans-Bold").Variations.ToArray();
            var (a, b) = (new Typeface(mapped, bold), new Typeface(read, bold));
            Assert.Equal(read.GlyphCount, mapped.GlyphCount);
            for (var g = 0; g < read.GlyphCount; g++)
            {
                Assert.Equal(OutlineRecorder.Of(b, (ushort)g), OutlineRecorder.Of(a, (ushort)g));
                Assert.Equal(b.GetAdvanceWidth((ushort)g), a.GetAdvanceWidth((ushort)g));
            }
            Assert.Equal(3, FontFile.Load(path, mapped: true).Faces.Count);

            // One mapping per file, however its path is spelled.
            var first = MappedFontData.Map(path).Span;
            var again = MappedFontData.Map(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, ".", System.IO.Path.GetFileName(path))).Span;
            Assert.True(Unsafe.AreSame(ref MemoryMarshal.GetReference(first), ref MemoryMarshal.GetReference(again)));
            Assert.Equal(new FileInfo(path).Length, first.Length);
        }
        finally
        {
            // Unlinking a mapped file is safe: the mapping keeps its data.
            File.Delete(path);
        }
    }

    [Fact]
    public void A_face_read_from_a_file_reads_only_its_tables_and_the_others_names()
    {
        var path = TempCopy(File.ReadAllBytes(s_collection));
        try
        {
            var whole = File.ReadAllBytes(path);
            foreach (var name in new[] { "SourceSans3-Regular", "NotoSans-Bold", "NotoSansCJKsc-Thin" })
            {
                var file = new FileFontData(path);
                var read = FontFile.LoadFace(file, name, null);
                var expected = FontFile.LoadFace(whole, name);
                AssertSameTables(expected, read);

                // At least the face's own tables and directory; at most those and, for finding it, every face's directory,
                // names and instances: never another face's other tables.
                var header = 12 + (4 * 3);
                long own = header, most = header;
                for (var face = 0; face < 3; face++)
                {
                    var directory = FontFace.ReadTableDirectory(new MemoryFontData(whole), FaceOffset(whole, face));
                    var records = 12 + (16L * directory.Count);
                    most += records;
                    if (face == read.Index) own += records;
                    foreach (var (tag, (_, length)) in directory)
                    {
                        if (face == read.Index) own += length;
                        if (face == read.Index || tag == Tags.Make("name") || tag == Tags.Make("fvar")) most += length;
                    }
                }
                Assert.InRange(file.BytesRead, own, most);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Faces_of_a_file_that_share_tables_read_them_once_and_share_their_bytes()
    {
        // A collection of two faces whose directories point at the same tables, as CJK collections share outlines.
        var font = File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "composites.ttf"));
        var path = TempCopy(SharingCollection(font));
        try
        {
            var file = new FileFontData(path);
            var first = FontFile.LoadFace(file, 0);
            var once = file.BytesRead;
            var second = FontFile.LoadFace(file, 1);
            Assert.Equal(1, second.Index);
            // The second face reads only its own directory, and everything read adds up to no more than the file.
            var directoryLength = 12 + (16 * BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)));
            Assert.Equal(once + directoryLength, file.BytesRead);
            Assert.True(file.BytesRead <= file.Length);
            foreach (var tag in first.TableTags)
            {
                Assert.True(first.Table(Tags.ToString(tag)).Span == second.Table(Tags.ToString(tag)).Span, $"The {Tags.ToString(tag)} table was read twice.");
            }
            AssertSameTables(FontFile.LoadFace(new MemoryFontData(File.ReadAllBytes(path)), 0), first);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_file_read_a_range_at_a_time_fails_as_one_read_whole_does()
    {
        var whole = File.ReadAllBytes(s_collection);
        // A table running past the end of the file, a directory cut short, and a file too short to be a font.
        var pastEnd = (byte[])whole.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(pastEnd.AsSpan(TableRecord(pastEnd, 1, "glyf") + 12), (uint)whole.Length);
        foreach (var data in new[] { pastEnd, whole[..(FaceOffset(whole, 2) + 20)], whole[..11], Array.Empty<byte>() })
        {
            var path = TempCopy(data);
            try
            {
                foreach (var name in new[] { "NotoSans-Bold", "NotoSansCJKsc-Bold", "SourceSans3-Regular" }) AssertSameOutcome(data, path, name, null);
            }
            finally
            {
                File.Delete(path);
            }
        }
        var missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-missing-{Guid.NewGuid():N}.ttf");
        Assert.Throws<FileNotFoundException>(() => FontFile.LoadFace(missing, "Any"));
    }

    [Fact]
    public void Overlapping_tables_read_no_more_than_twice_the_file()
    {
        // A directory of many tables, each running from just past it to the end of the file: read range by range,
        // they would come to hundreds of times the file.
        const int Count = 400;
        const int Directory = 12 + (16 * Count);
        var data = new byte[Directory + 20_000];
        BinaryPrimitives.WriteUInt32BigEndian(data, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), Count);
        for (var i = 0; i < Count; i++)
        {
            var record = data.AsSpan(12 + (16 * i));
            BinaryPrimitives.WriteUInt32BigEndian(record, 0x54000000 + (uint)i);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)(Directory + i));
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)(data.Length - Directory - i));
        }
        var path = TempCopy(data);
        try
        {
            AssertSameOutcome(data, path, "Any", null);
            var file = new FileFontData(path);
            Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(file, 0));
            Assert.InRange(file.BytesRead, data.Length, 2L * data.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Checks a face loads from the file at <paramref name="path"/>, read a range at a time, as from its bytes in
    /// memory: the same face with the same tables, or the same error.
    /// </summary>
    internal static void AssertSameOutcome(byte[] data, string path, string postScriptName, string? familyName)
    {
        FontFace? expected = null;
        string? expectedError = null;
        try
        {
            expected = FontFile.LoadFace(data, postScriptName, familyName);
        }
        catch (InvalidFontException e)
        {
            expectedError = e.Message;
        }
        if (expected is null)
        {
            Assert.Equal(expectedError, Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(path, postScriptName, familyName)).Message);
            return;
        }
        AssertSameTables(expected, FontFile.LoadFace(path, postScriptName, familyName));
    }

    /// <summary>A collection of two faces, each <paramref name="font"/>'s directory, both pointing at its one copy of the tables.</summary>
    private static byte[] SharingCollection(byte[] font)
    {
        const int Header = 12 + 8;
        var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var directoryLength = 12 + (16 * count);
        var data = new byte[Header + font.Length + directoryLength];
        "ttcf"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), Header);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)(Header + font.Length));
        font.CopyTo(data, Header);
        for (var i = 0; i < count; i++)
        {
            var record = Header + 12 + (16 * i);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record + 8), BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 8)) + Header);
        }
        data.AsSpan(Header, directoryLength).CopyTo(data.AsSpan(Header + font.Length));
        return data;
    }

    /// <summary>Checks two loads of a face read the same face: the same tables, byte for byte.</summary>
    internal static void AssertSameTables(FontFace expected, FontFace actual)
    {
        Assert.Equal(expected.Index, actual.Index);
        Assert.Equal(expected.TableTags.Order(), actual.TableTags.Order());
        foreach (var tag in expected.TableTags)
        {
            Assert.True(expected.Table(Tags.ToString(tag)).Span.SequenceEqual(actual.Table(Tags.ToString(tag)).Span), $"The {Tags.ToString(tag)} tables differ.");
        }
    }

    private static string TempCopy(byte[] data)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-font-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, data);
        return path;
    }

    [Fact]
    public void Files_too_short_to_map_are_not_fonts_and_missing_ones_are_missing()
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [0, 1, 0, 0]);
            Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(path, "Any", mapped: true));
            File.WriteAllBytes(path, []);
            Assert.Throws<InvalidFontException>(() => FontFile.LoadFace(path, "Any", mapped: true));
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Throws<FileNotFoundException>(() => FontFile.LoadFace("/no/such/font.ttf", "Any", mapped: true));
    }

    [Fact]
    public void A_bitmap_only_font_is_rejected_as_one()
    {
        // Apple's bitmap-only fonts name their header bhed; the reader draws no embedded bitmaps.
        var font = File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "composites.ttf"));
        ReferenceTests.RenameTable(font, "head", "bhed");
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load(font));
        Assert.Equal("The font has only embedded bitmaps (bhed), which are not supported.", error.Message);
    }

    [Theory]
    [InlineData("CBDT", "CBLC")]
    [InlineData("EBDT", "EBLC")]
    public void A_font_drawn_only_from_bitmap_strikes_is_rejected_as_one(string bitmaps, string locations)
    {
        // Google's color bitmap fonts (Noto Color Emoji, as Linux has it) and monochrome bitmap fonts have no outlines;
        // the reader draws no embedded bitmaps but sbix's.
        var font = SfntBuilder.Build(SfntBuilder.MinimalTables(1, (bitmaps, new byte[8]), (locations, new byte[8])));
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load(font));
        Assert.Equal($"The font has only embedded bitmaps ({bitmaps}), which are not supported.", error.Message);

        // With outlines beside the strikes (or sbix's bitmaps), it is drawn from those; a font with neither strikes nor
        // outlines is read as before.
        var outlined = File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "composites.ttf"));
        var withStrikes = SfntBuilder.Build([.. Tables(outlined), (bitmaps, new byte[8]), (locations, new byte[8])]);
        Assert.True(FontFile.Load(withStrikes).Faces[0].HasOutlines);
        Assert.False(FontFile.Load(SfntBuilder.Build(SfntBuilder.MinimalTables(1))).Faces[0].HasOutlines);
    }

    /// <summary>The tables of a font file that isn't a collection.</summary>
    private static List<(string Tag, byte[] Data)> Tables(byte[] font)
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

    private static int FaceOffset(byte[] collection, int face) => (int)BinaryPrimitives.ReadUInt32BigEndian(collection.AsSpan(12 + (4 * face)));

    /// <summary>Where the table directory record of <paramref name="tag"/> is, for the face at <paramref name="face"/>.</summary>
    private static int TableRecord(byte[] collection, int face, string tag)
    {
        var directory = FaceOffset(collection, face);
        var count = BinaryPrimitives.ReadUInt16BigEndian(collection.AsSpan(directory + 4));
        for (var i = 0; i < count; i++)
        {
            var record = directory + 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(collection, record, 4) == tag) return record;
        }
        throw new InvalidOperationException($"Face {face} has no {tag} table.");
    }
}
