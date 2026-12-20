namespace Cis.Interop.Linux;

/// <summary>The user's light or dark preference (<c>org.freedesktop.appearance color-scheme</c>).</summary>
internal enum PortalColorScheme : uint
{
    NoPreference = 0,
    Dark = 1,
    Light = 2,
}

/// <summary>The user's contrast preference (<c>org.freedesktop.appearance contrast</c>).</summary>
internal enum PortalContrast : uint
{
    Normal = 0,
    High = 1,
}

/// <summary>The user's accent color, in sRGB, each channel 0 to 1 (<c>org.freedesktop.appearance accent-color</c>).</summary>
internal readonly record struct PortalAccentColor(double Red, double Green, double Blue);

/// <summary>
/// The desktop's settings as the XDG desktop portal's <c>org.freedesktop.portal.Settings</c> gives them: read once
/// for the namespaces asked for, kept as they change (<c>SettingChanged</c>), and read for one key on demand. The
/// appearance keys every portal has (<c>color-scheme</c>, <c>accent-color</c>, <c>contrast</c>) have typed
/// accessors; the rest (GNOME's <c>org.gnome.desktop.interface</c>, KDE's groups) are read generically.
/// </summary>
/// <remarks>
/// Values are kept as the portal sends them, with the variants around them taken off (the deprecated <c>Read</c>
/// wraps each in one more). Without a portal (or one without Settings) the reader is empty and
/// <see cref="IsAvailable"/> false; the defaults then stand. <see cref="Changed"/> is raised on the connection's
/// delivery context, after the value is kept. The initial values and the changes are applied in the order the portal
/// sent them, so a change made while the settings were being read is never lost or overtaken.
/// </remarks>
internal sealed class PortalSettings : IDisposable
{
    public const string PortalName = "org.freedesktop.portal.Desktop";
    public const string PortalPath = "/org/freedesktop/portal/desktop";
    public const string SettingsInterface = "org.freedesktop.portal.Settings";

    /// <summary>The portal's own error for a namespace or key it doesn't have.</summary>
    public const string NotFoundError = "org.freedesktop.portal.Error.NotFound";

    public const string AppearanceNamespace = "org.freedesktop.appearance";
    public const string ColorSchemeKey = "color-scheme";
    public const string AccentColorKey = "accent-color";
    public const string ContrastKey = "contrast";

    /// <summary>GNOME's interface settings, which GNOME's and other portals pass on.</summary>
    public const string GnomeInterfaceNamespace = "org.gnome.desktop.interface";
    public const string EnableAnimationsKey = "enable-animations";
    public const string TextScalingFactorKey = "text-scaling-factor";
    public const string CursorBlinkKey = "cursor-blink";
    public const string CursorThemeKey = "cursor-theme";
    public const string CursorSizeKey = "cursor-size";
    public const string CursorBlinkTimeKey = "cursor-blink-time";
    public const string CursorBlinkTimeoutKey = "cursor-blink-timeout";
    public const string OverlayScrollingKey = "overlay-scrolling";
    public const string PrimaryPasteKey = "gtk-enable-primary-paste";

    /// <summary>What <see cref="OpenAsync"/> reads unless told otherwise.</summary>
    public static IReadOnlyList<string> DefaultNamespaces { get; } = [AppearanceNamespace, GnomeInterfaceNamespace];

    private readonly DBusConnection _connection;
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Namespace, string Key), DBusValue> _values = [];
    private IDisposable? _subscription;

    private PortalSettings(DBusConnection connection) => _connection = connection;

    /// <summary>Whether a portal answered with its settings.</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>The Settings interface's version (2 added <c>ReadOne</c>); 0 when unknown.</summary>
    public uint Version { get; private set; }

    /// <summary>Raised, on the connection's delivery context, when a setting changes: its namespace, key and new value.</summary>
    public event Action<string, string, DBusValue>? Changed;

    /// <summary>
    /// Subscribes to the portal's changes, then reads everything in <paramref name="namespaces"/> (default
    /// <see cref="DefaultNamespaces"/>). Fails only with <see cref="DBusException"/>s other than the portal's absence.
    /// </summary>
    public static async Task<PortalSettings> OpenAsync(DBusConnection connection, IReadOnlyList<string>? namespaces = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var settings = new PortalSettings(connection);
        try
        {
            var rule = new DBusMatchRule { Sender = PortalName, Path = PortalPath, Interface = SettingsInterface, Member = "SettingChanged" };
            settings._subscription = await connection.AddMatchAsync(rule, settings.OnSettingChanged, cancellationToken).ConfigureAwait(false);
            try
            {
                try
                {
                    settings.Version = await settings.ReadVersionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DBusException exception) when (!IsAbsence(exception) || exception.ErrorName == DBusErrors.UnknownInterface)
                {
                    // A portal that doesn't say its version (no property) still has its settings.
                }
                await settings.ReadAllAsync(namespaces ?? DefaultNamespaces, cancellationToken).ConfigureAwait(false);
                settings.IsAvailable = true;
            }
            catch (DBusException exception) when (IsAbsence(exception))
            {
                settings.IsAvailable = false;
            }
        }
        catch
        {
            settings.Dispose();
            throw;
        }
        return settings;
    }

    /// <summary>The user's light or dark preference; <see cref="PortalColorScheme.NoPreference"/> when not known.</summary>
    public PortalColorScheme ColorScheme => TryGetValue(AppearanceNamespace, ColorSchemeKey, out var value) ? ParseColorScheme(value) : PortalColorScheme.NoPreference;

    /// <summary>The user's accent color; null when none is set or known.</summary>
    public PortalAccentColor? AccentColor => TryGetValue(AppearanceNamespace, AccentColorKey, out var value) ? ParseAccentColor(value) : null;

    /// <summary>The user's contrast preference; <see cref="PortalContrast.Normal"/> when not known.</summary>
    public PortalContrast Contrast => TryGetValue(AppearanceNamespace, ContrastKey, out var value) ? ParseContrast(value) : PortalContrast.Normal;

    /// <summary>The kept value of <paramref name="key"/> in <paramref name="namespace"/>.</summary>
    public bool TryGetValue(string @namespace, string key, out DBusValue value)
    {
        lock (_lock) return _values.TryGetValue((@namespace, key), out value);
    }

    /// <summary>A boolean setting (GNOME's <c>enable-animations</c>, <c>cursor-blink</c>, <c>overlay-scrolling</c>...); null if absent or of another type.</summary>
    public bool? GetBoolean(string @namespace, string key) =>
        TryGetValue(@namespace, key, out var value) && value.Type == DBusType.Boolean ? value.AsBoolean() : null;

    /// <summary>A double setting (GNOME's <c>text-scaling-factor</c>); null if absent or of another type.</summary>
    public double? GetDouble(string @namespace, string key) =>
        TryGetValue(@namespace, key, out var value) && value.Type == DBusType.Double ? value.AsDouble() : null;

    /// <summary>An integer setting (GNOME's <c>cursor-blink-time</c>, in milliseconds), of any integer type that fits; null otherwise.</summary>
    public long? GetInteger(string @namespace, string key)
    {
        if (!TryGetValue(@namespace, key, out var value)) return null;
        return value.Type switch
        {
            DBusType.Byte => value.AsByte(),
            DBusType.Int16 => value.AsInt16(),
            DBusType.UInt16 => value.AsUInt16(),
            DBusType.Int32 => value.AsInt32(),
            DBusType.UInt32 => value.AsUInt32(),
            DBusType.Int64 => value.AsInt64(),
            DBusType.UInt64 when value.AsUInt64() <= long.MaxValue => (long)value.AsUInt64(),
            _ => null,
        };
    }

    /// <summary>A string setting; null if absent or of another type.</summary>
    public string? GetString(string @namespace, string key) =>
        TryGetValue(@namespace, key, out var value) && value.Type == DBusType.String ? value.AsString() : null;

    /// <summary>
    /// Reads every setting in <paramref name="namespaces"/> (each a namespace, or a prefix ending in <c>*</c>), keeps
    /// them and returns them by namespace and key.
    /// </summary>
    public Task<IReadOnlyDictionary<(string Namespace, string Key), DBusValue>> ReadAllAsync(IReadOnlyList<string> namespaces, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(namespaces);
        var call = DBusMessageWriter.MethodCall(PortalName, PortalPath, SettingsInterface, "ReadAll", "as");
        call.BeginArray();
        foreach (var name in namespaces) call.WriteString(name);
        call.EndArray();
        // The reply is read on the delivery context, in order with the SettingChanged signals around it.
        return _connection.CallAsync(call, reply =>
        {
            reply.ExpectSignature("a{sa{sv}}");
            var reader = reply.GetReader();
            var read = new Dictionary<(string, string), DBusValue>();
            var end = reader.BeginArray(DBusType.DictEntry);
            while (reader.HasNext(end))
            {
                reader.BeginDictEntry();
                var @namespace = reader.ReadString();
                var keysEnd = reader.BeginArray(DBusType.DictEntry);
                while (reader.HasNext(keysEnd))
                {
                    reader.BeginDictEntry();
                    var key = reader.ReadString();
                    read[(@namespace, key)] = reader.ReadVariant().WithoutVariants();
                }
            }
            lock (_lock)
            {
                foreach (var (setting, value) in read) _values[setting] = value;
            }
            return (IReadOnlyDictionary<(string, string), DBusValue>)read;
        }, cancellationToken);
    }

    /// <summary>
    /// Reads one setting now (<c>ReadOne</c>, or on a portal older than version 2 the deprecated <c>Read</c>), keeps it
    /// and returns it; null when the portal doesn't have it.
    /// </summary>
    public async Task<DBusValue?> ReadAsync(string @namespace, string key, CancellationToken cancellationToken = default)
    {
        try
        {
            if (Version is 0 or >= 2)
            {
                try
                {
                    return await ReadOneAsync("ReadOne", @namespace, key, cancellationToken).ConfigureAwait(false);
                }
                catch (DBusException exception) when (exception.ErrorName == DBusErrors.UnknownMethod)
                {
                    // An older portal, which said no version: fall back to Read.
                }
            }
            return await ReadOneAsync("Read", @namespace, key, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (exception.ErrorName == NotFoundError)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    /// <summary>The color scheme <paramref name="value"/> (a <c>u</c>) stands for; anything unknown is no preference.</summary>
    public static PortalColorScheme ParseColorScheme(DBusValue value) =>
        value.Type == DBusType.UInt32 && value.AsUInt32() is 1 or 2 ? (PortalColorScheme)value.AsUInt32() : PortalColorScheme.NoPreference;

    /// <summary>The contrast <paramref name="value"/> (a <c>u</c>) stands for; anything unknown is normal.</summary>
    public static PortalContrast ParseContrast(DBusValue value) =>
        value.Type == DBusType.UInt32 && value.AsUInt32() == 1 ? PortalContrast.High : PortalContrast.Normal;

    /// <summary>The accent color <paramref name="value"/> (a <c>(ddd)</c>) holds; null when it isn't one, or a channel is outside 0 to 1 (meaning none is set).</summary>
    public static PortalAccentColor? ParseAccentColor(DBusValue value)
    {
        if (value.IsDefault || value.Signature != "(ddd)") return null;
        var (red, green, blue) = (value[0].AsDouble(), value[1].AsDouble(), value[2].AsDouble());
        return IsChannel(red) && IsChannel(green) && IsChannel(blue) ? new PortalAccentColor(red, green, blue) : null;
    }

    private static bool IsChannel(double channel) => channel is >= 0 and <= 1;

    private Task<DBusValue?> ReadOneAsync(string method, string @namespace, string key, CancellationToken cancellationToken)
    {
        var call = DBusMessageWriter.MethodCall(PortalName, PortalPath, SettingsInterface, method, "ss");
        call.WriteString(@namespace);
        call.WriteString(key);
        return _connection.CallAsync(call, reply =>
        {
            reply.ExpectSignature("v");
            var value = reply.GetReader().ReadVariant().WithoutVariants();
            lock (_lock) _values[(@namespace, key)] = value;
            return (DBusValue?)value;
        }, cancellationToken);
    }

    private Task<uint> ReadVersionAsync(CancellationToken cancellationToken)
    {
        var call = DBusMessageWriter.MethodCall(PortalName, PortalPath, DBusConnection.PropertiesInterface, "Get", "ss");
        call.WriteString(SettingsInterface);
        call.WriteString("version");
        return _connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("v");
            var value = reply.GetReader().ReadVariant();
            return value.Type == DBusType.UInt32 ? value.AsUInt32() : 0;
        }, cancellationToken);
    }

    private void OnSettingChanged(DBusMessage signal)
    {
        if (!signal.HasSignature("ssv")) return;
        var reader = signal.GetReader();
        var @namespace = reader.ReadString();
        var key = reader.ReadString();
        var value = reader.ReadVariant().WithoutVariants();
        lock (_lock) _values[(@namespace, key)] = value;
        Changed?.Invoke(@namespace, key, value);
    }

    /// <summary>Whether <paramref name="exception"/> says there is no portal, or no Settings in it, rather than that something failed.</summary>
    private static bool IsAbsence(DBusException exception) => exception.ErrorName is DBusErrors.ServiceUnknown or DBusErrors.NameHasNoOwner
        or DBusErrors.UnknownObject or DBusErrors.UnknownInterface or DBusErrors.UnknownMethod;
}
