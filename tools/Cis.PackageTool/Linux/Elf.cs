using System.Buffers.Binary;
using System.Text;

namespace Cis.PackageTool;

/// <summary>
/// What an ELF file asks of the system it runs on: the shared libraries it is linked to, and the versions it needs of
/// their symbols (GLIBC_2.35), which are what its package depends on. Read for 64-bit little-endian files, the only
/// ones .NET publishes for desktops' Linux.
/// </summary>
internal sealed class Elf
{
    private const int ProgramLoad = 1;
    private const int ProgramDynamic = 2;
    private const int ProgramInterpreter = 3;

    private const long DynamicNeeded = 1;
    private const long DynamicStrings = 5;
    private const long DynamicVersionNeeds = 0x6FFFFFFE;
    private const long DynamicVersionNeedCount = 0x6FFFFFFF;

    /// <summary>Whether it is a program: it names the loader that starts it, which a shared library doesn't.</summary>
    public bool IsProgram { get; private init; }

    /// <summary>The libraries it is linked to, by their sonames ("libc.so.6").</summary>
    public IReadOnlyList<string> Needed { get; private init; } = [];

    /// <summary>The symbol versions it needs, each with the library that defines it.</summary>
    public IReadOnlyList<(string Library, string Version)> Versions { get; private init; } = [];

    public static bool IsElf(ReadOnlySpan<byte> file) => file.StartsWith("\u007fELF"u8);

    /// <summary>Reads a file's needs; a file that isn't one it reads, or is damaged, throws a <see cref="PackageException"/>.</summary>
    public static Elf Read(string path)
    {
        var file = File.ReadAllBytes(path);
        if (!IsElf(file) || file.Length < 64 || file[4] != 2 || file[5] != 1) throw new PackageException($"{path} isn't a 64-bit little-endian ELF file.");
        try
        {
            return Read(file);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException or IndexOutOfRangeException)
        {
            throw new PackageException($"{path} is an ELF file whose parts are outside it.", ex);
        }
    }

    private static Elf Read(ReadOnlySpan<byte> file)
    {
        var programs = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(file[32..]));
        int programSize = BinaryPrimitives.ReadUInt16LittleEndian(file[54..]);
        int programCount = BinaryPrimitives.ReadUInt16LittleEndian(file[56..]);
        var loads = new List<(ulong Address, ulong Offset, ulong Length)>();
        var isProgram = false;
        ReadOnlySpan<byte> dynamic = [];
        for (var i = 0; i < programCount; i++)
        {
            var program = file.Slice(programs + (i * programSize), 56);
            var offset = BinaryPrimitives.ReadUInt64LittleEndian(program[8..]);
            var address = BinaryPrimitives.ReadUInt64LittleEndian(program[16..]);
            var length = BinaryPrimitives.ReadUInt64LittleEndian(program[32..]);
            switch (BinaryPrimitives.ReadInt32LittleEndian(program))
            {
                case ProgramLoad: loads.Add((address, offset, length)); break;
                case ProgramDynamic: dynamic = file.Slice(checked((int)offset), checked((int)length)); break;
                case ProgramInterpreter: isProgram = true; break;
            }
        }

        // The dynamic section speaks of addresses in the loaded image; the segments say where each is in the file.
        int InFile(long address)
        {
            foreach (var (start, offset, length) in loads)
            {
                if ((ulong)address >= start && (ulong)address - start < length) return checked((int)((ulong)address - start + offset));
            }
            throw new ArgumentOutOfRangeException(nameof(address));
        }

        var needed = new List<long>();
        long strings = -1, versions = -1, versionCount = 0;
        for (var at = 0; at + 16 <= dynamic.Length; at += 16)
        {
            var tag = BinaryPrimitives.ReadInt64LittleEndian(dynamic[at..]);
            var value = BinaryPrimitives.ReadInt64LittleEndian(dynamic[(at + 8)..]);
            if (tag == 0) break;
            if (tag == DynamicNeeded) needed.Add(value);
            else if (tag == DynamicStrings) strings = InFile(value);
            else if (tag == DynamicVersionNeeds) versions = InFile(value);
            else if (tag == DynamicVersionNeedCount) versionCount = value;
        }
        if (strings < 0) return new Elf { IsProgram = isProgram };

        var names = file[(int)strings..];
        var found = new List<(string, string)>();
        for (var at = (int)versions; versions >= 0 && versionCount > 0; versionCount--)
        {
            // Elfxx_Verneed: version, count, file, first auxiliary, next; Elfxx_Vernaux: hash, flags, other, name, next.
            var need = file.Slice(at, 16);
            var library = Name(names, BinaryPrimitives.ReadUInt32LittleEndian(need[4..]));
            var auxiliary = checked(at + (int)BinaryPrimitives.ReadUInt32LittleEndian(need[8..]));
            for (int count = BinaryPrimitives.ReadUInt16LittleEndian(need[2..]); count > 0; count--)
            {
                var entry = file.Slice(auxiliary, 16);
                found.Add((library, Name(names, BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]))));
                auxiliary = checked(auxiliary + (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]));
            }
            var next = (int)BinaryPrimitives.ReadUInt32LittleEndian(need[12..]);
            if (next == 0) break;
            at = checked(at + next);
        }
        var libraries = new List<string>();
        foreach (var offset in needed) libraries.Add(Name(names, checked((uint)offset)));
        return new Elf { IsProgram = isProgram, Needed = libraries, Versions = found };
    }

    private static string Name(ReadOnlySpan<byte> strings, uint offset)
    {
        var name = strings[checked((int)offset)..];
        return Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]);
    }
}
