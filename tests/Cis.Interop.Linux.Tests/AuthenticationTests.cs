using System.Text;

namespace Cis.Interop.Linux.Tests;

/// <summary>The client's side of the SASL conversation that opens a connection, line by line.</summary>
public sealed class AuthenticationTests
{
    private const string Guid = "0123456789abcdef0123456789ABCDEF";

    private static byte[] Line(string text) => Encoding.ASCII.GetBytes(text);

    private static string Text(byte[] bytes) => Encoding.ASCII.GetString(bytes);

    [Fact]
    public void The_client_names_its_user_in_hex_and_asks_to_pass_descriptors()
    {
        var authentication = new DBusAuthentication(1000, negotiateUnixFds: true);
        Assert.Equal("\0AUTH EXTERNAL 31303030\r\n", Text(authentication.InitialBytes));
        Assert.Equal("NEGOTIATE_UNIX_FD\r\n", Text(authentication.Receive(Line("OK " + Guid))));
        Assert.Equal(Guid, authentication.ServerGuid);
        Assert.False(authentication.IsComplete);
        Assert.Equal("BEGIN\r\n", Text(authentication.Receive(Line("AGREE_UNIX_FD"))));
        Assert.True(authentication.UnixFdsAgreed);
        Assert.True(authentication.IsComplete);
        Assert.Throws<InvalidOperationException>(() => authentication.Receive(Line("OK " + Guid)));
    }

    [Fact]
    public void A_server_that_passes_no_descriptors_is_still_talked_to()
    {
        var authentication = new DBusAuthentication(0, negotiateUnixFds: true);
        Assert.Equal("\0AUTH EXTERNAL 30\r\n", Text(authentication.InitialBytes));
        authentication.Receive(Line("OK " + Guid));
        Assert.Equal("BEGIN\r\n", Text(authentication.Receive(Line("ERROR \"not a Unix socket\""))));
        Assert.False(authentication.UnixFdsAgreed);
        Assert.True(authentication.IsComplete);
    }

    [Fact]
    public void Without_descriptors_the_client_begins_at_once()
    {
        var authentication = new DBusAuthentication(4294967295, negotiateUnixFds: false);
        Assert.Equal("\0AUTH EXTERNAL 34323934393637323935\r\n", Text(authentication.InitialBytes));
        Assert.Equal("BEGIN\r\n", Text(authentication.Receive(Line("OK " + Guid))));
        Assert.True(authentication.IsComplete);
        Assert.False(authentication.UnixFdsAgreed);
    }

    [Theory]
    [InlineData("REJECTED DBUS_COOKIE_SHA1 ANONYMOUS", "DBUS_COOKIE_SHA1")]
    [InlineData("REJECTED", "no other")]
    [InlineData("ERROR \"nope\"", "nope")]
    [InlineData("DATA 1234", "DATA")]
    [InlineData("AGREE_UNIX_FD", "AGREE_UNIX_FD")]
    [InlineData("OK 0123", "GUID")]
    [InlineData("OK 0123456789abcdef0123456789abcdeg", "GUID")]
    [InlineData("OK", "GUID")]
    public void Answers_out_of_turn_or_malformed_fail_authentication(string line, string mentioned)
    {
        var authentication = new DBusAuthentication(1000, negotiateUnixFds: true);
        var error = Assert.Throws<DBusException>(() => authentication.Receive(Line(line)));
        Assert.Equal(DBusErrors.AuthFailed, error.ErrorName);
        Assert.Contains(mentioned, error.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Lines_that_are_not_short_printable_text_fail_authentication()
    {
        var authentication = new DBusAuthentication(1000, negotiateUnixFds: true);
        Assert.Equal(DBusErrors.AuthFailed, Assert.Throws<DBusException>(() => authentication.Receive("OK \0"u8)).ErrorName);
        Assert.Equal(DBusErrors.AuthFailed, Assert.Throws<DBusException>(() => authentication.Receive([(byte)'O', (byte)'K', 0xc3, 0xa9])).ErrorName);
        var overlong = new byte[DBusAuthentication.MaxLineLength + 1];
        overlong.AsSpan().Fill((byte)'A');
        Assert.Equal(DBusErrors.AuthFailed, Assert.Throws<DBusException>(() => authentication.Receive(overlong)).ErrorName);
        Assert.Equal("NEGOTIATE_UNIX_FD\r\n", Text(authentication.Receive(Line("OK " + Guid))));
    }
}
