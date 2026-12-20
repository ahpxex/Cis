using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// Every way a message from a peer can break the wire format's rules is refused with
/// <see cref="InvalidDBusMessageException"/> (and nothing else), in either byte order, while the rules' allowances
/// (unknown header fields and message types) are kept.
/// </summary>
public sealed class ValidationTests
{
    private static void AssertInvalid(byte[] bytes, string? because = null)
    {
        var error = Assert.Throws<InvalidDBusMessageException>(() => DBusMessage.Parse(bytes).Dispose());
        if (because is not null) Assert.Contains(because, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<bool> ByteOrders() => [false, true];

    [Theory]
    [MemberData(nameof(ByteOrders))]
    public void A_well_formed_raw_message_parses(bool bigEndian)
    {
        var body = RawMessage.Body(b => b.Byte(7).UInt32(9).String("text"), bigEndian);
        using var message = DBusMessage.Parse(RawMessage.Signal("yus", body, bigEndian));
        var reader = message.GetReader();
        Assert.Equal(7, reader.ReadByte());
        Assert.Equal(9u, reader.ReadUInt32());
        Assert.Equal("text", reader.ReadString());
        Assert.True(reader.IsAtEnd);
    }

    [Theory]
    [MemberData(nameof(ByteOrders))]
    public void The_fixed_header_is_checked(bool bigEndian)
    {
        var good = RawMessage.Signal("", [], bigEndian);
        var endian = (byte[])good.Clone();
        endian[0] = (byte)'x';
        AssertInvalid(endian, "byte order");
        var version = (byte[])good.Clone();
        version[3] = 2;
        AssertInvalid(version, "version");
        var type = (byte[])good.Clone();
        type[1] = 0;
        AssertInvalid(type, "kind");
        AssertInvalid(RawMessage.Message(4, f => RawMessage.SignalFields(f, ""), [], bigEndian, serial: 0), "serial");
        AssertInvalid(good[..^1]);
        AssertInvalid(good[..10]);
        AssertInvalid([.. good, 0]);
    }

    [Fact]
    public void Lengths_beyond_the_limits_are_refused_from_the_first_sixteen_bytes()
    {
        var message = new RawMessage().Bytes((byte)'l', 4, 0, 1).UInt32(DBusMessage.MaxMessageLength).UInt32(1).UInt32(16).ToArray();
        Assert.Throws<InvalidDBusMessageException>(() => DBusMessage.GetLength(message));
        message = new RawMessage().Bytes((byte)'l', 4, 0, 1).UInt32(0).UInt32(1).UInt32(DBusMessage.MaxArrayLength + 8).ToArray();
        Assert.Throws<InvalidDBusMessageException>(() => DBusMessage.GetLength(message));
        message = new RawMessage().Bytes((byte)'l', 4, 0, 1).UInt32(uint.MaxValue).UInt32(1).UInt32(uint.MaxValue).ToArray();
        Assert.Throws<InvalidDBusMessageException>(() => DBusMessage.GetLength(message));
        message = new RawMessage().Bytes((byte)'l', 4, 0, 1).UInt32(8).UInt32(1).UInt32(13).ToArray();
        Assert.Equal(16 + 16 + 8, DBusMessage.GetLength(message));
    }

    [Theory]
    [MemberData(nameof(ByteOrders))]
    public void Every_kind_of_message_needs_its_fields(bool bigEndian)
    {
        static Action<RawMessage> Fields(params (byte Code, string Signature, Action<RawMessage> Value)[] fields) =>
            message =>
            {
                foreach (var (code, signature, value) in fields) message.Field(code, signature, value);
            };
        var path = ((byte)1, "o", (Action<RawMessage>)(f => f.String("/")));
        var iface = ((byte)2, "s", (Action<RawMessage>)(f => f.String("a.b")));
        var member = ((byte)3, "s", (Action<RawMessage>)(f => f.String("M")));
        var error = ((byte)4, "s", (Action<RawMessage>)(f => f.String("a.Error")));
        var reply = ((byte)5, "u", (Action<RawMessage>)(f => f.UInt32(3)));

        DBusMessage.Parse(RawMessage.Message(1, Fields(path, member), [], bigEndian)).Dispose();
        AssertInvalid(RawMessage.Message(1, Fields(path), [], bigEndian), "member");
        AssertInvalid(RawMessage.Message(1, Fields(member), [], bigEndian), "path");
        DBusMessage.Parse(RawMessage.Message(4, Fields(path, iface, member), [], bigEndian)).Dispose();
        AssertInvalid(RawMessage.Message(4, Fields(path, member), [], bigEndian), "interface");
        DBusMessage.Parse(RawMessage.Message(3, Fields(error, reply), [], bigEndian)).Dispose();
        AssertInvalid(RawMessage.Message(3, Fields(error), [], bigEndian), "reply serial");
        AssertInvalid(RawMessage.Message(3, Fields(reply), [], bigEndian), "error name");
        DBusMessage.Parse(RawMessage.Message(2, Fields(reply), [], bigEndian)).Dispose();
        AssertInvalid(RawMessage.Message(2, Fields(), [], bigEndian), "reply serial");
        AssertInvalid(RawMessage.Message(2, Fields(((byte)5, "u", f => f.UInt32(0))), [], bigEndian), "never 0");
    }

    [Fact]
    public void Header_fields_are_of_their_types_valid_and_given_once()
    {
        static byte[] With(Action<RawMessage> extra) => RawMessage.Message(4, f =>
        {
            RawMessage.SignalFields(f, "");
            extra(f);
        }, []);
        AssertInvalid(With(f => f.Field(8, "s", v => v.String("y"))), "type");
        AssertInvalid(With(f => f.Field(5, "i", v => v.UInt32(1))), "type");
        AssertInvalid(With(f => f.Field(3, "s", v => v.String("Again"))), "twice");
        AssertInvalid(With(f => f.Field(6, "s", v => v.String("no..dots"))), "valid name");
        AssertInvalid(With(f => f.Field(7, "s", v => v.String(""))), "valid name");
        AssertInvalid(With(f => f.Field(0, "y", v => v.Byte(0))), "never 0");
        AssertInvalid(With(f => f.Field(9, "u", v => v.UInt32(254))), "253");
        AssertInvalid(RawMessage.Message(4, f =>
        {
            f.Field(1, "o", v => v.String("/a/"));
            f.Field(2, "s", v => v.String("a.b"));
            f.Field(3, "s", v => v.String("C"));
        }, []));
        AssertInvalid(RawMessage.Message(4, f =>
        {
            f.Field(1, "o", v => v.String("/"));
            f.Field(2, "s", v => v.String("ab"));
            f.Field(3, "s", v => v.String("C"));
        }, []));
        AssertInvalid(RawMessage.Message(4, f =>
        {
            f.Field(1, "o", v => v.String("/"));
            f.Field(2, "s", v => v.String("a.b"));
            f.Field(3, "s", v => v.String("a.b"));
        }, []));
    }

    [Fact]
    public void Fields_and_kinds_added_after_this_reader_are_passed_over()
    {
        // The specification asks to ignore unknown header fields and message types, so a newer peer still talks.
        using var field = DBusMessage.Parse(RawMessage.Message(4, f =>
        {
            RawMessage.SignalFields(f, "");
            f.Field(42, "a(sv)", v => v.UInt32(0).Align(8));
        }, []));
        Assert.Equal("C", field.Member);
        using var kind = DBusMessage.Parse(RawMessage.Message(9, f => RawMessage.SignalFields(f, ""), []));
        Assert.Equal((DBusMessageType)9, kind.Type);
        // An unknown field still has to be well formed.
        AssertInvalid(RawMessage.Message(4, f =>
        {
            RawMessage.SignalFields(f, "");
            f.Field(42, "s", v => v.UInt32(3).Bytes((byte)'a', 0, (byte)'b').Byte(0));
        }, []));
    }

    [Theory]
    [MemberData(nameof(ByteOrders))]
    public void Padding_is_zeros(bool bigEndian)
    {
        AssertInvalid(RawMessage.Signal("yu", RawMessage.Body(b => b.Byte(1).Align(4, fill: 1).UInt32(2), bigEndian), bigEndian), "padding");
        // The padding between the header's last field and the body.
        var bytes = RawMessage.Signal("y", [5], bigEndian);
        var fieldsEnd = 16 + (int)(bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)));
        Assert.NotEqual(0, fieldsEnd % 8);
        bytes[fieldsEnd] = 0xff;
        AssertInvalid(bytes, "padding");
    }

    [Theory]
    [MemberData(nameof(ByteOrders))]
    public void Basic_values_are_checked(bool bigEndian)
    {
        byte[] Signal(string signature, Action<RawMessage> body) => RawMessage.Signal(signature, RawMessage.Body(body, bigEndian), bigEndian);
        AssertInvalid(Signal("b", b => b.UInt32(2)), "boolean");
        AssertInvalid(Signal("s", b => b.String([0xc3, 0x28])), "UTF-8");
        AssertInvalid(Signal("s", b => b.String([0xed, 0xa0, 0x80])), "UTF-8");
        AssertInvalid(Signal("s", b => b.String([(byte)'a', 0, (byte)'b'])), "NUL");
        AssertInvalid(Signal("s", b => b.UInt32(3).Bytes((byte)'a', (byte)'b', (byte)'c', (byte)'x')));
        AssertInvalid(Signal("s", b => b.UInt32(100).Bytes((byte)'a', 0)));
        AssertInvalid(Signal("o", b => b.String("//")));
        AssertInvalid(Signal("o", b => b.String("a")));
        AssertInvalid(Signal("g", b => b.Signature("(")));
        AssertInvalid(Signal("g", b => b.Signature("a{vs}")));
        AssertInvalid(Signal("g", b => b.Byte(1).Bytes((byte)'y', (byte)'x')));
        AssertInvalid(Signal("h", b => b.UInt32(0)), "descriptor");
    }

    [Theory]
    [MemberData(nameof(ByteOrders))]
    public void Containers_are_checked(bool bigEndian)
    {
        byte[] Signal(string signature, Action<RawMessage> body) => RawMessage.Signal(signature, RawMessage.Body(body, bigEndian), bigEndian);
        AssertInvalid(Signal("ay", b => b.UInt32(DBusMessage.MaxArrayLength + 1)));
        AssertInvalid(Signal("ay", b => b.UInt32(5).Bytes(1, 2)));
        AssertInvalid(Signal("au", b => b.UInt32(5).UInt32(1).Byte(1)));
        AssertInvalid(Signal("at", b => b.UInt32(0).Align(8, fill: 9)), "padding");
        AssertInvalid(Signal("v", b => b.Signature("ii").UInt32(1).UInt32(2)));
        AssertInvalid(Signal("v", b => b.Signature("").Byte(0)));
        AssertInvalid(Signal("y", b => b.Byte(1).Byte(2)), "longer");
        AssertInvalid(RawMessage.Message(4, f => RawMessage.SignalFields(f, ""), [1], bigEndian), "signature");
    }

    [Fact]
    public void Variants_nest_at_most_sixty_four_deep()
    {
        static byte[] Nested(int depth) => RawMessage.Signal("v", RawMessage.Body(b =>
        {
            for (var i = 1; i < depth; i++) b.Signature("v");
            b.Signature("y").Byte(1);
        }));
        using (var deepest = DBusMessage.Parse(Nested(DBusSignature.MaxValueDepth)))
        {
            var value = deepest.GetReader().ReadValue("v");
            for (var i = 0; i < DBusSignature.MaxValueDepth; i++) value = value.AsVariant();
            Assert.Equal(DBusValue.Byte(1), value);
        }
        AssertInvalid(Nested(DBusSignature.MaxValueDepth + 1), "deep");
        // Each array and struct around the variants counts toward the same limit.
        AssertInvalid(RawMessage.Signal("(v)", RawMessage.Body(b =>
        {
            for (var i = 1; i < DBusSignature.MaxValueDepth; i++) b.Signature("v");
            b.Signature("y").Byte(1);
        })), "deep");
    }

    [Fact]
    public void Signatures_nest_arrays_and_structs_at_most_thirty_two_deep()
    {
        Assert.True(DBusSignature.IsValid(new string('a', 32) + "y"));
        Assert.False(DBusSignature.IsValid(new string('a', 33) + "y"));
        Assert.True(DBusSignature.IsValid(new string('(', 32) + "y" + new string(')', 32)));
        Assert.False(DBusSignature.IsValid(new string('(', 33) + "y" + new string(')', 33)));
        AssertInvalid(RawMessage.Signal(new string('a', 33) + "y", RawMessage.Body(b => b.UInt32(0))));
    }

    [Fact]
    public void Descriptors_are_taken_as_the_header_counts_them()
    {
        var bytes = RawMessage.Message(4, f =>
        {
            RawMessage.SignalFields(f, "hh");
            f.Field(9, "u", v => v.UInt32(2));
        }, RawMessage.Body(b => b.UInt32(1).UInt32(0)));
        AssertInvalid(bytes, "file descriptors");

        // With the descriptors there, the message owns them: the ones not taken out are closed with it.
        var queue = new Queue<SafeFileHandle>();
        var first = new SafeFileHandle(-1, ownsHandle: false);
        var second = new SafeFileHandle(-1, ownsHandle: false);
        queue.Enqueue(first);
        queue.Enqueue(second);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(bytes.Length);
        bytes.CopyTo(buffer, 0);
        var message = DBusMessage.Parse(buffer, bytes.Length, queue);
        Assert.Equal(2, message.UnixFdCount);
        Assert.Empty(queue);
        var reader = message.GetReader();
        Assert.Same(second, reader.ReadUnixFd());
        // The second value refers to the first descriptor, left in the message.
        Assert.Equal(0, reader.ReadUnixFdIndex());
        Assert.Throws<InvalidDBusMessageException>(() => message.GetReader().ReadUnixFd());
        message.Dispose();
        Assert.True(first.IsClosed);
        Assert.False(second.IsClosed);
        second.Dispose();

        var outOfRange = RawMessage.Message(4, f =>
        {
            RawMessage.SignalFields(f, "h");
            f.Field(9, "u", v => v.UInt32(1));
        }, RawMessage.Body(b => b.UInt32(1)));
        var third = new SafeFileHandle(-1, ownsHandle: false);
        queue.Enqueue(third);
        buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(outOfRange.Length);
        outOfRange.CopyTo(buffer, 0);
        Assert.Throws<InvalidDBusMessageException>(() => DBusMessage.Parse(buffer, outOfRange.Length, queue));
        // A refused message closes the descriptors that came with it.
        Assert.True(third.IsClosed);
    }
}
