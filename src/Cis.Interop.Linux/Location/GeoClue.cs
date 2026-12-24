namespace Cis.Interop.Linux;

/// <summary>
/// GeoClue (<c>org.freedesktop.GeoClue2</c>, on the system bus), which finds out where the computer is from the networks
/// around it, a modem or a receiver: an app has a client object of its own, says how exactly it wants the location and
/// starts it, at which the desktop's agent asks the user unless they answered before; the client then signals each new
/// location.
/// </summary>
/// <remarks>
/// GeoClue knows the app by the desktop file id its client says (<see cref="ConfigureAsync"/>), which it needs to have
/// the agent ask.
/// </remarks>
internal static class GeoClue
{
    public const string Name = "org.freedesktop.GeoClue2";
    public const string ManagerPath = "/org/freedesktop/GeoClue2/Manager";
    public const string ManagerInterface = "org.freedesktop.GeoClue2.Manager";
    public const string ClientInterface = "org.freedesktop.GeoClue2.Client";
    public const string LocationInterface = "org.freedesktop.GeoClue2.Location";

    // GClueAccuracyLevel.
    public const uint CityLevel = 4;
    public const uint StreetLevel = 6;
    public const uint ExactLevel = 8;

    /// <summary>Makes a client of the app's own (<c>CreateClient</c>), its path; <see cref="Delete"/> it when done.</summary>
    /// <exception cref="DBusException">There is no GeoClue (<see cref="DBusException.IsAbsence"/>), or it refused.</exception>
    public static Task<string> CreateClientAsync(DBusConnection systemBus)
    {
        ArgumentNullException.ThrowIfNull(systemBus);
        return systemBus.CallAsync(DBusMessageWriter.MethodCall(Name, ManagerPath, ManagerInterface, "CreateClient"), static reply =>
        {
            reply.ExpectSignature("o");
            return reply.GetReader().ReadObjectPath();
        });
    }

    /// <summary>
    /// Says whose <paramref name="client"/> is (<paramref name="desktopId"/>, the desktop file's name without its
    /// extension), how exactly it wants the location (<paramref name="level"/>) and how many meters apart.
    /// </summary>
    public static async Task ConfigureAsync(DBusConnection systemBus, string client, string desktopId, uint level, uint distance)
    {
        await SetAsync(systemBus, client, "DesktopId", DBusValue.String(desktopId)).ConfigureAwait(false);
        await SetAsync(systemBus, client, "RequestedAccuracyLevel", DBusValue.UInt32(level)).ConfigureAwait(false);
        await SetAsync(systemBus, client, "DistanceThreshold", DBusValue.UInt32(distance)).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts <paramref name="client"/> (<c>Start</c>), which completes once the app is allowed: the desktop's agent asks
    /// the user the first time, however long they take.
    /// </summary>
    /// <exception cref="DBusException">
    /// <see cref="DBusErrors.AccessDenied"/>: the user (or, without an agent, GeoClue's configuration) doesn't allow it.
    /// </exception>
    public static Task StartAsync(DBusConnection systemBus, string client) =>
        systemBus.CallAsync(DBusMessageWriter.MethodCall(Name, client, ClientInterface, "Start"));

    /// <summary>Does away with <paramref name="client"/> (<c>DeleteClient</c>), which stops it; no answer is waited for.</summary>
    public static void Delete(DBusConnection systemBus, string client)
    {
        var call = DBusMessageWriter.MethodCall(Name, ManagerPath, ManagerInterface, "DeleteClient", "o");
        call.WriteObjectPath(client);
        systemBus.TrySend(call);
    }

    /// <summary>The place the location object at <paramref name="location"/> tells (<c>LocationUpdated</c>'s new one); null where it tells none.</summary>
    public static Task<GeoPosition?> ReadLocationAsync(DBusConnection systemBus, string location)
    {
        var call = DBusMessageWriter.MethodCall(Name, location, DBusConnection.PropertiesInterface, "GetAll", "s");
        call.WriteString(LocationInterface);
        return systemBus.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("a{sv}");
            return GeoPosition.Read(reply.GetReader().ReadValue("a{sv}"));
        });
    }

    private static Task SetAsync(DBusConnection systemBus, string client, string property, DBusValue value)
    {
        var call = DBusMessageWriter.MethodCall(Name, client, DBusConnection.PropertiesInterface, "Set", "ssv");
        call.WriteString(ClientInterface);
        call.WriteString(property);
        call.WriteVariant(value);
        return systemBus.CallAsync(call);
    }
}
