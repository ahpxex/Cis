namespace Cis.Interop.Linux.Tests;

/// <summary>Match rules as the bus is told them and as the connection applies them to the signals it receives.</summary>
public sealed class MatchRuleTests
{
    private static DBusMessage Signal(string path, string iface, string member, string? sender = ":1.4", string? destination = null, string signature = "", Action<DBusMessageWriter>? body = null)
    {
        using var writer = DBusMessageWriter.Signal(path, iface, member, signature, destination);
        body?.Invoke(writer);
        return DBusMessage.Parse(writer.ToArray(1, sender));
    }

    [Fact]
    public void Rules_are_written_with_their_values_quoted()
    {
        var rule = new DBusMatchRule
        {
            Sender = "org.freedesktop.portal.Desktop",
            Interface = "org.freedesktop.portal.Settings",
            Member = "SettingChanged",
            Path = "/org/freedesktop/portal/desktop",
            Args = { [1] = "it's", [0] = "org.gnome.desktop.interface" },
        };
        rule.Validate();
        Assert.Equal(
            "type='signal',sender='org.freedesktop.portal.Desktop',interface='org.freedesktop.portal.Settings',member='SettingChanged'," +
            "path='/org/freedesktop/portal/desktop',arg0='org.gnome.desktop.interface',arg1='it'\\''s'",
            rule.ToString());
        Assert.Equal("type='signal',path_namespace='/a',arg2path='/b/',arg0namespace='org.x'",
            new DBusMatchRule { PathNamespace = "/a", ArgPaths = { [2] = "/b/" }, Arg0Namespace = "org.x" }.ToString());
    }

    [Fact]
    public void Rules_with_malformed_parts_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Sender = "not a name" }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Interface = "nodots" }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Member = "a.b" }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Path = "/a/" }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Path = "/a", PathNamespace = "/a" }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Args = { [64] = "x" } }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Args = { [1] = "x" }, ArgPaths = { [1] = "/x" } }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Args = { [0] = "x" }, Arg0Namespace = "a.b" }.Validate());
        Assert.Throws<ArgumentException>(() => new DBusMatchRule { Arg0Namespace = "a..b" }.Validate());
        new DBusMatchRule { Arg0Namespace = "org" }.Validate();
    }

    [Fact]
    public void Header_parts_match_exactly_and_path_namespaces_match_whole_elements()
    {
        using var signal = Signal("/org/example/Object", "org.example.Iface", "Changed", destination: ":1.9");
        Assert.True(new DBusMatchRule().Matches(signal, null));
        Assert.True(new DBusMatchRule { Interface = "org.example.Iface", Member = "Changed", Path = "/org/example/Object", Destination = ":1.9" }.Matches(signal, null));
        Assert.False(new DBusMatchRule { Member = "Changes" }.Matches(signal, null));
        Assert.False(new DBusMatchRule { Path = "/org/example" }.Matches(signal, null));
        Assert.False(new DBusMatchRule { Destination = ":1.8" }.Matches(signal, null));
        Assert.True(new DBusMatchRule { PathNamespace = "/org/example" }.Matches(signal, null));
        Assert.True(new DBusMatchRule { PathNamespace = "/org/example/Object" }.Matches(signal, null));
        Assert.True(new DBusMatchRule { PathNamespace = "/" }.Matches(signal, null));
        Assert.False(new DBusMatchRule { PathNamespace = "/org/ex" }.Matches(signal, null));
    }

    [Fact]
    public void A_well_known_sender_matches_through_its_current_owner()
    {
        using var signal = Signal("/a", "a.b", "C", sender: ":1.4");
        Assert.True(new DBusMatchRule { Sender = ":1.4" }.Matches(signal, null));
        Assert.False(new DBusMatchRule { Sender = ":1.5" }.Matches(signal, null));
        var wellKnown = new DBusMatchRule { Sender = "org.example.Service" };
        Assert.True(wellKnown.Matches(signal, ":1.4"));
        Assert.False(wellKnown.Matches(signal, ":1.7"));
        // A name with no owner sends nothing.
        Assert.False(wellKnown.Matches(signal, null));
        using var fromBus = Signal("/org/freedesktop/DBus", "org.freedesktop.DBus", "NameOwnerChanged", sender: "org.freedesktop.DBus");
        Assert.True(new DBusMatchRule { Sender = "org.freedesktop.DBus" }.Matches(fromBus, null));
    }

    [Fact]
    public void Arguments_match_as_strings_paths_and_namespaces()
    {
        using var signal = Signal("/a", "a.b", "C", signature: "sios", body: writer =>
        {
            writer.WriteString("org.gnome.desktop.interface");
            writer.WriteInt32(5);
            writer.WriteObjectPath("/org/a/b");
            writer.WriteString("/org/a/");
        });
        Assert.True(new DBusMatchRule { Args = { [0] = "org.gnome.desktop.interface" } }.Matches(signal, null));
        Assert.False(new DBusMatchRule { Args = { [0] = "org.gnome" } }.Matches(signal, null));
        // Only strings match arg rules; argument 1 is an int32.
        Assert.False(new DBusMatchRule { Args = { [1] = "5" } }.Matches(signal, null));
        // An argument past the last never matches.
        Assert.False(new DBusMatchRule { Args = { [4] = "x" } }.Matches(signal, null));
        Assert.True(new DBusMatchRule { Arg0Namespace = "org.gnome" }.Matches(signal, null));
        Assert.True(new DBusMatchRule { Arg0Namespace = "org.gnome.desktop.interface" }.Matches(signal, null));
        Assert.False(new DBusMatchRule { Arg0Namespace = "org.gno" }.Matches(signal, null));
        Assert.True(new DBusMatchRule { ArgPaths = { [2] = "/org/a/b" } }.Matches(signal, null));
        Assert.True(new DBusMatchRule { ArgPaths = { [2] = "/org/" } }.Matches(signal, null));
        Assert.False(new DBusMatchRule { ArgPaths = { [2] = "/org/a" } }.Matches(signal, null));
        // A value ending in a slash matches the paths under it, either way around.
        Assert.True(new DBusMatchRule { ArgPaths = { [3] = "/org/a/b/c" } }.Matches(signal, null));
        Assert.True(new DBusMatchRule { Args = { [0] = "org.gnome.desktop.interface" }, ArgPaths = { [3] = "/org/a/" } }.Matches(signal, null));
    }

    [Fact]
    public void Rules_match_only_signals()
    {
        using var writer = DBusMessageWriter.MethodCall(null, "/a", "a.b", "C");
        using var call = DBusMessage.Parse(writer.ToArray(1, ":1.4"));
        Assert.False(new DBusMatchRule().Matches(call, null));
    }
}
