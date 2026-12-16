using System.Buffers;
using System.IO.MemoryMappedFiles;

namespace Cis.Text;

/// <summary>
/// A font file mapped into memory, read-only: only the pages that are read get loaded, and the system can drop them
/// again under memory pressure, which matters for collections of hundreds of megabytes such as emoji and CJK fonts.
/// </summary>
/// <remarks>
/// <para>
/// Mappings are kept for the life of the process, one per path. Spans over the data are handed to readers on any
/// thread with nothing tracking them, so no point could be proven safe to unmap: an unmapped page read through a
/// stale span would crash rather than throw. Keeping them costs only address space.
/// </para>
/// <para>
/// Map only files that cannot change or go away while the app runs (on the system's own read-only volume): a mapped
/// file truncated or unmounted under the process makes the next read of a lost page fault, which no exception
/// handler can catch.
/// </para>
/// </remarks>
internal sealed unsafe class MappedFontData : MemoryManager<byte>
{
    private static readonly Dictionary<string, MappedFontData> s_mapped = new(StringComparer.Ordinal);
    private static readonly Lock s_lock = new();

    // Kept reachable so the mapping is never released.
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _pointer;
    private readonly int _length;

    private MappedFontData(string path)
    {
        var length = new FileInfo(path).Length;
        if (length < 12) InvalidFontException.Throw("The data is too short to be a font.");
        if (length > int.MaxValue) InvalidFontException.Throw($"The font file is {length} bytes; at most {int.MaxValue} are supported.");
        _length = (int)length;
        // Shared for deleting too: on Windows a file open without it can't be deleted, where on Unix unlinking one that is
        // mapped is always allowed; either way the mapping keeps the data. The mapping owns the stream from here.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            _file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
        _view = _file.CreateViewAccessor(0, _length, MemoryMappedFileAccess.Read);
        byte* pointer = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _pointer = pointer + _view.PointerOffset;
    }

    /// <summary>The file at <paramref name="path"/>, mapped once and shared by every later call for the same file.</summary>
    /// <exception cref="InvalidFontException">The file is too short to be a font, or too large to read.</exception>
    public static ReadOnlyMemory<byte> Map(string path)
    {
        var fullPath = Path.GetFullPath(path);
        lock (s_lock)
        {
            if (!s_mapped.TryGetValue(fullPath, out var data))
            {
                data = new MappedFontData(fullPath);
                s_mapped.Add(fullPath, data);
            }
            return data.Memory;
        }
    }

    public override Span<byte> GetSpan() => new(_pointer, _length);

    public override MemoryHandle Pin(int elementIndex = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elementIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(elementIndex, _length);
        return new MemoryHandle(_pointer + elementIndex);
    }

    public override void Unpin()
    {
        // The mapping never moves or goes away.
    }

    protected override void Dispose(bool disposing)
    {
        // Never unmapped: see the remarks.
    }
}
