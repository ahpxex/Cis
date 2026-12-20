namespace Cis.Interop.Linux.Tests;

/// <summary>Server addresses as the specification writes them: transports, key-value pairs, escapes, several to try in turn.</summary>
public sealed class AddressTests
{
    [Fact]
    public void An_address_lists_entries_to_try_with_their_properties()
    {
        var entries = DBusAddress.Parse("unix:path=/run/user/1000/bus;unix:abstract=/tmp/dbus-X,guid=00ff;tcp:host=localhost,port=4000");
        Assert.Equal(3, entries.Count);
        Assert.Equal("unix", entries[0].Transport);
        Assert.Equal("/run/user/1000/bus", entries[0]["path"]);
        Assert.Null(entries[0]["abstract"]);
        Assert.Equal("/tmp/dbus-X", entries[1]["abstract"]);
        Assert.Equal("00ff", entries[1]["guid"]);
        Assert.Equal("tcp", entries[2].Transport);
        Assert.Equal("4000", entries[2]["port"]);
    }

    [Fact]
    public void Escaped_bytes_are_unescaped_as_UTF8_and_escaped_back()
    {
        var entry = DBusAddress.Parse("unix:path=/home/%c3%a9l%C3%A8ve/a%2cb%3bc%3d%20d")[0];
        Assert.Equal("/home/\u00e9l\u00e8ve/a,b;c= d", entry["path"]);
        Assert.Equal("unix:path=/home/%c3%a9l%c3%a8ve/a%2cb%3bc%3d%20d", entry.ToString());
        Assert.Equal("/run/user/1000/bus", DBusAddress.Escape("/run/user/1000/bus"));
        Assert.Equal("a%2cb", DBusAddress.Escape("a,b"));
        Assert.Equal(entry["path"], DBusAddress.Parse("unix:path=" + DBusAddress.Escape(entry["path"]!))[0]["path"]);
    }

    [Fact]
    public void Empty_entries_are_skipped_and_an_entry_may_have_no_properties()
    {
        var entries = DBusAddress.Parse(";unix:path=/a;;autolaunch:");
        Assert.Equal(2, entries.Count);
        Assert.Equal("autolaunch", entries[1].Transport);
        Assert.Empty(entries[1].Properties);
    }

    [Theory]
    [InlineData("")]
    [InlineData(";")]
    [InlineData("unix")]
    [InlineData(":path=/a")]
    [InlineData("unix:path")]
    [InlineData("unix:=/a")]
    [InlineData("unix:path=/a,path=/b")]
    [InlineData("unix:path=/a%2")]
    [InlineData("unix:path=/a%zz")]
    [InlineData("unix:path=/a%ff")]
    public void Malformed_addresses_are_refused_as_bad_addresses(string address)
    {
        var error = Assert.Throws<DBusException>(() => DBusAddress.Parse(address));
        Assert.Equal(DBusErrors.BadAddress, error.ErrorName);
    }
}
