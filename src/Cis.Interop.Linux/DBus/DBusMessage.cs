using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>
/// A received message, checked whole when it was parsed: the header's fields have the types and forms the
/// specification gives them, the fields its kind requires are there, and the body holds exactly what its signature
/// says. Its bytes live in a pooled buffer, which goes back when the message is disposed, together with any file
/// descriptors that came with it and weren't taken; a message that isn't disposed just leaves the buffer to the
/// garbage collector and its descriptors to their handles' finalizers.
/// </summary>
internal sealed class DBusMessage : IDisposable
{
    /// <summary>The longest a message may be, header and body.</summary>
    public const int MaxMessageLength = 1 << 27;

    /// <summary>The longest an array's contents may be.</summary>
    public const int MaxArrayLength = 1 << 26;

    /// <summary>The bytes that say how long the rest is: byte order, kind, flags, version, body length, serial, fields length.</summary>
    public const int FixedHeaderLength = 16;

    private byte[]? _buffer;
    private readonly int _length;
    private readonly bool _bigEndian;
    private readonly SafeFileHandle?[] _unixFds;
    private int _bodyStart;
    private Range _path, _interface, _member, _errorName, _destination, _sender, _signature;
    private string? _pathText, _interfaceText, _memberText, _errorNameText, _destinationText, _senderText, _signatureText;

    private DBusMessage(byte[] buffer, int length, SafeFileHandle?[] unixFds)
    {
        _buffer = buffer;
        _length = length;
        _bigEndian = buffer[0] == (byte)'B';
        _unixFds = unixFds;
        Type = (DBusMessageType)buffer[1];
        Flags = (DBusMessageFlags)buffer[2];
    }

    /// <summary>The kind of message; a value outside the four known kinds is a kind added later, which receivers ignore.</summary>
    public DBusMessageType Type { get; }

    public DBusMessageFlags Flags { get; }

    public uint Serial { get; private set; }

    /// <summary>The serial of the call this replies to; 0 when it isn't a reply.</summary>
    public uint ReplySerial { get; private set; }

    /// <summary>How many file descriptors came with the message.</summary>
    public int UnixFdCount => _unixFds.Length;

    /// <summary>Whether the body was written big-endian.</summary>
    public bool IsBigEndian => _bigEndian;

    public string? Path => _pathText ??= Text(_path);

    public string? Interface => _interfaceText ??= Text(_interface);

    public string? Member => _memberText ??= Text(_member);

    public string? ErrorName => _errorNameText ??= Text(_errorName);

    public string? Destination => _destinationText ??= Text(_destination);

    public string? Sender => _senderText ??= Text(_sender);

    /// <summary>The body's signature (empty when there is no body).</summary>
    public string Signature => _signatureText ??= Text(_signature) ?? "";

    /// <summary>The object path's bytes (empty when there is none), to compare without making a string.</summary>
    public ReadOnlySpan<byte> PathUtf8 => Bytes(_path);

    public ReadOnlySpan<byte> InterfaceUtf8 => Bytes(_interface);

    public ReadOnlySpan<byte> MemberUtf8 => Bytes(_member);

    public ReadOnlySpan<byte> SenderUtf8 => Bytes(_sender);

    public ReadOnlySpan<byte> SignatureUtf8 => Bytes(_signature);

    /// <summary>What a connection hands the message to when it delivers it (a pending call, subscriptions, or the connection for a call).</summary>
    internal object? DeliveryTarget { get; set; }

    /// <summary>Whether the sender wants a reply to this call.</summary>
    public bool ExpectsReply => Type == DBusMessageType.MethodCall && (Flags & DBusMessageFlags.NoReplyExpected) == 0;

    /// <summary>The whole message's bytes.</summary>
    internal ReadOnlySpan<byte> Bytes() => Buffer().AsSpan(0, _length);

    /// <summary>The body's bytes, after the header and its padding.</summary>
    internal ReadOnlySpan<byte> BodyBytes() => Buffer().AsSpan(_bodyStart, _length - _bodyStart);

    /// <summary>A reader at the start of the body.</summary>
    public DBusMessageReader GetReader() => new(Buffer().AsSpan(_bodyStart, _length - _bodyStart), _bigEndian, this, _unixFds.Length);

    /// <summary>Whether the body's signature is <paramref name="signature"/>.</summary>
    public bool HasSignature(ReadOnlySpan<char> signature)
    {
        var actual = SignatureUtf8;
        if (actual.Length != signature.Length) return false;
        for (var i = 0; i < actual.Length; i++)
            if (actual[i] != signature[i]) return false;
        return true;
    }

    /// <summary>Throws <see cref="InvalidDBusMessageException"/> unless the body's signature is <paramref name="signature"/>.</summary>
    public void ExpectSignature(string signature)
    {
        if (!HasSignature(signature))
            throw new InvalidDBusMessageException($"Expected a body of signature \"{signature}\" in {Describe()}, but its signature is \"{Signature}\".");
    }

    /// <summary>The text an error came with: its first argument when that is a string.</summary>
    public string? ErrorMessage => Type == DBusMessageType.Error && SignatureUtf8.Length > 0 && SignatureUtf8[0] == (byte)'s' ? GetReader().ReadString() : null;

    /// <summary>The descriptor at <paramref name="index"/>; the caller owns it from now on.</summary>
    internal SafeFileHandle TakeUnixFd(int index)
    {
        var handle = _unixFds[index] ?? throw new InvalidDBusMessageException($"File descriptor {index} was taken already.");
        _unixFds[index] = null;
        return handle;
    }

    /// <summary>The kind, path, interface, member and signature, for messages and logs.</summary>
    public string Describe() => Type switch
    {
        DBusMessageType.MethodCall => $"call {Interface}.{Member} on {Path} ({Signature}) from {Sender ?? "the peer"}",
        DBusMessageType.Signal => $"signal {Interface}.{Member} from {Path} ({Signature}) of {Sender ?? "the peer"}",
        DBusMessageType.MethodReturn => $"reply to {ReplySerial} ({Signature})",
        DBusMessageType.Error => $"error {ErrorName} answering {ReplySerial}",
        _ => $"message of unknown kind {(byte)Type}",
    };

    public override string ToString() => Describe();

    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is null) return;
        ArrayPool<byte>.Shared.Return(buffer);
        for (var i = 0; i < _unixFds.Length; i++)
        {
            _unixFds[i]?.Dispose();
            _unixFds[i] = null;
        }
    }

    /// <summary>
    /// The length of the whole message that starts with <paramref name="start"/> (its first
    /// <see cref="FixedHeaderLength"/> bytes), checking what those bytes say so that nothing larger than the limits is
    /// ever allocated for it.
    /// </summary>
    public static int GetLength(ReadOnlySpan<byte> start)
    {
        if (start.Length < FixedHeaderLength) throw new ArgumentException($"A message's length is in its first {FixedHeaderLength} bytes.", nameof(start));
        var bigEndian = start[0] switch
        {
            (byte)'l' => false,
            (byte)'B' => true,
            _ => throw new InvalidDBusMessageException($"A message starts with 'l' or 'B' for its byte order, not 0x{start[0]:x2}."),
        };
        if (start[3] != 1) throw new InvalidDBusMessageException($"The message is of protocol version {start[3]}; only version 1 is known.");
        if (start[1] == 0) throw new InvalidDBusMessageException("A message's kind is never 0.");
        var bodyLength = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(start[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(start[4..]);
        var fieldsLength = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(start[12..]) : BinaryPrimitives.ReadUInt32LittleEndian(start[12..]);
        if (fieldsLength > MaxArrayLength) throw new InvalidDBusMessageException($"The header's fields are {fieldsLength} bytes, more than an array may hold.");
        var headerLength = FixedHeaderLength + (long)fieldsLength;
        headerLength += DBusTypes.Padding((int)(headerLength & 7), 8);
        var total = headerLength + bodyLength;
        if (total > MaxMessageLength) throw new InvalidDBusMessageException($"The message is {total} bytes, more than the {MaxMessageLength} allowed.");
        return (int)total;
    }

    /// <summary>Parses and checks a message from a copy of <paramref name="bytes"/>, which carry no file descriptors.</summary>
    public static DBusMessage Parse(ReadOnlySpan<byte> bytes)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(bytes.Length, 1));
        bytes.CopyTo(buffer);
        return Parse(buffer, bytes.Length, unixFds: null);
    }

    /// <summary>
    /// Parses and checks the message in <paramref name="buffer"/> (rented from the shared pool; the message owns it
    /// from now on, or returns it if the message is invalid), taking the descriptors its header says came with it
    /// from <paramref name="unixFds"/> (closed if the message is invalid).
    /// </summary>
    internal static DBusMessage Parse(byte[] buffer, int length, Queue<SafeFileHandle>? unixFds)
    {
        SafeFileHandle?[] taken = [];
        try
        {
            if (length < FixedHeaderLength) throw new InvalidDBusMessageException($"A message is at least {FixedHeaderLength} bytes; this is {length}.");
            if (GetLength(buffer) != length) throw new InvalidDBusMessageException("The message's length isn't what its header says.");
            var bigEndian = buffer[0] == (byte)'B';
            // The header's fields come first, to know how many descriptors to take and the body's signature.
            var reader = new DBusMessageReader(buffer.AsSpan(0, length), bigEndian);
            reader.Position = 4;
            var bodyLength = reader.ReadUInt32();
            var serial = reader.ReadUInt32();
            if (serial == 0) throw new InvalidDBusMessageException("A message's serial is never 0.");
            var fields = new Fields();
            var end = reader.BeginArray(DBusType.Struct);
            while (reader.HasNext(end)) ReadField(ref reader, ref fields);
            reader.BeginStruct();
            var bodyStart = reader.Position;
            if (bodyStart + (long)bodyLength != length) throw new InvalidDBusMessageException("The body's length doesn't match the message's.");
            if (fields.Signature.Length < 0 && bodyLength > 0) throw new InvalidDBusMessageException("The message has a body but no signature.");

            var fdCount = (int)fields.UnixFds;
            if (fdCount > 0)
            {
                if (unixFds is null || unixFds.Count < fdCount)
                    throw new InvalidDBusMessageException($"The message says it carries {fdCount} file descriptors, but {unixFds?.Count ?? 0} came with it.");
                taken = new SafeFileHandle?[fdCount];
                for (var i = 0; i < fdCount; i++) taken[i] = unixFds.Dequeue();
            }

            var message = new DBusMessage(buffer, length, taken)
            {
                Serial = serial,
                ReplySerial = fields.ReplySerial,
                _bodyStart = bodyStart,
                _path = fields.Path,
                _interface = fields.Interface,
                _member = fields.Member,
                _errorName = fields.ErrorName,
                _destination = fields.Destination,
                _sender = fields.Sender,
                _signature = fields.Signature,
            };
            message.CheckRequiredFields();
            var body = message.GetReader();
            body.Skip(message.SignatureUtf8);
            if (!body.IsAtEnd) throw new InvalidDBusMessageException("The body is longer than its signature's values.");
            return message;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            foreach (var handle in taken) handle?.Dispose();
            throw;
        }
    }

    private static void ReadField(ref DBusMessageReader reader, ref Fields fields)
    {
        reader.BeginStruct();
        var code = reader.ReadByte();
        var signature = reader.BeginVariant();
        var expected = code switch
        {
            1 => (byte)'o',
            2 or 3 or 4 or 6 or 7 => (byte)'s',
            5 or 9 => (byte)'u',
            8 => (byte)'g',
            0 => throw new InvalidDBusMessageException("A header field's code is never 0."),
            // A field added later: skipped, but it still has to be well formed.
            _ => (byte)0,
        };
        if (expected == 0)
        {
            reader.Skip(signature);
            return;
        }
        if (signature.Length != 1 || signature[0] != expected)
            throw new InvalidDBusMessageException($"Header field {code} is of type '{(char)expected}', not \"{Encoding.ASCII.GetString(signature)}\".");
        if (code is 5 or 9)
        {
            var value = reader.ReadUInt32();
            if (code == 5)
            {
                if (fields.ReplySerial != 0) throw Duplicate(code);
                if (value == 0) throw new InvalidDBusMessageException("A reply serial is never 0.");
                fields.ReplySerial = value;
            }
            else
            {
                if (fields.HasUnixFds) throw Duplicate(code);
                if (value > Libc.SCM_MAX_FD) throw new InvalidDBusMessageException($"A message carries at most {Libc.SCM_MAX_FD} file descriptors, not {value}.");
                fields.HasUnixFds = true;
                fields.UnixFds = value;
            }
            return;
        }
        ReadOnlySpan<byte> text;
        switch (code)
        {
            case 1: text = reader.ReadObjectPathUtf8(); break;
            case 8: text = reader.ReadSignatureUtf8(); break;
            default:
                text = reader.ReadStringUtf8();
                var valid = code switch
                {
                    2 => DBusNames.IsInterfaceName(text),
                    3 => DBusNames.IsMemberName(text),
                    4 => DBusNames.IsErrorName(text),
                    _ => DBusNames.IsBusName(text),
                };
                if (!valid) throw new InvalidDBusMessageException($"Header field {code}, \"{Encoding.UTF8.GetString(text)}\", isn't a valid name of its kind.");
                break;
        }
        // The text ends just before its NUL, at the reader's position less one.
        var range = new Range(reader.Position - 1 - text.Length, text.Length);
        ref var slot = ref Fields.Slot(ref fields, code);
        if (slot.Length >= 0) throw Duplicate(code);
        slot = range;
    }

    private void CheckRequiredFields()
    {
        switch (Type)
        {
            case DBusMessageType.MethodCall:
                if (_path.Length < 0 || _member.Length < 0) throw new InvalidDBusMessageException("A method call has a path and a member.");
                break;
            case DBusMessageType.Signal:
                if (_path.Length < 0 || _interface.Length < 0 || _member.Length < 0) throw new InvalidDBusMessageException("A signal has a path, an interface and a member.");
                break;
            case DBusMessageType.Error:
                if (_errorName.Length < 0 || ReplySerial == 0) throw new InvalidDBusMessageException("An error has an error name and a reply serial.");
                break;
            case DBusMessageType.MethodReturn:
                if (ReplySerial == 0) throw new InvalidDBusMessageException("A method return has a reply serial.");
                break;
        }
    }

    private static InvalidDBusMessageException Duplicate(byte code) => new($"Header field {code} appears twice.");

    private byte[] Buffer() => _buffer ?? throw new ObjectDisposedException(nameof(DBusMessage));

    private ReadOnlySpan<byte> Bytes(Range range) => range.Length < 0 ? default : Buffer().AsSpan(range.Start, range.Length);

    private string? Text(Range range) => range.Length < 0 ? null : Encoding.UTF8.GetString(Buffer(), range.Start, range.Length);

    /// <summary>Where a header field's text is in the buffer; a length of -1 when the field is absent.</summary>
    private readonly record struct Range(int Start, int Length)
    {
        public static readonly Range None = new(0, -1);
    }

    /// <summary>The header's fields as they're read.</summary>
    private struct Fields()
    {
        public Range Path = Range.None, Interface = Range.None, Member = Range.None, ErrorName = Range.None,
            Destination = Range.None, Sender = Range.None, Signature = Range.None;
        public uint ReplySerial;
        public uint UnixFds;
        public bool HasUnixFds;

        public static ref Range Slot(ref Fields fields, byte code)
        {
            switch (code)
            {
                case 1: return ref fields.Path;
                case 2: return ref fields.Interface;
                case 3: return ref fields.Member;
                case 4: return ref fields.ErrorName;
                case 6: return ref fields.Destination;
                case 7: return ref fields.Sender;
                default: return ref fields.Signature;
            }
        }
    }
}
