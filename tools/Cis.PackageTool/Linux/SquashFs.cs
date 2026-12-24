using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Cis.PackageTool;

/// <summary>
/// A squashfs 4.0 file system, the compressed read-only one an AppImage carries, written without mksquashfs: zlib
/// blocks of 128 KiB, everything owned by root. Of the format's options it uses the plainest: no fragments (a file's
/// end is a block of its own), no extended attributes and no export table, each marked absent as the format asks.
/// </summary>
/// <remarks>
/// The layout: the superblock, the files' blocks, the inode table, the directory table, the table of owners. The two
/// tables are streams cut into metadata blocks of 8 KiB, compressed each by itself; an inode is found by where its
/// block starts in the compressed table and where it is in the block. Folders come after what is in them, as a
/// folder's listing gives where its entries' inodes are.
/// </remarks>
internal static class SquashFs
{
    private const int BlockSize = 128 * 1024;
    private const int SuperblockLength = 96;
    private const long Absent = -1;

    /// <summary>Set in a data block's length when the block is stored as it is, compressing not having made it smaller.</summary>
    private const uint StoredBlock = 1 << 24;

    private const int DirectoryType = 1;
    private const int FileType = 2;
    private const int LinkType = 3;
    private const int LongDirectoryType = 8;

    private sealed class Node(string name, PackageEntry? entry)
    {
        public string Name { get; } = name;

        public PackageEntry? Entry { get; } = entry;

        public SortedDictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);

        public int Number { get; set; }

        /// <summary>Where its inode is: its metadata block in the high bits, the offset in the block in the low 16.</summary>
        public long Reference { get; set; }

        public int Type => Entry is null || Entry.IsDirectory ? DirectoryType : Entry.IsLink ? LinkType : FileType;
    }

    /// <summary>
    /// Writes the file system of <paramref name="entries"/> (each folder before what is in it) to <paramref name="output"/>
    /// from where it is; returns its length, a multiple of 4096.
    /// </summary>
    public static long Write(Stream output, IEnumerable<PackageEntry> entries, DateTimeOffset time)
    {
        var start = output.Position;
        var root = new Node("", null);
        var count = 1;
        foreach (var entry in entries)
        {
            var folder = root;
            var parts = entry.Path.Split('/');
            foreach (var part in parts.AsSpan(..^1)) folder = folder.Children[part];
            var name = parts[^1];
            if (Encoding.UTF8.GetByteCount(name) > 256) throw new PackageException($"'{name}' is longer than a file's name can be.");
            folder.Children.Add(name, new Node(name, entry));
            count++;
        }

        output.Write(new byte[SuperblockLength]);
        var inodes = new MetadataWriter();
        var directories = new MetadataWriter();
        var number = 0;
        Number(root, ref number);
        WriteNode(root, parent: count + 1, output, start, inodes, directories, checked((uint)time.ToUnixTimeSeconds()));

        var inodeTable = output.Position - start;
        inodes.Finish(output);
        var directoryTable = output.Position - start;
        directories.Finish(output);
        // The owners' table: root alone, in a metadata block whose place the table gives.
        var owners = new MetadataWriter();
        owners.Write(new byte[4]);
        var ownersBlock = output.Position - start;
        owners.Finish(output);
        var ownersTable = output.Position - start;
        output.Write(Bytes(ownersBlock));
        var used = output.Position - start;
        output.Write(new byte[(4096 - (int)(used % 4096)) % 4096]);
        var end = output.Position;

        var super = new byte[SuperblockLength];
        BinaryPrimitives.WriteUInt32LittleEndian(super, 0x73717368);
        BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(4), count);
        BinaryPrimitives.WriteUInt32LittleEndian(super.AsSpan(8), checked((uint)time.ToUnixTimeSeconds()));
        BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(12), BlockSize);
        BinaryPrimitives.WriteInt16LittleEndian(super.AsSpan(20), 1); // zlib
        BinaryPrimitives.WriteInt16LittleEndian(super.AsSpan(22), 17); // the block size's logarithm
        BinaryPrimitives.WriteInt16LittleEndian(super.AsSpan(24), 0x0010 | 0x0200); // no fragments, no extended attributes
        BinaryPrimitives.WriteInt16LittleEndian(super.AsSpan(26), 1); // owners
        BinaryPrimitives.WriteInt16LittleEndian(super.AsSpan(28), 4);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(32), root.Reference);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(40), used);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(48), ownersTable);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(56), Absent);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(64), inodeTable);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(72), directoryTable);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(80), Absent);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(88), Absent);
        output.Position = start;
        output.Write(super);
        output.Position = end;
        return end - start;
    }

    /// <summary>Numbers the inodes from 1, a folder's own after its entries'.</summary>
    private static void Number(Node node, ref int number)
    {
        foreach (var child in node.Children.Values) Number(child, ref number);
        node.Number = ++number;
    }

    private static void WriteNode(Node node, int parent, Stream output, long start, MetadataWriter inodes, MetadataWriter directories, uint time)
    {
        foreach (var child in node.Children.Values) WriteNode(child, node.Number, output, start, inodes, directories, time);

        var body = new MemoryStream();
        var type = node.Type;
        switch (type)
        {
            case FileType:
                var blocks = WriteBlocks(node.Entry!, output);
                var first = output.Position - start - blocks.Sum(b => (long)(b & ~StoredBlock));
                if (first > uint.MaxValue || node.Entry!.Length > uint.MaxValue) throw new PackageException("The app is larger than the four gigabytes an AppImage's plain files hold.");
                body.Write(Bytes((uint)first));
                body.Write(Bytes(uint.MaxValue)); // no fragment
                body.Write(Bytes(0u));
                body.Write(Bytes((uint)node.Entry!.Length));
                foreach (var block in blocks) body.Write(Bytes(block));
                break;
            case LinkType:
                var target = Encoding.UTF8.GetBytes(node.Entry!.Target!);
                body.Write(Bytes(1u));
                body.Write(Bytes((uint)target.Length));
                body.Write(target);
                break;
            default:
                var (block0, offset, length) = WriteListing(node, directories);
                var links = (uint)(2 + node.Children.Values.Count(c => c.Type == DirectoryType));
                // The length counts three bytes for '.' and '..', which the listing leaves out.
                if (length + 3 <= ushort.MaxValue)
                {
                    body.Write(Bytes((uint)block0));
                    body.Write(Bytes(links));
                    body.Write(Bytes((ushort)(length + 3)));
                    body.Write(Bytes((ushort)offset));
                    body.Write(Bytes((uint)parent));
                }
                else
                {
                    type = LongDirectoryType;
                    body.Write(Bytes(links));
                    body.Write(Bytes((uint)(length + 3)));
                    body.Write(Bytes((uint)block0));
                    body.Write(Bytes((uint)parent));
                    body.Write(Bytes((ushort)0)); // no index
                    body.Write(Bytes((ushort)offset));
                    body.Write(Bytes(uint.MaxValue)); // no extended attributes
                }
                break;
        }

        node.Reference = inodes.Position;
        var mode = (int)(node.Entry?.Mode ?? PackageEntry.FolderMode);
        inodes.Write([.. Bytes((ushort)type), .. Bytes((ushort)mode), .. Bytes((ushort)0), .. Bytes((ushort)0), .. Bytes(time), .. Bytes((uint)node.Number)]);
        inodes.Write(body.ToArray());
    }

    /// <summary>A file's blocks, each compressed when that makes it smaller; their lengths as an inode lists them.</summary>
    private static List<uint> WriteBlocks(PackageEntry entry, Stream output)
    {
        var lengths = new List<uint>();
        var buffer = new byte[BlockSize];
        using var content = entry.Open();
        for (int read; (read = content.ReadAtLeast(buffer, BlockSize, throwOnEndOfStream: false)) > 0;)
        {
            var packed = Compress(buffer.AsSpan(0, read));
            if (packed.Length < read)
            {
                output.Write(packed);
                lengths.Add((uint)packed.Length);
            }
            else
            {
                output.Write(buffer, 0, read);
                lengths.Add((uint)read | StoredBlock);
            }
        }
        return lengths;
    }

    /// <summary>
    /// A folder's listing: runs of at most 256 entries whose inodes start in one metadata block and whose numbers are
    /// near the run's first (a signed 16-bit difference), each run behind a header.
    /// </summary>
    private static (long Block, int Offset, int Length) WriteListing(Node folder, MetadataWriter directories)
    {
        var position = directories.Position;
        var length = 0;
        var children = folder.Children.Values.ToList();
        for (var from = 0; from < children.Count;)
        {
            var block = children[from].Reference >> 16;
            var number = children[from].Number;
            var to = from + 1;
            while (to < children.Count && to - from < 256 && children[to].Reference >> 16 == block && children[to].Number - number <= short.MaxValue) to++;
            var run = new MemoryStream();
            run.Write(Bytes((uint)(to - from - 1)));
            run.Write(Bytes((uint)block));
            run.Write(Bytes((uint)number));
            for (; from < to; from++)
            {
                var child = children[from];
                var name = Encoding.UTF8.GetBytes(child.Name);
                run.Write(Bytes((ushort)(child.Reference & 0xFFFF)));
                run.Write(Bytes((ushort)(child.Number - number)));
                run.Write(Bytes((ushort)child.Type));
                run.Write(Bytes((ushort)(name.Length - 1)));
                run.Write(name);
            }
            directories.Write(run.ToArray());
            length += (int)run.Length;
        }
        return (position >> 16, (int)(position & 0xFFFF), length);
    }

    private static byte[] Compress(ReadOnlySpan<byte> data)
    {
        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(data);
        return packed.ToArray();
    }

    private static byte[] Bytes(ushort value) => [(byte)value, (byte)(value >> 8)];

    private static byte[] Bytes(uint value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];

    private static byte[] Bytes(long value) => [.. Bytes((uint)value), .. Bytes((uint)(value >> 32))];

    /// <summary>A table's stream, cut into metadata blocks: 8 KiB each before compression, behind two bytes of length.</summary>
    private sealed class MetadataWriter
    {
        private const int Size = 8192;

        /// <summary>Set in the length when the block is stored as it is.</summary>
        private const int Stored = 0x8000;

        private readonly ArrayBufferWriter<byte> _written = new();
        private readonly byte[] _block = new byte[Size];
        private int _filled;

        /// <summary>Where the next byte goes: its block's start in the table as written, and its offset in the block.</summary>
        public long Position => ((long)_written.WrittenCount << 16) | (uint)_filled;

        public void Write(ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                var taken = Math.Min(data.Length, Size - _filled);
                data[..taken].CopyTo(_block.AsSpan(_filled));
                _filled += taken;
                data = data[taken..];
                if (_filled == Size) Flush();
            }
        }

        public void Finish(Stream output)
        {
            if (_filled > 0) Flush();
            output.Write(_written.WrittenSpan);
        }

        private void Flush()
        {
            var block = _block.AsSpan(0, _filled);
            var packed = Compress(block);
            if (packed.Length < block.Length)
            {
                _written.Write(Bytes((ushort)packed.Length));
                _written.Write(packed);
            }
            else
            {
                _written.Write(Bytes((ushort)(block.Length | Stored)));
                _written.Write(block);
            }
            _filled = 0;
        }
    }
}
