namespace Cis.Interop.Linux.Tests;

/// <summary>
/// The wire format against GLib's (<see cref="GoldenMessages"/>): bodies written here are byte for byte GLib's, and
/// GLib's messages in either byte order parse to the same header fields and values.
/// </summary>
public sealed class MarshallingTests
{
    private static DBusValue SignalBody(DBusMessage message)
    {
        var reader = message.GetReader();
        return reader.ReadValue("(" + message.Signature + ")");
    }

    /// <summary>The values of <see cref="GoldenMessages.SignalLittle"/>, built here.</summary>
    private static DBusValue[] ExpectedSignalValues() =>
    [
        DBusValue.Byte(200), DBusValue.Boolean(true), DBusValue.Int16(-2), DBusValue.UInt16(65535), DBusValue.Int32(-100000),
        DBusValue.UInt32(4000000000), DBusValue.Int64(-(1L << 40)), DBusValue.UInt64((1UL << 63) + 5), DBusValue.Double(3.25),
        DBusValue.String("h\u00e9llo \u2713"), DBusValue.ObjectPath("/a/b"), DBusValue.SignatureValue("a{sv}"),
        DBusValue.Variant(DBusValue.Int32(7)),
        DBusValue.Array("(ii)", DBusValue.Struct(DBusValue.Int32(1), DBusValue.Int32(2)), DBusValue.Struct(DBusValue.Int32(3), DBusValue.Int32(4))),
        DBusValue.Dictionary(
            new("dark", DBusValue.UInt32(1)),
            new("accent", DBusValue.Struct(DBusValue.Double(0.1), DBusValue.Double(0.2), DBusValue.Double(0.3)))),
        DBusValue.Array("t"), DBusValue.Array("(x)"), DBusValue.Bytes([1, 2, 3]),
        DBusValue.Array("ay", DBusValue.Bytes([1]), DBusValue.Bytes([])),
        DBusValue.Array("v", DBusValue.Variant(DBusValue.String("x")), DBusValue.Variant(DBusValue.Variant(DBusValue.Boolean(true)))),
    ];

    [Theory]
    [InlineData(GoldenMessages.SignalLittle)]
    [InlineData(GoldenMessages.SignalBig)]
    public void GLib_signals_of_every_type_parse_in_either_byte_order(string hex)
    {
        using var message = DBusMessage.Parse(Convert.FromHexString(hex));
        Assert.Equal(DBusMessageType.Signal, message.Type);
        Assert.Equal(42u, message.Serial);
        Assert.Equal("/org/example/Object", message.Path);
        Assert.Equal("org.example.Interface", message.Interface);
        Assert.Equal("Changed", message.Member);
        Assert.Equal(":1.7", message.Sender);
        Assert.Equal(":1.5", message.Destination);
        Assert.Equal("ybnqiuxtdsogva(ii)a{sv}ata(x)ayaayav", message.Signature);
        Assert.Equal(DBusValue.Struct(ExpectedSignalValues()), SignalBody(message));
    }

    [Fact]
    public void Signal_bodies_are_written_as_GLib_writes_them()
    {
        using var writer = DBusMessageWriter.Signal("/org/example/Object", "org.example.Interface", "Changed", "ybnqiuxtdsogva(ii)a{sv}ata(x)ayaayav", destination: ":1.5");
        foreach (var value in ExpectedSignalValues()) writer.WriteValue(value);
        var bytes = writer.ToArray(42, sender: ":1.7");
        using var golden = DBusMessage.Parse(Convert.FromHexString(GoldenMessages.SignalLittle));
        using var written = DBusMessage.Parse(bytes);
        Assert.Equal(Convert.ToHexString(Body(golden)), Convert.ToHexString(Body(written)));
        AssertSameHeader(golden, written);
    }

    [Fact]
    public void Writing_value_by_value_gives_the_same_body_as_writing_values()
    {
        using var writer = DBusMessageWriter.Signal("/org/example/Object", "org.example.Interface", "Changed", "ybnqiuxtdsogva(ii)a{sv}ata(x)ayaayav", destination: ":1.5");
        writer.WriteByte(200);
        writer.WriteBoolean(true);
        writer.WriteInt16(-2);
        writer.WriteUInt16(65535);
        writer.WriteInt32(-100000);
        writer.WriteUInt32(4000000000);
        writer.WriteInt64(-(1L << 40));
        writer.WriteUInt64((1UL << 63) + 5);
        writer.WriteDouble(3.25);
        writer.WriteString("h\u00e9llo \u2713");
        writer.WriteObjectPath("/a/b");
        writer.WriteSignature("a{sv}");
        writer.BeginVariant("i");
        writer.WriteInt32(7);
        writer.EndVariant();
        writer.BeginArray();
        for (var i = 1; i <= 3; i += 2)
        {
            writer.BeginStruct();
            writer.WriteInt32(i);
            writer.WriteInt32(i + 1);
            writer.EndStruct();
        }
        writer.EndArray();
        writer.BeginArray();
        writer.BeginDictEntry();
        writer.WriteString("dark");
        writer.WriteVariant(DBusValue.UInt32(1));
        writer.EndDictEntry();
        writer.BeginDictEntry();
        writer.WriteString("accent");
        writer.BeginVariant("(ddd)");
        writer.BeginStruct();
        writer.WriteDouble(0.1);
        writer.WriteDouble(0.2);
        writer.WriteDouble(0.3);
        writer.EndStruct();
        writer.EndVariant();
        writer.EndDictEntry();
        writer.EndArray();
        writer.BeginArray();
        writer.EndArray();
        writer.BeginArray();
        writer.EndArray();
        writer.WriteBytes([1, 2, 3]);
        writer.BeginArray();
        writer.WriteBytes([1]);
        writer.WriteBytes([]);
        writer.EndArray();
        writer.BeginArray();
        writer.WriteVariant(DBusValue.String("x"));
        writer.WriteVariant(DBusValue.Variant(DBusValue.Boolean(true)));
        writer.EndArray();
        using var written = DBusMessage.Parse(writer.ToArray(42, sender: ":1.7"));
        using var golden = DBusMessage.Parse(Convert.FromHexString(GoldenMessages.SignalLittle));
        Assert.Equal(Convert.ToHexString(Body(golden)), Convert.ToHexString(Body(written)));
    }

    [Theory]
    [InlineData(GoldenMessages.ReadAllLittle)]
    [InlineData(GoldenMessages.ReadAllBig)]
    public void GLib_calls_parse_and_are_written_alike(string hex)
    {
        using var golden = DBusMessage.Parse(Convert.FromHexString(hex));
        Assert.Equal(DBusMessageType.MethodCall, golden.Type);
        Assert.Equal(7u, golden.Serial);
        Assert.Equal("org.freedesktop.portal.Desktop", golden.Destination);
        Assert.Equal("/org/freedesktop/portal/desktop", golden.Path);
        Assert.Equal("org.freedesktop.portal.Settings", golden.Interface);
        Assert.Equal("ReadAll", golden.Member);
        Assert.True(golden.ExpectsReply);
        var reader = golden.GetReader();
        Assert.Equal(DBusValue.StringArray("org.freedesktop.appearance", "org.gnome.desktop.interface"), reader.ReadValue("as"));
        Assert.True(reader.IsAtEnd);

        using var writer = DBusMessageWriter.MethodCall("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop", "org.freedesktop.portal.Settings", "ReadAll", "as");
        writer.WriteStringArray(["org.freedesktop.appearance", "org.gnome.desktop.interface"]);
        using var written = DBusMessage.Parse(writer.ToArray(7));
        AssertSameHeader(golden, written);
        if (!golden.IsBigEndian) Assert.Equal(Convert.ToHexString(Body(golden)), Convert.ToHexString(Body(written)));
    }

    [Theory]
    [InlineData(GoldenMessages.HelloLittle)]
    [InlineData(GoldenMessages.HelloBig)]
    public void Calls_without_a_body_parse(string hex)
    {
        using var message = DBusMessage.Parse(Convert.FromHexString(hex));
        Assert.Equal("Hello", message.Member);
        Assert.Equal("org.freedesktop.DBus", message.Destination);
        Assert.Equal("", message.Signature);
        Assert.True(message.GetReader().IsAtEnd);
        using var writer = DBusMessageWriter.MethodCall("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "Hello");
        using var written = DBusMessage.Parse(writer.ToArray(1));
        AssertSameHeader(message, written);
    }

    [Theory]
    [InlineData(GoldenMessages.ErrorLittle)]
    [InlineData(GoldenMessages.ErrorBig)]
    public void Errors_parse_with_their_name_and_text(string hex)
    {
        using var message = DBusMessage.Parse(Convert.FromHexString(hex));
        Assert.Equal(DBusMessageType.Error, message.Type);
        Assert.Equal(7u, message.ReplySerial);
        Assert.Equal(DBusErrors.UnknownMethod, message.ErrorName);
        Assert.Equal("No such method", message.ErrorMessage);
        Assert.Equal(":1.9", message.Destination);
        using var writer = DBusMessageWriter.Error(7, ":1.9", DBusErrors.UnknownMethod, "No such method");
        using var written = DBusMessage.Parse(writer.ToArray(8));
        AssertSameHeader(message, written);
        if (!message.IsBigEndian) Assert.Equal(Convert.ToHexString(Body(message)), Convert.ToHexString(Body(written)));
    }

    [Theory]
    [InlineData(GoldenMessages.ReturnLittle)]
    [InlineData(GoldenMessages.ReturnBig)]
    public void Replies_with_variants_in_variants_parse(string hex)
    {
        using var message = DBusMessage.Parse(Convert.FromHexString(hex));
        Assert.Equal(DBusMessageType.MethodReturn, message.Type);
        Assert.Equal(3u, message.ReplySerial);
        var value = message.GetReader().ReadVariant();
        Assert.Equal(DBusValue.Variant(DBusValue.UInt32(1)), value);
        Assert.Equal(DBusValue.UInt32(1), value.WithoutVariants());
        using var writer = DBusMessageWriter.MethodReturn(3, null, "v");
        writer.WriteVariant(DBusValue.Variant(DBusValue.UInt32(1)));
        using var written = DBusMessage.Parse(writer.ToArray(4));
        if (!message.IsBigEndian) Assert.Equal(Convert.ToHexString(Body(message)), Convert.ToHexString(Body(written)));
    }

    [Fact]
    public void Empty_arrays_keep_their_elements_alignment()
    {
        // An empty array of 8-aligned elements still pads to 8 after its length: (y, at) is y, 3 bytes of padding, the
        // length, then 4 more to reach 8, though there is no element.
        using var writer = DBusMessageWriter.Signal("/", "a.b", "C", "yat");
        writer.WriteByte(1);
        writer.BeginArray();
        writer.EndArray();
        Assert.Equal("0100000000000000", Convert.ToHexString(writer.Body));
        using var message = DBusMessage.Parse(writer.ToArray(1));
        var reader = message.GetReader();
        Assert.Equal(1, reader.ReadByte());
        var end = reader.BeginArray(DBusType.UInt64);
        Assert.False(reader.HasNext(end));
        Assert.True(reader.IsAtEnd);
    }

    [Fact]
    public void Values_round_trip_through_every_container()
    {
        var values = new[]
        {
            DBusValue.Struct(DBusValue.String(""), DBusValue.Array("s")),
            DBusValue.Array("a{sv}", DBusValue.Dictionary(), DBusValue.Dictionary(new KeyValuePair<string, DBusValue>("k", DBusValue.Bytes([9])))),
            DBusValue.Array("{oa(yv)}", DBusValue.DictEntry(DBusValue.ObjectPath("/x"), DBusValue.Array("(yv)", DBusValue.Struct(DBusValue.Byte(1), DBusValue.Variant(DBusValue.Double(double.NaN)))))),
            DBusValue.Variant(DBusValue.Variant(DBusValue.Variant(DBusValue.Array("(ii)")))),
            DBusValue.Array("{ys}", DBusValue.DictEntry(DBusValue.Byte(1), DBusValue.String("one"))),
        };
        foreach (var value in values)
        {
            using var writer = DBusMessageWriter.MethodReturn(1, null, value.Signature);
            writer.WriteValue(value);
            using var message = DBusMessage.Parse(writer.ToArray(2));
            var reader = message.GetReader();
            Assert.Equal(value, reader.ReadValue(value.Signature));
            Assert.True(reader.IsAtEnd);
        }
    }

    [Fact]
    public void The_writer_refuses_values_the_signature_has_no_place_for()
    {
        using var writer = DBusMessageWriter.Signal("/", "a.b", "C", "sa(iu)");
        Assert.Throws<InvalidOperationException>(() => writer.WriteInt32(1));
        writer.WriteString("ok");
        Assert.Throws<InvalidOperationException>(() => writer.BeginStruct());
        writer.BeginArray();
        writer.BeginStruct();
        writer.WriteInt32(1);
        Assert.Throws<InvalidOperationException>(() => writer.EndStruct());
        Assert.Throws<InvalidOperationException>(() => writer.WriteInt32(2));
        Assert.Throws<InvalidOperationException>(() => writer.EndArray());
        writer.WriteUInt32(2);
        Assert.Throws<InvalidOperationException>(() => writer.WriteUInt32(3));
        writer.EndStruct();
        writer.EndArray();
        Assert.Throws<InvalidOperationException>(() => writer.WriteString("too many"));
        writer.ToArray(1);
    }

    [Fact]
    public void The_writer_refuses_to_send_a_body_with_values_missing()
    {
        using var writer = DBusMessageWriter.Signal("/", "a.b", "C", "su");
        writer.WriteString("only one");
        Assert.Throws<InvalidOperationException>(() => writer.ToArray(1));
        writer.WriteUInt32(2);
        writer.ToArray(1);
    }

    [Fact]
    public void The_writer_refuses_variants_of_other_types_and_unclosed_containers()
    {
        using var writer = DBusMessageWriter.Signal("/", "a.b", "C", "vas");
        Assert.Throws<ArgumentException>(() => writer.BeginVariant("ss"));
        Assert.Throws<InvalidOperationException>(() => writer.WriteValue(DBusValue.Int32(1)));
        writer.WriteVariant(DBusValue.Int32(1));
        writer.BeginArray();
        Assert.Throws<InvalidOperationException>(() => writer.ToArray(1));
        Assert.Throws<InvalidOperationException>(() => writer.EndStruct());
        writer.EndArray();
        writer.ToArray(1);
    }

    // Built in code: an attribute's strings are stored as UTF-8, which has no lone surrogates to carry.
    public static TheoryData<int> InvalidTexts() => [0, 1, 2];

    [Theory]
    [MemberData(nameof(InvalidTexts))]
    public void Strings_that_are_not_valid_text_are_refused(int which)
    {
        var text = which switch
        {
            0 => "nul\0inside",
            1 => "unpaired " + (char)0xd800 + " surrogate",
            _ => ((char)0xdc00).ToString(),
        };
        using var writer = DBusMessageWriter.Signal("/", "a.b", "C", "s");
        Assert.Throws<ArgumentException>(() => writer.WriteString(text));
        Assert.Throws<ArgumentException>(() => DBusValue.String(text));
    }

    [Fact]
    public void Names_in_the_header_are_checked_when_the_message_is_made()
    {
        Assert.Throws<ArgumentException>(() => DBusMessageWriter.MethodCall("dest", "/a", "a.b", "M"));
        Assert.Throws<ArgumentException>(() => DBusMessageWriter.MethodCall(null, "/a/", "a.b", "M"));
        Assert.Throws<ArgumentException>(() => DBusMessageWriter.MethodCall(null, "/a", "ab", "M"));
        Assert.Throws<ArgumentException>(() => DBusMessageWriter.MethodCall(null, "/a", "a.b", "1M"));
        Assert.Throws<ArgumentException>(() => DBusMessageWriter.Signal("/a", "a.b", "M", "a"));
        Assert.Throws<ArgumentException>(() => DBusMessageWriter.Error(1, null, "Bad", "text"));
    }

    [Fact]
    public void Descriptors_are_written_as_indexes_and_counted_in_the_header()
    {
        using var other = new Microsoft.Win32.SafeHandles.SafeFileHandle(5, ownsHandle: false);
        using var writer = DBusMessageWriter.Signal("/", "a.b", "C", "hahh");
        writer.WriteUnixFd(other);
        writer.BeginArray();
        writer.EndArray();
        writer.WriteUnixFd(other);
        Assert.Equal(2, writer.UnixFds.Count);
        var bytes = writer.ToArray(1);
        // Without the descriptors themselves the message can't be taken in.
        Assert.Throws<InvalidDBusMessageException>(() => DBusMessage.Parse(bytes));
        writer.Dispose();
        Assert.False(other.IsClosed);
    }

    private static ReadOnlySpan<byte> Body(DBusMessage message) => message.BodyBytes();

    private static void AssertSameHeader(DBusMessage expected, DBusMessage actual)
    {
        Assert.Equal(expected.Type, actual.Type);
        Assert.Equal(expected.Serial, actual.Serial);
        Assert.Equal(expected.ReplySerial, actual.ReplySerial);
        Assert.Equal(expected.Path, actual.Path);
        Assert.Equal(expected.Interface, actual.Interface);
        Assert.Equal(expected.Member, actual.Member);
        Assert.Equal(expected.ErrorName, actual.ErrorName);
        Assert.Equal(expected.Destination, actual.Destination);
        Assert.Equal(expected.Sender, actual.Sender);
        Assert.Equal(expected.Signature, actual.Signature);
        Assert.Equal(expected.UnixFdCount, actual.UnixFdCount);
    }
}
