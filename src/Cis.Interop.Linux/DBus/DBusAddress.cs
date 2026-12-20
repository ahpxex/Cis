using System.Text;

namespace Cis.Interop.Linux;

/// <summary>
/// One entry of a D-Bus server address: a transport (<c>unix</c>, <c>tcp</c>, ...) and its key-value properties.
/// An address is a list of entries separated by semicolons, tried in order; each is
/// <c>transport:key=value,key=value</c>, with any byte in a value written as <c>%xx</c>.
/// </summary>
internal sealed class DBusAddress
{
    private readonly KeyValuePair<string, string>[] _properties;

    private DBusAddress(string transport, KeyValuePair<string, string>[] properties)
    {
        Transport = transport;
        _properties = properties;
    }

    public string Transport { get; }

    public IReadOnlyList<KeyValuePair<string, string>> Properties => _properties;

    /// <summary>The value of property <paramref name="key"/>, or null.</summary>
    public string? this[string key]
    {
        get
        {
            foreach (var property in _properties)
                if (property.Key == key) return property.Value;
            return null;
        }
    }

    /// <summary>The session bus's address: <c>DBUS_SESSION_BUS_ADDRESS</c>, or else the socket <c>bus</c> in <c>XDG_RUNTIME_DIR</c> if it is there.</summary>
    public static string? SessionBusAddress()
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (!string.IsNullOrEmpty(address)) return address;
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(runtime)) return null;
        var socket = System.IO.Path.Combine(runtime, "bus");
        return File.Exists(socket) ? "unix:path=" + Escape(socket) : null;
    }

    /// <summary>The system bus's address: <c>DBUS_SYSTEM_BUS_ADDRESS</c>, or else the standard socket.</summary>
    public static string SystemBusAddress()
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SYSTEM_BUS_ADDRESS");
        return string.IsNullOrEmpty(address) ? "unix:path=/var/run/dbus/system_bus_socket" : address;
    }

    /// <summary>The entries of <paramref name="address"/>; throws <see cref="DBusException"/> (<see cref="DBusErrors.BadAddress"/>) if it isn't well formed.</summary>
    public static IReadOnlyList<DBusAddress> Parse(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var entries = new List<DBusAddress>();
        foreach (var entry in address.Split(';'))
        {
            if (entry.Length == 0) continue;
            var colon = entry.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) throw Bad(address, $"\"{entry}\" has no transport before a colon");
            var properties = new List<KeyValuePair<string, string>>();
            var rest = entry[(colon + 1)..];
            if (rest.Length > 0)
            {
                foreach (var pair in rest.Split(','))
                {
                    var equals = pair.IndexOf('=', StringComparison.Ordinal);
                    if (equals <= 0) throw Bad(address, $"\"{pair}\" isn't key=value");
                    var key = pair[..equals];
                    foreach (var property in properties)
                        if (property.Key == key) throw Bad(address, $"\"{key}\" is given twice");
                    properties.Add(new(key, Unescape(address, pair[(equals + 1)..])));
                }
            }
            entries.Add(new DBusAddress(entry[..colon], [.. properties]));
        }
        if (entries.Count == 0) throw Bad(address, "it has no entry");
        return entries;
    }

    /// <summary>Writes <paramref name="value"/> for an address, escaping every byte but the ones allowed as they are.</summary>
    public static string Escape(string value)
    {
        var text = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if (b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z'
                or (byte)'-' or (byte)'_' or (byte)'/' or (byte)'.' or (byte)'\\' or (byte)'*')
            {
                text.Append((char)b);
            }
            else
            {
                text.Append('%').Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        return text.ToString();
    }

    public override string ToString() =>
        Transport + ":" + string.Join(',', _properties.Select(property => property.Key + "=" + Escape(property.Value)));

    private static string Unescape(string address, string value)
    {
        if (!value.Contains('%', StringComparison.Ordinal)) return value;
        var bytes = new List<byte>(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '%')
            {
                if (value[i] > 0x7f) throw Bad(address, "a value has a character that isn't ASCII");
                bytes.Add((byte)value[i]);
                continue;
            }
            if (i + 2 >= value.Length || !IsHex(value[i + 1]) || !IsHex(value[i + 2])) throw Bad(address, "a % isn't followed by two hex digits");
            bytes.Add((byte)((HexValue(value[i + 1]) << 4) | HexValue(value[i + 2])));
            i += 2;
        }
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            throw Bad(address, "an escaped value isn't UTF-8");
        }
    }

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);

    private static int HexValue(char c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    private static DBusException Bad(string address, string why) => new(DBusErrors.BadAddress, $"The D-Bus address \"{address}\" is malformed: {why}.");
}
