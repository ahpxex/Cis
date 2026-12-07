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
