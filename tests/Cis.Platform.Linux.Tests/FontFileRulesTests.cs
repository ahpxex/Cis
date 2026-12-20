using System.Buffers.Binary;
using FontVariation = Cis.Graphics.FontVariation;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Which font files are mapped (the distribution's, which only its package manager changes, and never in place) and
/// what is read of a file itself: its format, and a named instance's axis values.
/// </summary>
public sealed class FontFileRulesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-fonts-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string DejaVuSans => Assert.Single(new LinuxSystemFonts().GetFamily("DejaVu Sans"), f => f.PostScriptName == "DejaVuSans").Path;

    /// <summary>
    /// A file every system has as its package left it (coreutils', root's and writable by no one else). Not a font: a
    /// machine's image may have changed its fonts' modes (GitHub's Ubuntu runner makes /usr/share/fonts writable by
    /// everyone), which <see cref="Fonts_under_usr_that_others_may_write_are_not_immutable"/> is about.
    /// </summary>
    private const string Packaged = "/usr/bin/env";

    [Fact]
    public void The_distributions_files_are_immutable_and_others_are_not()
    {
        Assert.True(FontFileRules.IsImmutable(Packaged));
        // Spelled another way, or through a link of the user's, it is the same file.
        Assert.True(FontFileRules.IsImmutable("/usr/share/../bin/env"));
        var link = Path.Combine(_folder, "link");
        File.CreateSymbolicLink(link, Packaged);
        Assert.True(FontFileRules.IsImmutable(link));

        // A copy the user can write, a file that isn't there, and a folder are not.
        var copy = Path.Combine(_folder, "copy");
        File.Copy(Packaged, copy);
        Assert.False(FontFileRules.IsImmutable(copy));
        Assert.False(FontFileRules.IsImmutable(Path.Combine(_folder, "missing.ttf")));
        Assert.False(FontFileRules.IsImmutable("/usr/share/fonts"));
        // A link out of the distribution's tree to the user's copy is the copy.
        var outward = Path.Combine(_folder, "outward");
        File.CreateSymbolicLink(outward, copy);
        Assert.False(FontFileRules.IsImmutable(outward));
    }

    [Fact]
    public void Fonts_under_usr_that_others_may_write_are_not_immutable()
    {
        // Where the distribution's fonts are as packaged there are none (and DejaVu is mapped); on a machine whose
        // image made them writable (GitHub's runner) each is read a table at a time, as anyone could write into it.
        const UnixFileMode OthersMayWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
        var fonts = new LinuxSystemFonts().GetFonts().Where(f => f.Path.StartsWith("/usr/share/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(fonts);
        foreach (var font in fonts)
        {
            if ((File.GetUnixFileMode(font.Path) & OthersMayWrite) != 0)
            {
                Assert.False(font.IsImmutable, font.Path);
                Assert.False(FontFileRules.IsImmutable(font.Path), font.Path);
            }
        }
        var dejaVu = DejaVuSans;
        if (dejaVu.StartsWith("/usr/share/", StringComparison.Ordinal) && (File.GetUnixFileMode(dejaVu) & OthersMayWrite) == 0)
            Assert.True(FontFileRules.IsImmutable(dejaVu), dejaVu);
    }

    [Fact]
    public void Only_usr_outside_usr_local_is_the_distributions_tree()
    {
        Assert.True(FontFileRules.IsUnder("/usr/share/fonts/a.ttf", "/usr"));
        Assert.True(FontFileRules.IsUnder("/usr", "/usr"));
        Assert.False(FontFileRules.IsUnder("/usrlocal/a.ttf", "/usr"));
        Assert.True(FontFileRules.IsUnder("/usr/local/share/fonts/a.ttf", "/usr/local"));
        Assert.Equal("/usr/share", FontFileRules.RealPath("/usr/share/fonts/.."));
        Assert.Null(FontFileRules.RealPath(Path.Combine(_folder, "missing", "a.ttf")));
    }

    [Fact]
    public void Only_OpenType_files_are_read_as_fonts()
    {
        Assert.True(FontFileRules.IsOpenType(DejaVuSans));
        var other = Path.Combine(_folder, "font.pfb");
        File.WriteAllBytes(other, [0x80, 0x01, 0x00, 0x00, 0x25, 0x21]);
        Assert.False(FontFileRules.IsOpenType(other));
        var woff = Path.Combine(_folder, "font.woff2");
        File.WriteAllBytes(woff, [(byte)'w', (byte)'O', (byte)'F', (byte)'2', 0, 1, 0, 0]);
        Assert.False(FontFileRules.IsOpenType(woff));
        var empty = Path.Combine(_folder, "empty.ttf");
        File.WriteAllBytes(empty, []);
        Assert.False(FontFileRules.IsOpenType(empty));
        Assert.False(FontFileRules.IsOpenType(Path.Combine(_folder, "missing.ttf")));
    }

    [Fact]
    public void A_named_instance_is_read_at_its_axis_values_and_none_at_the_defaults()
    {
        // Two axes (wght 100..400..900, wdth 75..100..100) and three instances: Bold Condensed, Regular, Black.
        var fvar = Fvar([("wght", 100, 400, 900), ("wdth", 75, 100, 100)], [[700, 75], [400, 100], [900, 100]]);
        Assert.Equal([new FontVariation("wdth", 75), new FontVariation("wght", 700)], NamedInstances.Instance(fvar, 0));
        Assert.Empty(NamedInstances.Instance(fvar, 1));
        Assert.Equal([new FontVariation("wdth", 100), new FontVariation("wght", 900)], NamedInstances.Instance(fvar, 2));
        // No such instance, a table cut short, a version not known: no values.
        Assert.Empty(NamedInstances.Instance(fvar, 3));
        Assert.Empty(NamedInstances.Instance(fvar, -1));
        Assert.Empty(NamedInstances.Instance(fvar.AsSpan(0, fvar.Length - 2), 2));
        var version2 = fvar.ToArray();
        version2[1] = 2;
        Assert.Empty(NamedInstances.Instance(version2, 0));
    }

    [Fact]
    public void A_named_instance_is_read_from_its_face_in_a_file_or_a_collection()
    {
        var fvar = Fvar([("wght", 100, 400, 900)], [[300], [700]]);
        var font = Sfnt(("fvar", fvar), ("head", new byte[54]));
        var single = Path.Combine(_folder, "variable.ttf");
        File.WriteAllBytes(single, font);
        Assert.Equal([new FontVariation("wght", 700)], NamedInstances.Read(single, 0, 2));
        Assert.Equal([new FontVariation("wght", 300)], NamedInstances.Read(single, 0, 1));
        Assert.Empty(NamedInstances.Read(single, 0, 0));
        Assert.Empty(NamedInstances.Read(single, 1, 1));

        // A collection of a static face and the variable one.
        var collection = Collection(Sfnt(("head", new byte[54])), font);
        var path = Path.Combine(_folder, "variable.ttc");
        File.WriteAllBytes(path, collection);
        Assert.Empty(NamedInstances.Read(path, 0, 1));
        Assert.Equal([new FontVariation("wght", 700)], NamedInstances.Read(path, 1, 2));
        Assert.Empty(NamedInstances.Read(path, 2, 1));
        Assert.Empty(NamedInstances.Read(Path.Combine(_folder, "missing.ttf"), 0, 1));
    }

    /// <summary>An <c>fvar</c> table with these axes (tag, minimum, default, maximum) and instances (a value per axis).</summary>
    private static byte[] Fvar((string Tag, float Min, float Default, float Max)[] axes, float[][] instances)
    {
        const int Header = 16, AxisSize = 20;
        var instanceSize = 4 + (4 * axes.Length);
        var fvar = new byte[Header + (axes.Length * AxisSize) + (instances.Length * instanceSize)];
        BinaryPrimitives.WriteUInt16BigEndian(fvar, 1);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(4), Header);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(6), 2);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(8), (ushort)axes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(10), AxisSize);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(12), (ushort)instances.Length);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(14), (ushort)instanceSize);
        for (var i = 0; i < axes.Length; i++)
        {
            var axis = fvar.AsSpan(Header + (i * AxisSize));
            System.Text.Encoding.ASCII.GetBytes(axes[i].Tag, axis);
            BinaryPrimitives.WriteInt32BigEndian(axis[4..], (int)(axes[i].Min * 65536));
            BinaryPrimitives.WriteInt32BigEndian(axis[8..], (int)(axes[i].Default * 65536));
            BinaryPrimitives.WriteInt32BigEndian(axis[12..], (int)(axes[i].Max * 65536));
        }
        for (var i = 0; i < instances.Length; i++)
        {
            var instance = fvar.AsSpan(Header + (axes.Length * AxisSize) + (i * instanceSize));
            for (var a = 0; a < axes.Length; a++) BinaryPrimitives.WriteInt32BigEndian(instance[(4 + (4 * a))..], (int)(instances[i][a] * 65536));
        }
        return fvar;
    }

    /// <summary>A TrueType file of these tables.</summary>
    private static byte[] Sfnt(params (string Tag, byte[] Data)[] tables)
    {
        var offset = 12 + (16 * tables.Length);
        var font = new byte[offset + tables.Sum(t => t.Data.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(font, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)tables.Length);
        for (var i = 0; i < tables.Length; i++)
        {
            var record = font.AsSpan(12 + (16 * i));
            System.Text.Encoding.ASCII.GetBytes(tables[i].Tag, record);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)tables[i].Data.Length);
            tables[i].Data.CopyTo(font, offset);
            offset += tables[i].Data.Length;
        }
        return font;
    }

    /// <summary>A collection of these fonts, each moved after the header with its table offsets moved along.</summary>
    private static byte[] Collection(params byte[][] fonts)
    {
        var header = 12 + (4 * fonts.Length);
        var collection = new byte[header + fonts.Sum(f => f.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(collection, 0x74746366);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(8), (uint)fonts.Length);
        var at = header;
        for (var i = 0; i < fonts.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(12 + (4 * i)), (uint)at);
            fonts[i].CopyTo(collection, at);
            var count = BinaryPrimitives.ReadUInt16BigEndian(fonts[i].AsSpan(4));
            for (var t = 0; t < count; t++)
            {
                var record = collection.AsSpan(at + 12 + (16 * t));
                BinaryPrimitives.WriteUInt32BigEndian(record[8..], BinaryPrimitives.ReadUInt32BigEndian(record[8..]) + (uint)at);
            }
            at += fonts[i].Length;
        }
        return collection;
    }
}
