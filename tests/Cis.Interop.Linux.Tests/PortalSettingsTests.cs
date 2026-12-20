namespace Cis.Interop.Linux.Tests;

/// <summary>
/// The Settings portal reader against a fake portal on the private bus (each version's methods, as
/// xdg-desktop-portal answers them), and its reading of the appearance values on any system.
/// </summary>
public sealed class PortalSettingsTests(PrivateBus bus) : IClassFixture<PrivateBus>
{
    private static readonly (string Namespace, string Key, DBusValue Value)[] s_desktop =
    [
        (PortalSettings.AppearanceNamespace, PortalSettings.ColorSchemeKey, DBusValue.UInt32(1)),
        (PortalSettings.AppearanceNamespace, PortalSettings.AccentColorKey, DBusValue.Struct(DBusValue.Double(0.2), DBusValue.Double(0.4), DBusValue.Double(0.6))),
        (PortalSettings.AppearanceNamespace, PortalSettings.ContrastKey, DBusValue.UInt32(1)),
        (PortalSettings.GnomeInterfaceNamespace, PortalSettings.EnableAnimationsKey, DBusValue.Boolean(false)),
        (PortalSettings.GnomeInterfaceNamespace, PortalSettings.TextScalingFactorKey, DBusValue.Double(1.25)),
        (PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorBlinkKey, DBusValue.Boolean(true)),
        (PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorBlinkTimeKey, DBusValue.Int32(1200)),
        (PortalSettings.GnomeInterfaceNamespace, PortalSettings.OverlayScrollingKey, DBusValue.Boolean(true)),
        (PortalSettings.GnomeInterfaceNamespace, PortalSettings.PrimaryPasteKey, DBusValue.Boolean(false)),
        (PortalSettings.GnomeInterfaceNamespace, "gtk-theme", DBusValue.String("Adwaita")),
        ("org.gnome.desktop.wm.preferences", "button-layout", DBusValue.String("appmenu:close")),
    ];

    [Fact]
    public async Task Settings_are_read_from_a_portal_of_version_two()
    {
        bus.Require();
        using var portal = await FakePortal.StartAsync(bus, version: 2, s_desktop);
        using var connection = await bus.ConnectAsync().Within();
        using var settings = await PortalSettings.OpenAsync(connection, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.True(settings.IsAvailable);
        Assert.Equal(2u, settings.Version);
        Assert.Equal(PortalColorScheme.Dark, settings.ColorScheme);
        Assert.Equal(new PortalAccentColor(0.2, 0.4, 0.6), settings.AccentColor);
        Assert.Equal(PortalContrast.High, settings.Contrast);
        Assert.False(settings.GetBoolean(PortalSettings.GnomeInterfaceNamespace, PortalSettings.EnableAnimationsKey));
        Assert.Equal(1.25, settings.GetDouble(PortalSettings.GnomeInterfaceNamespace, PortalSettings.TextScalingFactorKey));
        Assert.True(settings.GetBoolean(PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorBlinkKey));
        Assert.Equal(1200, settings.GetInteger(PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorBlinkTimeKey));
        Assert.True(settings.GetBoolean(PortalSettings.GnomeInterfaceNamespace, PortalSettings.OverlayScrollingKey));
        Assert.False(settings.GetBoolean(PortalSettings.GnomeInterfaceNamespace, PortalSettings.PrimaryPasteKey));
        Assert.Equal("Adwaita", settings.GetString(PortalSettings.GnomeInterfaceNamespace, "gtk-theme"));
        // Values of other types, or missing, read as nothing.
        Assert.Null(settings.GetDouble(PortalSettings.GnomeInterfaceNamespace, PortalSettings.EnableAnimationsKey));
        Assert.Null(settings.GetBoolean(PortalSettings.GnomeInterfaceNamespace, "missing"));
        // Only the namespaces asked for are read.
        Assert.False(settings.TryGetValue("org.gnome.desktop.wm.preferences", "button-layout", out _));

        Assert.Equal(DBusValue.String("appmenu:close"), await settings.ReadAsync("org.gnome.desktop.wm.preferences", "button-layout", cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal("appmenu:close", settings.GetString("org.gnome.desktop.wm.preferences", "button-layout"));
        Assert.Null(await settings.ReadAsync("org.example", "nothing", cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(["ReadAll", "ReadOne", "ReadOne"], portal.Calls.Where(call => call.StartsWith("Read", StringComparison.Ordinal)));

        var all = await settings.ReadAllAsync(["org.gnome.desktop.*"], cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Equal(DBusValue.String("appmenu:close"), all[("org.gnome.desktop.wm.preferences", "button-layout")]);
        Assert.Equal(DBusValue.Double(1.25), all[(PortalSettings.GnomeInterfaceNamespace, PortalSettings.TextScalingFactorKey)]);
        Assert.DoesNotContain(all.Keys, setting => setting.Namespace == PortalSettings.AppearanceNamespace);
    }

    [Fact]
    public async Task Changes_are_followed_as_the_portal_signals_them_on_the_delivery_context()
    {
        bus.Require();
        using var portal = await FakePortal.StartAsync(bus, version: 2, s_desktop);
        using var context = new QueueContext();
        using var connection = await bus.ConnectAsync(context).Within();
        using var settings = await PortalSettings.OpenAsync(connection, cancellationToken: TestContext.Current.CancellationToken).Within();
        var changes = new List<(string, string, DBusValue)>();
        var onContext = true;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.Changed += (ns, key, value) =>
        {
            onContext &= context.IsCurrent;
            changes.Add((ns, key, value));
            if (changes.Count == 2) second.TrySetResult();
        };
        portal.Change(PortalSettings.AppearanceNamespace, PortalSettings.ColorSchemeKey, DBusValue.UInt32(2));
        portal.Change(PortalSettings.GnomeInterfaceNamespace, PortalSettings.TextScalingFactorKey, DBusValue.Double(1.5));
        await second.Task.Within();
        Assert.True(onContext);
        Assert.Equal((PortalSettings.AppearanceNamespace, PortalSettings.ColorSchemeKey, DBusValue.UInt32(2)), changes[0]);
        Assert.Equal(PortalColorScheme.Light, settings.ColorScheme);
        Assert.Equal(1.5, settings.GetDouble(PortalSettings.GnomeInterfaceNamespace, PortalSettings.TextScalingFactorKey));

        // Signals from another connection that isn't the portal are not the portal's.
        using var impostor = await bus.ConnectAsync().Within();
        var signal = DBusMessageWriter.Signal(PortalSettings.PortalPath, PortalSettings.SettingsInterface, "SettingChanged", "ssv");
        signal.WriteString(PortalSettings.AppearanceNamespace);
        signal.WriteString(PortalSettings.ColorSchemeKey);
        signal.WriteVariant(DBusValue.UInt32(1));
        impostor.Send(signal);
        await Waits.RoundTripAsync(impostor, connection);
        Assert.Equal(PortalColorScheme.Light, settings.ColorScheme);

        // Once disposed, the reader stops following.
        settings.Dispose();
        portal.Change(PortalSettings.AppearanceNamespace, PortalSettings.ColorSchemeKey, DBusValue.UInt32(1));
        await Waits.RoundTripAsync(portal.Connection, connection);
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public async Task An_older_portal_is_read_with_Read_and_its_value_in_a_variant()
    {
        bus.Require();
        using var portal = await FakePortal.StartAsync(bus, version: 1, s_desktop);
        using var connection = await bus.ConnectAsync().Within();
        using var settings = await PortalSettings.OpenAsync(connection, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Equal(1u, settings.Version);
        Assert.Equal(DBusValue.UInt32(1), await settings.ReadAsync(PortalSettings.AppearanceNamespace, PortalSettings.ColorSchemeKey, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Null(await settings.ReadAsync("org.example", "nothing", cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.DoesNotContain("ReadOne", portal.Calls);
    }

    [Fact]
    public async Task A_portal_that_states_no_version_is_tried_with_ReadOne_then_Read()
    {
        bus.Require();
        using var portal = await FakePortal.StartAsync(bus, version: 0, s_desktop);
        using var connection = await bus.ConnectAsync().Within();
        using var settings = await PortalSettings.OpenAsync(connection, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.True(settings.IsAvailable);
        Assert.Equal(0u, settings.Version);
        Assert.Equal(DBusValue.Double(1.25), await settings.ReadAsync(PortalSettings.GnomeInterfaceNamespace, PortalSettings.TextScalingFactorKey, cancellationToken: TestContext.Current.CancellationToken).Within());
        Assert.Equal(["ReadAll", "ReadOne", "Read"], portal.Calls.Where(call => call.StartsWith("Read", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Without_a_portal_nothing_is_available_and_the_defaults_hold()
    {
        bus.Require();
        using var connection = await bus.ConnectAsync().Within();
        using var settings = await PortalSettings.OpenAsync(connection, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.False(settings.IsAvailable);
        Assert.Equal(PortalColorScheme.NoPreference, settings.ColorScheme);
        Assert.Null(settings.AccentColor);
        Assert.Equal(PortalContrast.Normal, settings.Contrast);
        Assert.Null(settings.GetBoolean(PortalSettings.GnomeInterfaceNamespace, PortalSettings.EnableAnimationsKey));

        // A portal that starts later is heard from once it signals.
        using var portal = await FakePortal.StartAsync(bus, version: 2, s_desktop);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.Changed += (_, _, _) => changed.TrySetResult();
        portal.Change(PortalSettings.AppearanceNamespace, PortalSettings.ColorSchemeKey, DBusValue.UInt32(2));
        await changed.Task.Within();
        Assert.Equal(PortalColorScheme.Light, settings.ColorScheme);
    }

    [Fact]
    public void Appearance_values_outside_their_ranges_mean_no_preference()
    {
        Assert.Equal(PortalColorScheme.NoPreference, PortalSettings.ParseColorScheme(DBusValue.UInt32(0)));
        Assert.Equal(PortalColorScheme.Dark, PortalSettings.ParseColorScheme(DBusValue.UInt32(1)));
        Assert.Equal(PortalColorScheme.Light, PortalSettings.ParseColorScheme(DBusValue.UInt32(2)));
        Assert.Equal(PortalColorScheme.NoPreference, PortalSettings.ParseColorScheme(DBusValue.UInt32(3)));
        Assert.Equal(PortalColorScheme.NoPreference, PortalSettings.ParseColorScheme(DBusValue.Int32(1)));
        Assert.Equal(PortalContrast.High, PortalSettings.ParseContrast(DBusValue.UInt32(1)));
        Assert.Equal(PortalContrast.Normal, PortalSettings.ParseContrast(DBusValue.UInt32(0)));
        Assert.Equal(PortalContrast.Normal, PortalSettings.ParseContrast(DBusValue.UInt32(2)));
        Assert.Equal(PortalContrast.Normal, PortalSettings.ParseContrast(DBusValue.String("high")));

        static DBusValue Color(double red, double green, double blue) => DBusValue.Struct(DBusValue.Double(red), DBusValue.Double(green), DBusValue.Double(blue));
        Assert.Equal(new PortalAccentColor(0, 0.5, 1), PortalSettings.ParseAccentColor(Color(0, 0.5, 1)));
        // GNOME and KDE send a channel out of range (-1) for "no accent color".
        Assert.Null(PortalSettings.ParseAccentColor(Color(-1, -1, -1)));
        Assert.Null(PortalSettings.ParseAccentColor(Color(0.5, 1.5, 0.5)));
        Assert.Null(PortalSettings.ParseAccentColor(Color(double.NaN, 0, 0)));
        Assert.Null(PortalSettings.ParseAccentColor(DBusValue.Struct(DBusValue.Double(0), DBusValue.Double(0))));
        Assert.Null(PortalSettings.ParseAccentColor(DBusValue.UInt32(1)));
        Assert.Null(PortalSettings.ParseAccentColor(default));
    }

    /// <summary>
    /// A Settings portal on the bus under the portal's name: version 2 has ReadAll, ReadOne and the deprecated Read
    /// (whose value comes in a second variant), version 1 lacks ReadOne, version 0 also lacks the version property.
    /// </summary>
    private sealed class FakePortal : IDisposable
    {
        private readonly Dictionary<(string Namespace, string Key), DBusValue> _settings = [];
        private readonly bool _hasReadOne;
        private IDisposable? _registration;

        private FakePortal(DBusConnection connection, bool hasReadOne)
        {
            Connection = connection;
            _hasReadOne = hasReadOne;
        }

        public DBusConnection Connection { get; }

        /// <summary>The members called, in order.</summary>
        public List<string> Calls { get; } = [];

        public static async Task<FakePortal> StartAsync(PrivateBus bus, uint version, IEnumerable<(string Namespace, string Key, DBusValue Value)> settings)
        {
            var portal = new FakePortal(await bus.ConnectAsync().Within(), hasReadOne: version >= 2);
            foreach (var (ns, key, value) in settings) portal._settings[(ns, key)] = value;
            DBusMethodInfo[] methods = version >= 2
                ? [new("ReadAll", [new("namespaces", "as")], [new("value", "a{sa{sv}}")]), new("ReadOne", [new("namespace", "s"), new("key", "s")], [new("value", "v")]), new("Read", [new("namespace", "s"), new("key", "s")], [new("value", "v")])]
                : [new("ReadAll", [new("namespaces", "as")], [new("value", "a{sa{sv}}")]), new("Read", [new("namespace", "s"), new("key", "s")], [new("value", "v")])];
            var info = new DBusInterfaceInfo(PortalSettings.SettingsInterface, methods,
                [new DBusSignalInfo("SettingChanged", [new("namespace", "s"), new("key", "s"), new("value", "v")])],
                version > 0 ? [new DBusPropertyInfo("version", "u")] : []);
            var settingsInterface = new TestInterface(info, portal.Handle);
            if (version > 0) settingsInterface.Properties["version"] = DBusValue.UInt32(version);
            portal._registration = portal.Connection.RegisterObject(PortalSettings.PortalPath, DBusObject.Of(settingsInterface));
            Assert.Equal(DBusRequestNameReply.PrimaryOwner, await portal.Connection.RequestNameAsync(PortalSettings.PortalName).Within());
            return portal;
        }

        /// <summary>Changes a setting and signals it.</summary>
        public void Change(string ns, string key, DBusValue value)
        {
            lock (_settings) _settings[(ns, key)] = value;
            var signal = DBusMessageWriter.Signal(PortalSettings.PortalPath, PortalSettings.SettingsInterface, "SettingChanged", "ssv");
            signal.WriteString(ns);
            signal.WriteString(key);
            signal.WriteVariant(value);
            Connection.Send(signal);
        }

        public void Dispose()
        {
            _registration?.Dispose();
            Connection.Dispose();
        }

        private bool Handle(DBusMethodCall call)
        {
            lock (Calls) Calls.Add(call.Member);
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "ReadAll":
                    var patterns = reader.ReadValue("as");
                    var reply = call.CreateReply("a{sa{sv}}");
                    reply.BeginArray();
                    lock (_settings)
                    {
                        foreach (var group in _settings.GroupBy(setting => setting.Key.Namespace))
                        {
                            if (!Wanted(group.Key, patterns)) continue;
                            reply.BeginDictEntry();
                            reply.WriteString(group.Key);
                            reply.BeginArray();
                            foreach (var ((_, key), value) in group)
                            {
                                reply.BeginDictEntry();
                                reply.WriteString(key);
                                reply.WriteVariant(value);
                                reply.EndDictEntry();
                            }
                            reply.EndArray();
                            reply.EndDictEntry();
                        }
                    }
                    reply.EndArray();
                    call.Reply(reply);
                    return true;
                case "ReadOne" when _hasReadOne:
                case "Read":
                    var setting = (reader.ReadString(), reader.ReadString());
                    DBusValue found;
                    lock (_settings)
                    {
                        if (!_settings.TryGetValue(setting, out found))
                            throw new DBusException(PortalSettings.NotFoundError, "Requested setting not found");
                    }
                    var one = call.CreateReply("v");
                    one.WriteVariant(call.Member == "Read" ? DBusValue.Variant(found) : found);
                    call.Reply(one);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>As xdg-desktop-portal matches namespaces: exactly, or by a prefix ending in <c>*</c>; no patterns (or an empty one) is everything.</summary>
        private static bool Wanted(string ns, DBusValue patterns)
        {
            if (patterns.Count == 0) return true;
            for (var i = 0; i < patterns.Count; i++)
            {
                var pattern = patterns[i].AsString();
                if (pattern.Length == 0 || pattern == ns) return true;
                if (pattern.EndsWith('*') && ns.StartsWith(pattern[..^1], StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }
}
