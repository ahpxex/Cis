namespace Cis.Interop.Linux;

/// <summary>
/// The desktop portal's permission store (<c>org.freedesktop.impl.portal.PermissionStore</c>, <c>xdg-permission-store</c>),
/// where the portal keeps what the user allowed each app: tables of entries, each entry's permissions by app id (the
/// camera's answer is table <c>devices</c>, id <c>camera</c>, <c>yes</c> or <c>no</c>).
/// </summary>
/// <remarks>
/// The store serves the portal, not apps: a Flatpak reaches it only where its manifest lets it talk to the name. So a
/// read can fail with the bus refusing (<see cref="DBusErrors.AccessDenied"/>) or not knowing the name
/// (<see cref="DBusException.IsAbsence"/>), which the caller takes as not knowing.
/// </remarks>
internal static class PermissionStore
{
    public const string Name = "org.freedesktop.impl.portal.PermissionStore";
    public const string Path = "/org/freedesktop/impl/portal/PermissionStore";
    public const string Interface = Name;

    /// <summary>The store's error for an entry it hasn't.</summary>
    public const string NotFoundError = "org.freedesktop.portal.Error.NotFound";

    /// <summary>The table of devices' permissions, and its entry for the cameras.</summary>
    public const string DevicesTable = "devices";

    public const string CameraEntry = "camera";

    /// <summary>
    /// The permissions entry <paramref name="id"/> of <paramref name="table"/> keeps for <paramref name="appId"/>
    /// (<c>Lookup</c>); null where the entry, or the app in it, isn't there (the user wasn't asked).
    /// </summary>
    /// <exception cref="DBusException">The store couldn't be read (see the remarks).</exception>
    public static async Task<IReadOnlyList<string>?> LookupAsync(DBusConnection connection, string table, string id, string appId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var call = DBusMessageWriter.MethodCall(Name, Path, Interface, "Lookup", "ss");
        call.WriteString(table);
        call.WriteString(id);
        DBusValue permissions;
        try
        {
            permissions = await connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("a{sas}v");
                return reply.GetReader().ReadValue("a{sas}");
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (exception.ErrorName == NotFoundError)
        {
            return null;
        }
        if (!permissions.TryGetValue(appId, out var granted)) return null;
        var list = new string[granted.Count];
        for (var i = 0; i < list.Length; i++) list[i] = granted[i].AsString();
        return list;
    }
}
