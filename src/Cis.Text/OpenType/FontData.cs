namespace Cis.Text;

/// <summary>
/// The bytes of a font file, as faces are read from it: all of it in memory (<see cref="MemoryFontData"/>), or a file
/// on disk read a range at a time (<see cref="FileFontData"/>), so that loading one face of a collection reads that
/// face's tables and not the others'.
/// </summary>
internal abstract class FontData
{
    /// <summary>The length of the data, which bounds every table the file's directories may declare.</summary>
    public abstract long Length { get; }

    /// <summary>The <paramref name="length"/> bytes at <paramref name="offset"/>, cut short where the data ends.</summary>
    public abstract FontBytes Read(long offset, long length);

    /// <summary>The range of <paramref name="length"/> bytes at <paramref name="offset"/> clipped to the data.</summary>
    protected (long Offset, long Length) Clip(long offset, long length)
    {
        if (offset < 0 || length < 0 || offset >= Length) return (0, 0);
        return (offset, Math.Min(length, Length - offset));
    }
}

/// <summary>Font data held in memory: read from a file, mapped, or given by the app.</summary>
internal sealed class MemoryFontData(ReadOnlyMemory<byte> memory) : FontData
{
    private readonly FontBytes _bytes = new(memory);

    public override long Length => _bytes.Length;

    public override FontBytes Read(long offset, long length)
    {
        (offset, length) = Clip(offset, length);
        return _bytes.Slice(offset, length);
    }
}

/// <summary>
/// A font file on disk read a range at a time, for files that may not be mapped (see
/// <see cref="FontFile.LoadFace(string, string, string?, bool)"/>): the faces loaded from it hold only their own
/// tables, rather than the whole file, which for a large collection is many times more. Each range is read once and
/// kept, so faces that share tables share their bytes.
/// </summary>
/// <remarks>
/// <para>
/// The file is opened for each read and closed after it, so nothing stays open for the life of the faces. A file that
/// changes on disk between reads may give data that fails to load as malformed, as a file that changed between two
/// whole reads would; every read is still bounds-checked, so a face never reads outside what was read for it.
/// </para>
/// <para>
/// Ranges are read as the file's directories declare them. A valid file's never overlap (headers, directories and
/// tables each have their own bytes, and tables faces share are read once), so they add up to no more than the file;
/// a malformed or hostile file can declare many large ones that overlap, which read separately would come to many
/// times the file. So once the ranges read would come to more than the file, it is read whole, once, and every later
/// range is a slice of it: what is read from a file never exceeds twice its length.
/// </para>
/// <para>Safe to use from several threads.</para>
/// </remarks>
internal sealed class FileFontData : FontData
{
    private readonly string _path;
    private readonly long _length;
    private readonly Lock _lock = new();
    private readonly Dictionary<(long Offset, long Length), ReadOnlyMemory<byte>> _ranges = new();
    private long _bytesRead;
    private ReadOnlyMemory<byte>? _whole;

    /// <exception cref="IOException">The file can't be read, or is too long to hold a font this library reads.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read.</exception>
    public FileFontData(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _path = Path.GetFullPath(path);
        // As File.ReadAllBytes would: a missing file is missing now, not at the first read.
        using var handle = File.OpenHandle(_path);
        _length = RandomAccess.GetLength(handle);
        if (_length > Array.MaxLength) throw new IOException($"The font file is {_length} bytes; at most {Array.MaxLength} are supported.");
    }

    public override long Length => _length;

    /// <summary>The bytes read from the file so far, each range counted once, and the whole file once if it was read.</summary>
    public long BytesRead
    {
        get
        {
            lock (_lock) return _bytesRead;
        }
    }

    public override FontBytes Read(long offset, long length)
    {
        (offset, length) = Clip(offset, length);
        if (length == 0) return default;
        lock (_lock)
        {
            if (_ranges.TryGetValue((offset, length), out var bytes)) return new FontBytes(bytes);
            if (_whole is null && _bytesRead + length > _length)
            {
                _whole = ReadFile(0, (int)_length);
                _bytesRead += _length;
            }
            if (_whole is { } whole)
            {
                // Cut short if the file shrank before it was read whole.
                var start = (int)Math.Min(offset, whole.Length);
                return new FontBytes(whole.Slice(start, (int)Math.Min(length, whole.Length - start)));
            }
            bytes = ReadFile(offset, (int)length);
            _ranges.Add((offset, length), bytes);
            _bytesRead += length;
            return new FontBytes(bytes);
        }
    }

    /// <summary>Reads a range, cut short if the file shrank since it was opened.</summary>
    private ReadOnlyMemory<byte> ReadFile(long offset, int length)
    {
        var buffer = new byte[length];
        using var handle = File.OpenHandle(_path);
        var filled = 0;
        while (filled < length)
        {
            var read = RandomAccess.Read(handle, buffer.AsSpan(filled), offset + filled);
            if (read == 0) break;
            filled += read;
        }
        return buffer.AsMemory(0, filled);
    }
}
