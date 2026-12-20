using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Interop.Linux;

/// <summary>The four kinds of message.</summary>
internal enum DBusMessageType : byte
{
    MethodCall = 1,
    MethodReturn = 2,
    Error = 3,
    Signal = 4,
}

[Flags]
internal enum DBusMessageFlags : byte
{
    None = 0,

    /// <summary>The caller doesn't want a reply, not even an error.</summary>
    NoReplyExpected = 0x1,

    /// <summary>The bus mustn't start the destination's service to deliver the message.</summary>
    NoAutoStart = 0x2,

    /// <summary>The caller is prepared to wait while the callee asks the user to authorize the call.</summary>
    AllowInteractiveAuthorization = 0x4,
}

/// <summary>
/// Builds one outgoing message: its header (what kind, to which object, interface and member, its reply serial) and
/// its body, written value by value in the order of the body's signature, given up front. Each write is checked
/// against the signature, so a message that doesn't match its signature (which the bus would answer by dropping the
/// connection) can't be built: writing the wrong type, too many or too few values throws
/// <see cref="InvalidOperationException"/> where the mistake is made.
/// </summary>
/// <remarks>
/// Values are written in the machine's byte order. The body's buffer comes from <see cref="ArrayPool{T}.Shared"/>
/// and goes back when the message is sent (<see cref="DBusConnection.Send(DBusMessageWriter)"/> and the calls take the
/// writer and dispose of it) or disposed. A writer is used by one thread at a time.
/// </remarks>
internal sealed class DBusMessageWriter : IDisposable
{
    private const int InitialBodyCapacity = 256;

    /// <summary>Encodes strings as UTF-8, refusing unpaired surrogates rather than writing replacement characters.</summary>
    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _signature;
    private byte[] _body;
    private int _length;
    private byte[]? _header;
    private Frame[] _frames = new Frame[4];
    private int _depth;
    private readonly List<SafeHandle> _unixFds = [];
    private bool _disposed;

    private DBusMessageWriter(DBusMessageType type, string signature)
    {
        DBusSignature.Validate(signature, nameof(signature));
        MessageType = type;
        _signature = signature;
        _body = ArrayPool<byte>.Shared.Rent(InitialBodyCapacity);
        _frames[0] = new Frame { Kind = FrameKind.Body, Signature = signature, Position = 0, End = signature.Length };
    }

    /// <summary>A method call to <paramref name="member"/> of the object at <paramref name="path"/>.</summary>
    /// <param name="destination">The bus name to deliver it to; null on a connection to a peer rather than a bus.</param>
    /// <param name="interface">The interface the member belongs to; null leaves the callee to find a method of that name.</param>
    /// <param name="signature">The body's signature: the call's arguments, written next.</param>
    public static DBusMessageWriter MethodCall(string? destination, string path, string? @interface, string member, string signature = "")
    {
        if (destination is not null) DBusNames.ValidateBusName(destination, nameof(destination));
        DBusNames.ValidateObjectPath(path, nameof(path));
        if (@interface is not null) DBusNames.ValidateInterfaceName(@interface, nameof(@interface));
        DBusNames.ValidateMemberName(member, nameof(member));
        return new(DBusMessageType.MethodCall, signature) { Destination = destination, Path = path, Interface = @interface, Member = member };
    }

    /// <summary>A signal <paramref name="member"/> of <paramref name="interface"/>, emitted by the object at <paramref name="path"/>.</summary>
    /// <param name="destination">Null to broadcast it to everyone whose match rules take it; a bus name to send it to that connection alone.</param>
    public static DBusMessageWriter Signal(string path, string @interface, string member, string signature = "", string? destination = null)
    {
        DBusNames.ValidateObjectPath(path, nameof(path));
        DBusNames.ValidateInterfaceName(@interface, nameof(@interface));
        DBusNames.ValidateMemberName(member, nameof(member));
        if (destination is not null) DBusNames.ValidateBusName(destination, nameof(destination));
        return new(DBusMessageType.Signal, signature) { Path = path, Interface = @interface, Member = member, Destination = destination };
    }

    /// <summary>The reply to the call with serial <paramref name="replySerial"/> from <paramref name="destination"/> (its sender).</summary>
    public static DBusMessageWriter MethodReturn(uint replySerial, string? destination, string signature = "")
    {
        if (replySerial == 0) throw new ArgumentOutOfRangeException(nameof(replySerial), "Serial numbers start at 1.");
        if (destination is not null) DBusNames.ValidateBusName(destination, nameof(destination));
        return new(DBusMessageType.MethodReturn, signature) { ReplySerial = replySerial, Destination = destination };
    }

    /// <summary>An error answering the call with serial <paramref name="replySerial"/>, with <paramref name="message"/> as its one argument.</summary>
    public static DBusMessageWriter Error(uint replySerial, string? destination, string errorName, string? message)
    {
        if (replySerial == 0) throw new ArgumentOutOfRangeException(nameof(replySerial), "Serial numbers start at 1.");
        if (destination is not null) DBusNames.ValidateBusName(destination, nameof(destination));
        DBusNames.ValidateErrorName(errorName, nameof(errorName));
        var writer = new DBusMessageWriter(DBusMessageType.Error, message is null ? "" : "s") { ReplySerial = replySerial, Destination = destination, ErrorName = errorName };
        if (message is not null) writer.WriteString(message);
        return writer;
    }

    public DBusMessageType MessageType { get; }

    public DBusMessageFlags Flags { get; set; }

    public string? Path { get; private init; }

    public string? Interface { get; private init; }

    public string? Member { get; private init; }

    public string? ErrorName { get; private init; }

    public string? Destination { get; private init; }

    public uint ReplySerial { get; private init; }

    /// <summary>The body's signature.</summary>
    public string Signature => _signature;

    /// <summary>The body written so far.</summary>
    internal ReadOnlySpan<byte> Body => _body.AsSpan(0, _length);

    /// <summary>The descriptors the body refers to, in index order; held open until the message is disposed.</summary>
    internal IReadOnlyList<SafeHandle> UnixFds => _unixFds;

    public void WriteByte(byte value)
    {
        Next((byte)'y', "a byte");
        Reserve(1)[0] = value;
    }

    public void WriteBoolean(bool value)
    {
        Next((byte)'b', "a boolean");
        WriteFixed(value ? 1u : 0u);
    }

    public void WriteInt16(short value)
    {
        Next((byte)'n', "an int16");
        WriteFixed(value);
    }

    public void WriteUInt16(ushort value)
    {
        Next((byte)'q', "a uint16");
        WriteFixed(value);
    }

    public void WriteInt32(int value)
    {
        Next((byte)'i', "an int32");
        WriteFixed(value);
    }

    public void WriteUInt32(uint value)
    {
        Next((byte)'u', "a uint32");
        WriteFixed(value);
    }

    public void WriteInt64(long value)
    {
        Next((byte)'x', "an int64");
        WriteFixed(value);
    }

    public void WriteUInt64(ulong value)
    {
        Next((byte)'t', "a uint64");
        WriteFixed(value);
    }

    public void WriteDouble(double value)
    {
        Next((byte)'d', "a double");
        WriteFixed(value);
    }

    /// <summary>A string: valid UTF-16, without NUL characters.</summary>
    public void WriteString(string value)
    {
        ValidateString(value, nameof(value));
        Next((byte)'s', "a string");
        WriteText(value);
    }

    public void WriteObjectPath(string value)
    {
        DBusNames.ValidateObjectPath(value, nameof(value));
        Next((byte)'o', "an object path");
        WriteText(value);
    }

    /// <summary>A value of type signature (<c>g</c>).</summary>
    public void WriteSignature(string value)
    {
        DBusSignature.Validate(value, nameof(value));
        Next((byte)'g', "a signature");
        WriteSignatureText(value);
    }

    /// <summary>
    /// A Unix file descriptor, sent along with the message (the receiver gets its own descriptor for the same open
    /// file). The handle is kept open until the message is sent or disposed; it stays the caller's.
    /// </summary>
    public void WriteUnixFd(SafeHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ObjectDisposedException.ThrowIf(handle.IsClosed, handle);
        if (_unixFds.Count >= Libc.SCM_MAX_FD) throw new DBusException(DBusErrors.LimitsExceeded, $"A message carries at most {Libc.SCM_MAX_FD} file descriptors.");
        Next((byte)'h', "a Unix file descriptor");
        var added = false;
        handle.DangerousAddRef(ref added);
        _unixFds.Add(handle);
        WriteFixed((uint)(_unixFds.Count - 1));
    }

    /// <summary>A whole array of bytes (<c>ay</c>) at once.</summary>
    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        ref var frame = ref _frames[_depth];
        var next = frame.Kind == FrameKind.Array && frame.Position == frame.End ? frame.ElementStart : frame.Position;
        if (next + 1 < frame.End && frame.Signature[next] == 'a' && frame.Signature[next + 1] != 'y')
            throw new InvalidOperationException($"WriteBytes writes an array of bytes; the signature \"{frame.Signature}\" has another array at {next}.");
        BeginArray();
        bytes.CopyTo(Reserve(bytes.Length));
        if (!bytes.IsEmpty) _frames[_depth].Position = _frames[_depth].End;
        EndArray();
    }

    /// <summary>A whole array of strings (<c>as</c>) at once.</summary>
    public void WriteStringArray(ReadOnlySpan<string> strings)
    {
        BeginArray();
        foreach (var text in strings) WriteString(text);
        EndArray();
    }

    /// <summary>Starts an array; write its items (each of the element type, possibly none), then <see cref="EndArray"/>.</summary>
    public void BeginArray()
    {
        CheckCanNest();
        ref var parent = ref Next((byte)'a', "an array");
        var elementStart = parent.Position + 1;
        var elementEnd = DBusSignature.CompleteTypeEnd(parent.Signature, elementStart);
        parent.Position = elementEnd;
        Align(4);
        var lengthOffset = _length;
        WriteRaw(0u);
        // The first element's padding belongs to the array even when there is no element.
        Align(DBusTypes.Alignment((byte)parent.Signature[elementStart]));
        Push(new Frame
        {
            Kind = FrameKind.Array,
            Signature = parent.Signature,
            Position = elementStart,
            End = elementEnd,
            ElementStart = elementStart,
            LengthOffset = lengthOffset,
            ContentStart = _length,
        });
    }

    public void EndArray()
    {
        ref var frame = ref Innermost(FrameKind.Array, "EndArray");
        if (frame.Position != frame.End && frame.Position != frame.ElementStart)
            throw new InvalidOperationException("The array's last item isn't complete.");
        var length = _length - frame.ContentStart;
        if (length > DBusMessage.MaxArrayLength)
            throw new DBusException(DBusErrors.LimitsExceeded, $"An array holds at most {DBusMessage.MaxArrayLength} bytes; this one has {length}.");
        MemoryMarshal.Write(_body.AsSpan(frame.LengthOffset), (uint)length);
        _depth--;
    }

    /// <summary>Starts a struct; write its fields, then <see cref="EndStruct"/>.</summary>
    public void BeginStruct() => BeginGroup((byte)'(', FrameKind.Struct, "a struct");

    public void EndStruct() => EndGroup(FrameKind.Struct, "EndStruct");

    /// <summary>Starts a dictionary entry (an item of an array of them); write the key and the value, then <see cref="EndDictEntry"/>.</summary>
    public void BeginDictEntry() => BeginGroup((byte)'{', FrameKind.DictEntry, "a dictionary entry");

    public void EndDictEntry() => EndGroup(FrameKind.DictEntry, "EndDictEntry");

    /// <summary>Starts a variant holding a value of type <paramref name="signature"/> (one complete type); write it, then <see cref="EndVariant"/>.</summary>
    public void BeginVariant(string signature)
    {
        DBusSignature.ValidateSingle(signature, nameof(signature));
        CheckCanNest();
        ref var parent = ref Next((byte)'v', "a variant");
        parent.Position++;
        WriteSignatureText(signature);
        Push(new Frame { Kind = FrameKind.Variant, Signature = signature, Position = 0, End = signature.Length });
    }

    public void EndVariant() => EndGroup(FrameKind.Variant, "EndVariant");

    /// <summary>A variant holding <paramref name="value"/>.</summary>
    public void WriteVariant(DBusValue value)
    {
        BeginVariant(value.Signature);
        WriteValue(value);
        EndVariant();
    }

    /// <summary>A value of the complete type the signature has next, which must be <paramref name="value"/>'s type.</summary>
    public void WriteValue(DBusValue value)
    {
        ref var frame = ref _frames[_depth];
        if (frame.Kind == FrameKind.Array && frame.Position == frame.End) frame.Position = frame.ElementStart;
        var expectedEnd = frame.Position < frame.End ? DBusSignature.CompleteTypeEnd(frame.Signature, frame.Position) : frame.Position;
        if (frame.Position >= frame.End || !frame.Signature.AsSpan(frame.Position, expectedEnd - frame.Position).SequenceEqual(value.Signature))
            throw new InvalidOperationException($"Writing a value of type \"{value.Signature}\" where the signature \"{frame.Signature}\" has {Expected(frame)}.");
        if (_depth + value.Depth > DBusSignature.MaxValueDepth) throw new InvalidOperationException("The value would nest containers too deeply.");
        WriteValueUnchecked(value);
    }

    private void WriteValueUnchecked(DBusValue value)
    {
        switch (value.Type)
        {
            case DBusType.Byte: WriteByte(value.AsByte()); break;
            case DBusType.Boolean: WriteBoolean(value.AsBoolean()); break;
            case DBusType.Int16: WriteInt16(value.AsInt16()); break;
            case DBusType.UInt16: WriteUInt16(value.AsUInt16()); break;
            case DBusType.Int32: WriteInt32(value.AsInt32()); break;
            case DBusType.UInt32: WriteUInt32(value.AsUInt32()); break;
            case DBusType.Int64: WriteInt64(value.AsInt64()); break;
            case DBusType.UInt64: WriteUInt64(value.AsUInt64()); break;
            case DBusType.Double: WriteDouble(value.AsDouble()); break;
            case DBusType.String: WriteString(value.AsString()); break;
            case DBusType.ObjectPath: WriteObjectPath(value.AsString()); break;
            case DBusType.Signature: WriteSignature(value.AsString()); break;
            case DBusType.UnixFd: WriteUnixFd(value.AsUnixFd()); break;
            case DBusType.Variant: WriteVariant(value.AsVariant()); break;
            case DBusType.Struct:
                BeginStruct();
                for (var i = 0; i < value.Count; i++) WriteValueUnchecked(value[i]);
                EndStruct();
                break;
            case DBusType.DictEntry:
                BeginDictEntry();
                WriteValueUnchecked(value[0]);
                WriteValueUnchecked(value[1]);
                EndDictEntry();
                break;
            default:
                if (value.Signature == "ay")
                {
                    WriteBytes(value.AsBytes());
                    break;
                }
                BeginArray();
                for (var i = 0; i < value.Count; i++) WriteValueUnchecked(value[i]);
                EndArray();
                break;
        }
    }

    /// <summary>Throws unless the body holds every value its signature calls for.</summary>
    internal void CheckComplete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth != 0) throw new InvalidOperationException($"A {_frames[_depth].Kind} was begun and not ended.");
        var body = _frames[0];
        if (body.Position != body.End) throw new InvalidOperationException($"The body's signature \"{_signature}\" calls for more values: {Expected(body)} next.");
    }

    /// <summary>
    /// Writes the header for sending as <paramref name="serial"/> (from <paramref name="sender"/>, which only a bus
    /// sets) and returns it; the body follows it on the wire.
    /// </summary>
    internal ReadOnlySpan<byte> WriteHeader(uint serial, string? sender = null)
    {
        CheckComplete();
        var header = new HeaderBuilder(_header ??= ArrayPool<byte>.Shared.Rent(256));
        header.Bytes(BitConverter.IsLittleEndian ? (byte)'l' : (byte)'B', (byte)MessageType, (byte)Flags, 1);
        header.UInt32((uint)_length);
        header.UInt32(serial);
        var fieldsLengthOffset = header.Length;
        header.UInt32(0);
        var fieldsStart = header.Length;
        if (Path is not null) header.TextField(1, 'o', Path);
        if (Interface is not null) header.TextField(2, 's', Interface);
        if (Member is not null) header.TextField(3, 's', Member);
        if (ErrorName is not null) header.TextField(4, 's', ErrorName);
        if (ReplySerial != 0) header.UInt32Field(5, ReplySerial);
        if (Destination is not null) header.TextField(6, 's', Destination);
        if (sender is not null) header.TextField(7, 's', sender);
        if (_signature.Length > 0) header.TextField(8, 'g', _signature);
        if (_unixFds.Count > 0) header.UInt32Field(9, (uint)_unixFds.Count);
        header.PatchUInt32(fieldsLengthOffset, (uint)(header.Length - fieldsStart));
        header.Align(8);
        // The builder may have swapped the buffer for a larger one, returning this one to the pool.
        _header = header.Buffer;
        if ((long)header.Length + _length > DBusMessage.MaxMessageLength)
            throw new DBusException(DBusErrors.LimitsExceeded, $"A message is at most {DBusMessage.MaxMessageLength} bytes; this one has {header.Length + _length}.");
        return _header.AsSpan(0, header.Length);
    }

    /// <summary>The whole message as it goes on the wire (for tests and tools; a connection sends the header and body without joining them).</summary>
    internal byte[] ToArray(uint serial, string? sender = null)
    {
        var header = WriteHeader(serial, sender);
        var message = new byte[header.Length + _length];
        header.CopyTo(message);
        Body.CopyTo(message.AsSpan(header.Length));
        return message;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var handle in _unixFds) handle.DangerousRelease();
        _unixFds.Clear();
        ArrayPool<byte>.Shared.Return(_body);
        _body = [];
        if (_header is not null) ArrayPool<byte>.Shared.Return(_header);
        _header = null;
    }

    /// <summary>Throws <see cref="ArgumentException"/> unless <paramref name="value"/> can be sent as a D-Bus string.</summary>
    internal static void ValidateString(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (value.Contains('\0')) throw new ArgumentException("A D-Bus string can't contain a NUL character.", parameterName);
        if (!IsWellFormed(value))
            throw new ArgumentException("A D-Bus string is valid Unicode: it has no unpaired surrogate.", parameterName);
    }

    private static bool IsWellFormed(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])) return false;
                i++;
            }
            else if (char.IsLowSurrogate(value[i]))
            {
                return false;
            }
        }
        return true;
    }

    private ref Frame Next(byte code, string what)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ref var frame = ref _frames[_depth];
        // An array's element type repeats for every item.
        if (frame.Kind == FrameKind.Array && frame.Position == frame.End) frame.Position = frame.ElementStart;
        if (frame.Position >= frame.End || frame.Signature[frame.Position] != code)
            throw new InvalidOperationException($"Writing {what} where the signature \"{frame.Signature}\" has {Expected(frame)}.");
        if (DBusTypes.FixedSize(code) > 0 || code is (byte)'s' or (byte)'o' or (byte)'g') frame.Position++;
        return ref frame;
    }

    private static string Expected(in Frame frame) => frame.Position >= frame.End
        ? (frame.Kind == FrameKind.Body ? "no more values" : $"no more values in this {frame.Kind}")
        : $"'{frame.Signature[frame.Position]}' at {frame.Position}";

    private void BeginGroup(byte open, FrameKind kind, string what)
    {
        CheckCanNest();
        ref var parent = ref Next(open, what);
        var start = parent.Position;
        var end = DBusSignature.CompleteTypeEnd(parent.Signature, start);
        parent.Position = end;
        Align(8);
        Push(new Frame { Kind = kind, Signature = parent.Signature, Position = start + 1, End = end - 1 });
    }

    private void EndGroup(FrameKind kind, string what)
    {
        ref var frame = ref Innermost(kind, what);
        if (frame.Position != frame.End) throw new InvalidOperationException($"{what}: the {kind} calls for more values: {Expected(frame)} next.");
        _depth--;
    }

    /// <summary>Throws before a container is begun that would nest too deeply, while nothing of it is written yet.</summary>
    private void CheckCanNest()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth >= DBusSignature.MaxValueDepth) throw new InvalidOperationException($"Containers nest at most {DBusSignature.MaxValueDepth} deep.");
    }

    private void Push(Frame frame)
    {
        if (_depth + 1 >= _frames.Length) System.Array.Resize(ref _frames, Math.Min(_frames.Length * 2, DBusSignature.MaxValueDepth + 1));
        _frames[++_depth] = frame;
    }

    /// <summary>
    /// The innermost open container, which <paramref name="what"/> is to end; the caller checks it is complete and
    /// only then closes it, so a refused end leaves the writer as it was.
    /// </summary>
    private ref Frame Innermost(FrameKind kind, string what)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth == 0 || _frames[_depth].Kind != kind)
            throw new InvalidOperationException($"{what} without a matching begin (the innermost open container is {(_depth == 0 ? "none" : _frames[_depth].Kind)}).");
        return ref _frames[_depth];
    }

    private void WriteText(string value)
    {
        var byteCount = s_utf8.GetByteCount(value);
        Align(4);
        WriteRaw((uint)byteCount);
        var bytes = Reserve(byteCount + 1);
        s_utf8.GetBytes(value, bytes);
        bytes[byteCount] = 0;
    }

    private void WriteSignatureText(string signature)
    {
        var bytes = Reserve(signature.Length + 2);
        bytes[0] = (byte)signature.Length;
        for (var i = 0; i < signature.Length; i++) bytes[i + 1] = (byte)signature[i];
        bytes[^1] = 0;
    }

    private void WriteFixed<T>(T value) where T : unmanaged
    {
        Align(System.Runtime.CompilerServices.Unsafe.SizeOf<T>());
        WriteRaw(value);
    }

    private void WriteRaw<T>(T value) where T : unmanaged =>
        MemoryMarshal.Write(Reserve(System.Runtime.CompilerServices.Unsafe.SizeOf<T>()), in value);

    private void Align(int alignment) => Reserve(DBusTypes.Padding(_length, alignment)).Clear();

    private Span<byte> Reserve(int count)
    {
        if (_length + count > _body.Length)
        {
            if ((long)_length + count > DBusMessage.MaxMessageLength)
                throw new DBusException(DBusErrors.LimitsExceeded, $"A message is at most {DBusMessage.MaxMessageLength} bytes.");
            var larger = ArrayPool<byte>.Shared.Rent(Math.Max(_length + count, _body.Length * 2));
            _body.AsSpan(0, _length).CopyTo(larger);
            ArrayPool<byte>.Shared.Return(_body);
            _body = larger;
        }
        var span = _body.AsSpan(_length, count);
        _length += count;
        return span;
    }

    private enum FrameKind : byte
    {
        Body,
        Array,
        Struct,
        DictEntry,
        Variant,
    }

    /// <summary>Where the writer is in a signature: the body's, a container's part of it, or a variant's own.</summary>
    private struct Frame
    {
        public FrameKind Kind;
        public string Signature;
        public int Position;
        public int End;
        public int ElementStart;
        public int LengthOffset;
        public int ContentStart;
    }

    /// <summary>Writes the header's fields into a pooled buffer, growing it as needed.</summary>
    private ref struct HeaderBuilder(byte[] buffer)
    {
        public byte[] Buffer = buffer;
        public int Length;

        public void Bytes(byte a, byte b, byte c, byte d)
        {
            var span = Reserve(4);
            span[0] = a;
            span[1] = b;
            span[2] = c;
            span[3] = d;
        }

        public void UInt32(uint value) => MemoryMarshal.Write(Reserve(4), in value);

        public readonly void PatchUInt32(int offset, uint value) => MemoryMarshal.Write(Buffer.AsSpan(offset), in value);

        public void Align(int alignment) => Reserve(DBusTypes.Padding(Length, alignment)).Clear();

        public void TextField(byte code, char type, string text)
        {
            FieldStart(code, type);
            if (type == 'g')
            {
                var span = Reserve(text.Length + 2);
                span[0] = (byte)text.Length;
                for (var i = 0; i < text.Length; i++) span[i + 1] = (byte)text[i];
                span[^1] = 0;
                return;
            }
            var count = s_utf8.GetByteCount(text);
            UInt32((uint)count);
            var bytes = Reserve(count + 1);
            s_utf8.GetBytes(text, bytes);
            bytes[count] = 0;
        }

        public void UInt32Field(byte code, uint value)
        {
            FieldStart(code, 'u');
            UInt32(value);
        }

        /// <summary>A field is a struct of its code and a variant: the code, the variant's one-character signature, then the value aligned.</summary>
        private void FieldStart(byte code, char type)
        {
            Align(8);
            var span = Reserve(4);
            span[0] = code;
            span[1] = 1;
            span[2] = (byte)type;
            span[3] = 0;
            // Strings, object paths and uint32s align on 4, which the four bytes above already reach; a signature on 1.
        }

        private Span<byte> Reserve(int count)
        {
            if (Length + count > Buffer.Length)
            {
                var larger = ArrayPool<byte>.Shared.Rent(Math.Max(Length + count, Buffer.Length * 2));
                Buffer.AsSpan(0, Length).CopyTo(larger);
                ArrayPool<byte>.Shared.Return(Buffer);
                Buffer = larger;
            }
            var span = Buffer.AsSpan(Length, count);
            Length += count;
            return span;
        }
    }
}
