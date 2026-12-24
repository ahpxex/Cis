using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Cis.Graphics;
using Path = System.IO.Path;

namespace Cis.PackageTool.Tests;

/// <summary>
/// An app as a publish leaves it, in a folder of its own that goes with it: files made here byte by byte, with only what
/// the packager reads of them, so each test says what is in what it packs.
/// </summary>
internal sealed class TestApp : IDisposable
{
    public static readonly DateTimeOffset Time = new(2026, 12, 25, 8, 30, 0, TimeSpan.Zero);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("cis-package-tests-");

    public string Root => _root.FullName;

    public string App => Path.Combine(Root, "publish", "Cis Notes");

    public string Output => Path.Combine(Root, "packages");

    public TestApp()
    {
        _ = Directory.CreateDirectory(App);
        _ = Directory.CreateDirectory(Output);
    }

    public void Dispose() => _root.Delete(recursive: true);

    public string Write(string path, byte[] content)
    {
        var full = Path.Combine(App, path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return full;
    }

    public string Write(string path, string content) => Write(path, Encoding.UTF8.GetBytes(content));

    /// <summary>What the tool is told of it: the usual values, those given in their place, and none for a null.</summary>
    public AppDescription Describe(string runtimeIdentifier, params (string Name, string? Value)[] values)
    {
        var all = new Dictionary<string, string>
        {
            ["formats"] = "true",
            ["runtime-identifier"] = runtimeIdentifier,
            ["app"] = App,
            ["output"] = Output,
            ["name"] = "Cis Notes",
            ["identifier"] = "org.example.notes",
            ["version"] = "1.2.0",
            ["executable"] = runtimeIdentifier.StartsWith("win", StringComparison.Ordinal) ? "Notes.exe" : "Notes",
            ["description"] = "Keeps notes",
            ["publisher"] = "Example",
        };
        foreach (var (name, value) in values)
        {
            if (value is null) _ = all.Remove(name);
            else all[name] = value;
        }
        return new AppDescription(all);
    }

    /// <summary>The app published for Linux with NativeAOT: its executable, and the share folder Cis.targets writes.</summary>
    public TestApp ForLinux()
    {
        _ = Write("Notes", Elf(program: true, ["libc.so.6", "libm.so.6"], [("libc.so.6", ["GLIBC_2.17", "GLIBC_2.35", "GLIBC_2.4"])]));
        _ = Write("cis-app.json", "{}");
        _ = Write("Help/Read me.txt", "How to keep notes.\n");
        _ = Write("share/applications/org.example.notes.desktop", "[Desktop Entry]\nType=Application\nName=Cis Notes\nExec=Notes %U\n");
        _ = Write("share/pixmaps/org.example.notes.png", Picture(256));
        return this;
    }

    /// <summary>The app published for Windows with NativeAOT.</summary>
    public TestApp ForWindows(int dependentLoadFlags = 0x800)
    {
        _ = Write("Notes.exe", Pe(dependentLoadFlags));
        _ = Write("cis-app.json", "{}");
        _ = Write("Help/Read me.txt", "How to keep notes.\n");
        return this;
    }

    /// <summary>A square PNG: the left half red, the right half see-through.</summary>
    public static byte[] Picture(int pixels)
    {
        var rgba = new byte[pixels * pixels * 4];
        for (var y = 0; y < pixels; y++)
        {
            for (var x = 0; x < pixels / 2; x++) ((ReadOnlySpan<byte>)[255, 0, 0, 255]).CopyTo(rgba.AsSpan(((y * pixels) + x) * 4));
        }
        return PngEncoder.Encode(pixels, pixels, rgba, CompressionLevel.Fastest);
    }

    /// <summary>
    /// A 64-bit ELF file with one loaded segment at address 0x10000 for the whole file, and a dynamic section naming the
    /// libraries it is linked to and the symbol versions it needs of them.
    /// </summary>
    public static byte[] Elf(bool program, string[] needed, (string Library, string[] Versions)[] versions)
    {
        const long Base = 0x10000;
        var strings = new MemoryStream();
        strings.WriteByte(0);
        uint Name(string text)
        {
            var at = (uint)strings.Position;
            strings.Write(Encoding.UTF8.GetBytes(text + "\0"));
            return at;
        }
        var names = needed.Select(Name).ToList();
        var needs = new MemoryStream();
        for (var i = 0; i < versions.Length; i++)
        {
            var (library, wanted) = versions[i];
            needs.Write(Little16(1));
            needs.Write(Little16(wanted.Length));
            needs.Write(Little32(Name(library)));
            needs.Write(Little32(16));
            needs.Write(Little32(i + 1 < versions.Length ? (uint)(16 + (16 * wanted.Length)) : 0));
            for (var j = 0; j < wanted.Length; j++)
            {
                needs.Write(new byte[8]);
                needs.Write(Little32(Name(wanted[j])));
                needs.Write(Little32(j + 1 < wanted.Length ? 16u : 0));
            }
        }
        var segments = program ? 3 : 2;
        var dynamicAt = 64 + (segments * 56);
        var dynamicLength = (needed.Length + (versions.Length > 0 ? 4 : 2)) * 16;
        var stringsAt = dynamicAt + dynamicLength;
        var needsAt = stringsAt + (int)strings.Length;

        var file = new MemoryStream();
        file.Write([0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, .. new byte[9]]);
        file.Write(new byte[16]);
        file.Write(Little64(64));
        file.Write(new byte[14]);
        file.Write(Little16(56));
        file.Write(Little16(segments));
        file.Write(new byte[6]);
        void Segment(uint type, long offset, long length)
        {
            file.Write(Little32(type));
            file.Write(Little32(4));
            file.Write(Little64(offset));
            file.Write(Little64(Base + offset));
            file.Write(Little64(Base + offset));
            file.Write(Little64(length));
            file.Write(Little64(length));
            file.Write(Little64(0x1000));
        }
        Segment(1, 0, needsAt + needs.Length);
        Segment(2, dynamicAt, dynamicLength);
        if (program) Segment(3, stringsAt, 1);
        void Dynamic(long tag, long value)
        {
            file.Write(Little64(tag));
            file.Write(Little64(value));
        }
        foreach (var name in names) Dynamic(1, name);
        Dynamic(5, Base + stringsAt);
        if (versions.Length > 0)
        {
            Dynamic(0x6FFFFFFE, Base + needsAt);
            Dynamic(0x6FFFFFFF, versions.Length);
        }
        Dynamic(0, 0);
        strings.WriteTo(file);
        needs.WriteTo(file);
        return file.ToArray();
    }

    /// <summary>
    /// A 64-bit Windows program of headers and one section, which holds a load configuration with
    /// <paramref name="dependentLoadFlags"/>; without one when that is negative.
    /// </summary>
    public static byte[] Pe(int dependentLoadFlags, bool wide = true)
    {
        var file = new byte[1024];
        file[0] = (byte)'M';
        file[1] = (byte)'Z';
        file[60] = 64;
        "PE\0\0"u8.CopyTo(file.AsSpan(64));
        void Put16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)value);
        void Put32(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), value);
        // The file header: one section, a full optional header, an executable image.
        var directories = wide ? 112 : 96;
        var optional = directories + (16 * 8);
        Put16(68, wide ? 0x8664 : 0x14C);
        Put16(70, 1);
        Put16(84, optional);
        Put16(86, 0x22);
        const int Start = 88;
        Put16(Start, wide ? 0x20B : 0x10B);
        Put32(Start + 32, 0x1000);
        Put32(Start + 36, 0x200);
        Put32(Start + 56, 0x2000);
        Put32(Start + 60, 0x200);
        Put16(Start + 68, 2);
        Put32(Start + directories - 4, 16);
        if (dependentLoadFlags >= 0)
        {
            Put32(Start + directories + (10 * 8), 0x1000);
            Put32(Start + directories + (10 * 8) + 4, 0x140);
        }
        var section = Start + optional;
        ".rdata\0\0"u8.CopyTo(file.AsSpan(section));
        Put32(section + 8, 0x200);
        Put32(section + 12, 0x1000);
        Put32(section + 16, 0x200);
        Put32(section + 20, 0x200);
        Put32(section + 36, 0x40000040);
        if (dependentLoadFlags >= 0)
        {
            Put32(0x200, 0x140);
            Put16(0x200 + (wide ? 78 : 54), dependentLoadFlags);
        }
        return file;
    }

    private static byte[] Little16(int value) => [(byte)value, (byte)(value >> 8)];

    private static byte[] Little32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Little64(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        return bytes;
    }
}

/// <summary>Stands in for the system's programs: keeps what was run, and answers as the test says (success, saying nothing, unless told).</summary>
internal sealed class FakeRunner(Func<IReadOnlyList<string>, CommandResult?>? answer = null) : ICommandRunner
{
    /// <summary>Each command run: its program, then its arguments.</summary>
    public List<IReadOnlyList<string>> Commands { get; } = [];

    public CommandResult Run(string program, params IReadOnlyList<string> arguments)
    {
        IReadOnlyList<string> command = [program, .. arguments];
        Commands.Add(command);
        return answer?.Invoke(command) ?? new CommandResult(0, "", "");
    }
}
