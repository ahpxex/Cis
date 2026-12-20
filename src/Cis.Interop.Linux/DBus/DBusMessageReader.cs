using System.Buffers.Binary;
using System.Text;
using System.Text.Unicode;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>
/// Reads values from a message's body (or any marshalled data) in order, in the byte order it was written in. Every
/// read checks what it reads: it stays within the data, padding is zeros, booleans are 0 or 1, strings are UTF-8 with
/// no NUL, names and signatures are valid, arrays fit; anything else throws <see cref="InvalidDBusMessageException"/>.
/// </summary>
/// <remarks>
/// The reader doesn't follow the body's signature itself: check <see cref="DBusMessage.Signature"/> (with
/// <see cref="DBusMessage.ExpectSignature(string)"/>) before reading, then read in its order. A connection has already
/// checked that a received body matches its signature, so the reads that follow the signature succeed.
/// </remarks>
internal ref struct DBusMessageReader
{
    private readonly ReadOnlySpan<byte> _data;
    private readonly bool _bigEndian;
    private readonly DBusMessage? _message;
    private readonly int _unixFdCount;
    private int _position;

    /// <param name="data">The data, starting at an offset aligned to 8 (a body, or a whole message).</param>
    /// <param name="bigEndian">Whether the data was written big-endian (a message starting with <c>B</c>).</param>
    /// <param name="message">The message whose descriptors <see cref="ReadUnixFd"/> hands out; null if none.</param>
    /// <param name="unixFdCount">How many descriptors came with the data.</param>
    public DBusMessageReader(ReadOnlySpan<byte> data, bool bigEndian, DBusMessage? message = null, int unixFdCount = 0)
    {
        _data = data;
        _bigEndian = bigEndian;
        _message = message;
        _unixFdCount = unixFdCount;
    }

    /// <summary>The offset of the next read.</summary>
    public int Position
    {
        readonly get => _position;
        set
        {
            if ((uint)value > (uint)_data.Length) throw new ArgumentOutOfRangeException(nameof(value));
            _position = value;
        }
    }

    /// <summary>Whether everything has been read.</summary>
    public readonly bool IsAtEnd => _position == _data.Length;

    public byte ReadByte()
    {
        var bytes = Take(1, 1);
        return bytes[0];
    }

    public bool ReadBoolean()
    {
        var value = ReadUInt32Core();
        return value switch
        {
            0 => false,
            1 => true,
            _ => throw Invalid($"A boolean is 0 or 1, not {value}."),
        };
    }

    public short ReadInt16()
    {
        var bytes = Take(2, 2);
        return _bigEndian ? BinaryPrimitives.ReadInt16BigEndian(bytes) : BinaryPrimitives.ReadInt16LittleEndian(bytes);
    }

    public ushort ReadUInt16()
    {
        var bytes = Take(2, 2);
        return _bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    public int ReadInt32() => (int)ReadUInt32Core();

    public uint ReadUInt32() => ReadUInt32Core();

    public long ReadInt64() => (long)ReadUInt64();

    public ulong ReadUInt64()
    {
        var bytes = Take(8, 8);
        return _bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    public double ReadDouble() => BitConverter.UInt64BitsToDouble(ReadUInt64());

    public string ReadString() => Encoding.UTF8.GetString(ReadStringUtf8());

    /// <summary>A string's UTF-8 bytes, without its terminating NUL; checked to be valid UTF-8 without NUL.</summary>
    public ReadOnlySpan<byte> ReadStringUtf8()
    {
        var text = ReadText();
        if (!Utf8.IsValid(text)) throw Invalid("A string isn't valid UTF-8.");
        return text;
    }

    public string ReadObjectPath() => Encoding.ASCII.GetString(ReadObjectPathUtf8());

    public ReadOnlySpan<byte> ReadObjectPathUtf8()
    {
        var path = ReadText();
        if (!DBusNames.IsObjectPath(path)) throw Invalid($"\"{Printable(path)}\" isn't a valid object path.");
        return path;
    }

    public string ReadSignature() => Encoding.ASCII.GetString(ReadSignatureUtf8());

    /// <summary>A signature's bytes (ASCII), without its terminating NUL; checked to be valid.</summary>
    public ReadOnlySpan<byte> ReadSignatureUtf8()
    {
        var length = Take(1, 1)[0];
        var bytes = Take(length + 1, 1);
        if (bytes[length] != 0) throw Invalid("A signature isn't followed by a NUL byte.");
        var signature = bytes[..length];
        if (!DBusSignature.IsValid(signature)) throw Invalid($"\"{Printable(signature)}\" isn't a valid signature.");
        return signature;
    }

    /// <summary>The descriptor a <c>h</c> value refers to; the caller owns the handle (each can be taken once).</summary>
    public SafeFileHandle ReadUnixFd()
    {
        var index = ReadUnixFdIndex();
        return _message is null ? throw Invalid("The data came with no file descriptors to hand out.") : _message.TakeUnixFd(index);
    }

    /// <summary>The index a <c>h</c> value holds, checked to be one of the descriptors that came with the data.</summary>
    public int ReadUnixFdIndex()
    {
        var index = ReadUInt32Core();
        if (index >= (uint)_unixFdCount) throw Invalid($"A file descriptor index is {index}, but the message carries {_unixFdCount}.");
        return (int)index;
    }

    /// <summary>
    /// Starts an array of <paramref name="elementType"/> (for an array of structs or dictionary entries, those):
    /// reads its length and padding and returns where it ends, to pass to <see cref="HasNext(int)"/>.
    /// </summary>
    public int BeginArray(DBusType elementType)
    {
        var length = ReadUInt32Core();
        if (length > DBusMessage.MaxArrayLength) throw Invalid($"An array of {length} bytes is longer than the {DBusMessage.MaxArrayLength} allowed.");
        Align(DBusTypes.Alignment((byte)elementType));
        if (length > (uint)(_data.Length - _position)) throw Invalid($"An array of {length} bytes runs past the end of the data.");
        return _position + (int)length;
    }

    /// <summary>Whether the array that ends at <paramref name="arrayEnd"/> has another item to read.</summary>
    public readonly bool HasNext(int arrayEnd)
    {
        if (_position > arrayEnd) throw Invalid("An array's last item runs past the array's length.");
        return _position < arrayEnd;
    }

    /// <summary>Starts a struct (aligns to 8); read its fields in order.</summary>
    public void BeginStruct() => Align(8);

    /// <summary>Starts a dictionary entry (aligns to 8); read its key, then its value.</summary>
    public void BeginDictEntry() => Align(8);

    /// <summary>Starts a variant: returns the signature of the value it holds, which comes next.</summary>
    public ReadOnlySpan<byte> BeginVariant()
    {
        var signature = ReadSignatureUtf8();
        if (!DBusSignature.IsSingleCompleteType(signature)) throw Invalid($"A variant's signature \"{Printable(signature)}\" isn't one complete type.");
        return signature;
    }

    /// <summary>The value a variant holds, whatever its type.</summary>
    public DBusValue ReadVariant() => ReadVariant(depth: 0).AsVariant();

    /// <summary>A whole array of bytes (<c>ay</c>), without copying.</summary>
    public ReadOnlySpan<byte> ReadBytes()
    {
        var end = BeginArray(DBusType.Byte);
        var bytes = _data[_position..end];
        _position = end;
        return bytes;
    }

    /// <summary>A value of type <paramref name="signature"/> (one complete type), whatever it is.</summary>
    public DBusValue ReadValue(scoped ReadOnlySpan<byte> signature)
    {
        if (!DBusSignature.IsSingleCompleteType(signature)) throw new ArgumentException("A value's signature is one complete type.", nameof(signature));
        return ReadValue(signature, depth: 0);
    }

    /// <inheritdoc cref="ReadValue(ReadOnlySpan{byte})"/>
    public DBusValue ReadValue(string signature)
    {
        DBusSignature.ValidateSingle(signature, nameof(signature));
        Span<byte> bytes = stackalloc byte[signature.Length];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)signature[i];
        return ReadValue(bytes, depth: 0);
    }

    /// <summary>
    /// Reads past a value of each complete type in <paramref name="signature"/>, checking it as reading it would:
    /// this is how a received message's whole body is checked before it is delivered.
    /// </summary>
    public void Skip(scoped ReadOnlySpan<byte> signature)
    {
        for (var start = 0; start < signature.Length;)
        {
            var end = DBusSignature.CompleteTypeEnd(signature, start);
            Skip(signature[start..end], depth: 0);
            start = end;
        }
    }

    private void Skip(scoped ReadOnlySpan<byte> type, int depth)
    {
        switch (type[0])
        {
            case (byte)'y': Take(1, 1); break;
            case (byte)'b': ReadBoolean(); break;
            case (byte)'n' or (byte)'q': Take(2, 2); break;
            case (byte)'i' or (byte)'u': Take(4, 4); break;
            case (byte)'h': ReadUnixFdIndex(); break;
            case (byte)'x' or (byte)'t' or (byte)'d': Take(8, 8); break;
            case (byte)'s': ReadStringUtf8(); break;
            case (byte)'o': ReadObjectPathUtf8(); break;
            case (byte)'g': ReadSignatureUtf8(); break;
            case (byte)'v':
                CheckDepth(depth + 1);
                Skip(BeginVariant(), depth + 1);
                break;
            case (byte)'a':
                CheckDepth(depth + 1);
                var element = type[1..];
                var end = BeginArray((DBusType)element[0]);
                if (element[0] == (byte)'y')
                {
                    _position = end;
                    break;
                }
                while (HasNext(end)) Skip(element, depth + 1);
                break;
            default:
                // A struct or dictionary entry: its fields are the complete types between the brackets.
                CheckDepth(depth + 1);
                Align(8);
                for (var start = 1; start < type.Length - 1;)
                {
                    var fieldEnd = DBusSignature.CompleteTypeEnd(type, start);
                    Skip(type[start..fieldEnd], depth + 1);
                    start = fieldEnd;
                }
                break;
        }
    }

    private DBusValue ReadVariant(int depth)
    {
        CheckDepth(depth + 1);
        var signature = BeginVariant();
        return DBusValue.FromRead("v", 0, new[] { ReadValue(signature, depth + 1) });
    }

    private DBusValue ReadValue(scoped ReadOnlySpan<byte> type, int depth)
    {
        switch (type[0])
        {
            case (byte)'y': return DBusValue.Byte(ReadByte());
            case (byte)'b': return DBusValue.Boolean(ReadBoolean());
            case (byte)'n': return DBusValue.Int16(ReadInt16());
            case (byte)'q': return DBusValue.UInt16(ReadUInt16());
            case (byte)'i': return DBusValue.Int32(ReadInt32());
            case (byte)'u': return DBusValue.UInt32(ReadUInt32());
            case (byte)'x': return DBusValue.Int64(ReadInt64());
            case (byte)'t': return DBusValue.UInt64(ReadUInt64());
            case (byte)'d': return DBusValue.Double(ReadDouble());
            case (byte)'s': return DBusValue.FromRead("s", 0, ReadString());
            case (byte)'o': return DBusValue.FromRead("o", 0, ReadObjectPath());
            case (byte)'g': return DBusValue.FromRead("g", 0, ReadSignature());
            case (byte)'h': return DBusValue.UnixFd(ReadUnixFd());
            case (byte)'v': return ReadVariant(depth);
            case (byte)'a':
                {
                    CheckDepth(depth + 1);
                    var element = type[1..];
                    if (element[0] == (byte)'y') return DBusValue.FromRead("ay", 0, ReadBytes().ToArray());
                    var end = BeginArray((DBusType)element[0]);
                    var items = new List<DBusValue>();
                    while (HasNext(end)) items.Add(ReadValue(element, depth + 1));
                    return DBusValue.FromRead(Encoding.ASCII.GetString(type), 0, items.ToArray());
                }
            default:
                {
                    CheckDepth(depth + 1);
                    Align(8);
                    var fields = new List<DBusValue>(2);
                    for (var start = 1; start < type.Length - 1;)
                    {
                        var fieldEnd = DBusSignature.CompleteTypeEnd(type, start);
                        fields.Add(ReadValue(type[start..fieldEnd], depth + 1));
                        start = fieldEnd;
                    }
                    return DBusValue.FromRead(Encoding.ASCII.GetString(type), 0, fields.ToArray());
                }
        }
    }

    private static void CheckDepth(int depth)
    {
        if (depth > DBusSignature.MaxValueDepth) throw Invalid($"Containers nest more than {DBusSignature.MaxValueDepth} deep.");
    }

    private uint ReadUInt32Core()
    {
        var bytes = Take(4, 4);
        return _bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    /// <summary>A string's or object path's bytes: its length, the bytes, a NUL, with no NUL among them.</summary>
    private ReadOnlySpan<byte> ReadText()
    {
        var length = ReadUInt32Core();
        if (length >= (uint)(_data.Length - _position)) throw Invalid($"A string of {length} bytes runs past the end of the data.");
        var bytes = Take((int)length + 1, 1);
        if (bytes[^1] != 0) throw Invalid("A string isn't followed by a NUL byte.");
        var text = bytes[..^1];
        if (text.Contains((byte)0)) throw Invalid("A string contains a NUL byte.");
        return text;
    }

    /// <summary>Aligns to <paramref name="alignment"/>, checking the padding is zeros, then takes <paramref name="count"/> bytes.</summary>
    private ReadOnlySpan<byte> Take(int count, int alignment)
    {
        Align(alignment);
        if (count > _data.Length - _position) throw Invalid("The data ends in the middle of a value.");
        var bytes = _data.Slice(_position, count);
        _position += count;
        return bytes;
    }

    private void Align(int alignment)
    {
        var padding = DBusTypes.Padding(_position, alignment);
        if (padding == 0) return;
        if (padding > _data.Length - _position) throw Invalid("The data ends in the middle of padding.");
        if (_data.Slice(_position, padding).ContainsAnyExcept((byte)0)) throw Invalid("Padding isn't zeros.");
        _position += padding;
    }

    private static string Printable(ReadOnlySpan<byte> bytes)
    {
        var text = Encoding.UTF8.GetString(bytes.Length > 64 ? bytes[..64] : bytes);
        return bytes.Length > 64 ? text + "..." : text;
    }

    private static InvalidDBusMessageException Invalid(string message) => new(message);
}
