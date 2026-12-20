using System.Buffers.Binary;
using Cis.Graphics;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// A named instance's axis values, read from its font's <c>fvar</c> table: fontconfig tells which instance a face is
/// (the number in its index's upper half) but not where it sits on the axes, which layout needs to draw it.
/// </summary>
/// <remarks>
/// Only the file's table directory and its <c>fvar</c> table are read, each bounded; a file that isn't what it says
/// (no such face or instance, a table out of the file) gives no values, as a static face has none.
/// </remarks>
internal static class NamedInstances
{
    private const uint CollectionTag = 0x74746366; // 'ttcf'
    private const uint FvarTag = 0x66766172; // 'fvar'

    /// <summary>More tables than a font has (the directory's count is not trusted).</summary>
    private const int MaxTables = 1024;

    /// <summary>Larger than any <c>fvar</c> (64 axes of 20 bytes and thousands of instances fit in far less).</summary>
    private const int MaxFvarLength = 1 << 20;

    /// <summary>
    /// The values on each axis of instance <paramref name="instance"/> (from 1, as fontconfig numbers them) of the face
    /// at <paramref name="face"/> in the file at <paramref name="path"/>, sorted by tag; empty for the instance at every
    /// axis's default, and when the file can't be read or has no such instance.
    /// </summary>
    public static FontVariation[] Read(string path, int face, int instance)
    {
        if (instance <= 0) return [];
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Read(file, face, instance);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static FontVariation[] Read(SafeFileHandle file, int face, int instance)
    {
        Span<byte> header = stackalloc byte[12];
        long directory = 0;
        if (!ReadAt(file, 0, header)) return [];
        if (BinaryPrimitives.ReadUInt32BigEndian(header) == CollectionTag)
        {
            if ((uint)face >= BinaryPrimitives.ReadUInt32BigEndian(header[8..])) return [];
            Span<byte> offset = stackalloc byte[4];
            if (!ReadAt(file, 12 + (4L * face), offset)) return [];
            directory = BinaryPrimitives.ReadUInt32BigEndian(offset);
            if (!ReadAt(file, directory, header)) return [];
        }
        else if (face != 0)
        {
            return [];
        }
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
        if (tableCount > MaxTables) return [];
        var records = new byte[16 * tableCount];
        if (!ReadAt(file, directory + 12, records)) return [];
        for (var i = 0; i < tableCount; i++)
        {
            var record = records.AsSpan(16 * i, 16);
            if (BinaryPrimitives.ReadUInt32BigEndian(record) != FvarTag) continue;
            var length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if (length > MaxFvarLength) return [];
            var fvar = new byte[length];
            return ReadAt(file, BinaryPrimitives.ReadUInt32BigEndian(record[8..]), fvar) ? Instance(fvar, instance - 1) : [];
        }
        return [];
    }

    /// <summary>The values of the instance at <paramref name="index"/> (from 0) of an <c>fvar</c> table; empty at the defaults, or if it has none.</summary>
    internal static FontVariation[] Instance(ReadOnlySpan<byte> fvar, int index)
    {
        if (fvar.Length < 16 || BinaryPrimitives.ReadUInt16BigEndian(fvar) != 1) return [];
        int axesOffset = BinaryPrimitives.ReadUInt16BigEndian(fvar[4..]);
        int axisCount = BinaryPrimitives.ReadUInt16BigEndian(fvar[8..]);
        int axisSize = BinaryPrimitives.ReadUInt16BigEndian(fvar[10..]);
        int instanceCount = BinaryPrimitives.ReadUInt16BigEndian(fvar[12..]);
        int instanceSize = BinaryPrimitives.ReadUInt16BigEndian(fvar[14..]);
        if (axisCount == 0 || axisSize < 20 || instanceSize < 4 + (4 * axisCount) || (uint)index >= (uint)instanceCount) return [];
        var instanceOffset = (long)axesOffset + ((long)axisCount * axisSize) + ((long)index * instanceSize);
        if (instanceOffset + 4 + (4L * axisCount) > fvar.Length) return [];
        var coordinates = fvar.Slice((int)instanceOffset + 4, 4 * axisCount);
        var variations = new FontVariation[axisCount];
        var atDefaults = true;
        for (var i = 0; i < axisCount; i++)
        {
            var axis = fvar.Slice(axesOffset + (i * axisSize), 20);
            var value = Fixed(coordinates[(4 * i)..]);
            variations[i] = new FontVariation(TagName(BinaryPrimitives.ReadUInt32BigEndian(axis)), value);
            atDefaults &= value == Fixed(axis[8..]);
        }
        if (atDefaults) return [];
        Array.Sort(variations, static (a, b) => string.CompareOrdinal(a.Tag, b.Tag));
        return variations;
    }

    private static float Fixed(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32BigEndian(data) / 65536f;

    private static string TagName(uint tag) =>
        string.Create(4, tag, static (span, t) =>
        {
            for (var i = 0; i < 4; i++) span[i] = (char)((t >> (24 - (8 * i))) & 0xFF);
        });

    /// <summary>Reads all of <paramref name="into"/> from <paramref name="offset"/>; false if the file ends first.</summary>
    private static bool ReadAt(SafeFileHandle file, long offset, Span<byte> into)
    {
        while (into.Length > 0)
        {
            var read = RandomAccess.Read(file, into, offset);
            if (read <= 0) return false;
            into = into[read..];
            offset += read;
        }
        return true;
    }
}
