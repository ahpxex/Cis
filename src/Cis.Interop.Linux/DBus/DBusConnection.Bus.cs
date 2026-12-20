namespace Cis.Interop.Linux;

/// <summary>How <see cref="DBusConnection.RequestNameAsync"/> asks for a name.</summary>
[Flags]
internal enum DBusRequestNameFlags : uint
{
    None = 0,

    /// <summary>Let another connection that asks with <see cref="ReplaceExisting"/> take the name.</summary>
    AllowReplacement = 0x1,

    /// <summary>Take the name from its owner if the owner allowed replacement.</summary>
    ReplaceExisting = 0x2,

    /// <summary>Don't wait in the queue for the name when it is taken.</summary>
    DoNotQueue = 0x4,
}

/// <summary>What the bus answers <c>RequestName</c>.</summary>
internal enum DBusRequestNameReply : uint
{
    PrimaryOwner = 1,
    InQueue = 2,
    Exists = 3,
    AlreadyOwner = 4,
}

/// <summary>What the bus answers <c>ReleaseName</c>.</summary>
internal enum DBusReleaseNameReply : uint
{
    Released = 1,
    NonExistent = 2,
    NotOwner = 3,
}

// The bus's own methods the platform uses. Their replies are read on the reader thread: they are the connection's,
// and reading them there means a caller on the delivery context can wait for them without waiting for itself.
internal sealed partial class DBusConnection
{
    /// <summary>Asks the bus for the well-known <paramref name="name"/>.</summary>
    public Task<DBusRequestNameReply> RequestNameAsync(string name, DBusRequestNameFlags flags = DBusRequestNameFlags.DoNotQueue, CancellationToken cancellationToken = default)
    {
        DBusNames.ValidateBusName(name, nameof(name));
        if (DBusNames.IsUniqueName(name)) throw new ArgumentException("Only well-known names can be requested.", nameof(name));
        var call = DBusMessageWriter.MethodCall(BusName, BusPath, BusInterface, "RequestName", "su");
        call.WriteString(name);
        call.WriteUInt32((uint)flags);
        return CallInlineAsync(call, static reply => (DBusRequestNameReply)ReadUInt32(reply), cancellationToken: cancellationToken);
    }

    /// <summary>Gives up the well-known <paramref name="name"/> (or leaves its queue).</summary>
    public Task<DBusReleaseNameReply> ReleaseNameAsync(string name, CancellationToken cancellationToken = default)
    {
        DBusNames.ValidateBusName(name, nameof(name));
        return CallInlineAsync(BusCall("ReleaseName", name), static reply => (DBusReleaseNameReply)ReadUInt32(reply), cancellationToken: cancellationToken);
    }

    /// <summary>The unique name of <paramref name="name"/>'s owner; fails with <see cref="DBusErrors.NameHasNoOwner"/> when nobody owns it.</summary>
    public Task<string> GetNameOwnerAsync(string name, CancellationToken cancellationToken = default)
    {
        DBusNames.ValidateBusName(name, nameof(name));
        return CallInlineAsync(BusCall("GetNameOwner", name), static reply =>
        {
            reply.ExpectSignature("s");
            return reply.GetReader().ReadString();
        }, cancellationToken: cancellationToken);
    }

    /// <summary>Whether anybody owns <paramref name="name"/>.</summary>
    public Task<bool> NameHasOwnerAsync(string name, CancellationToken cancellationToken = default)
    {
        DBusNames.ValidateBusName(name, nameof(name));
        return CallInlineAsync(BusCall("NameHasOwner", name), static reply =>
        {
            reply.ExpectSignature("b");
            return reply.GetReader().ReadBoolean();
        }, cancellationToken: cancellationToken);
    }

    /// <summary>The names on the bus, unique and well-known.</summary>
    public Task<string[]> ListNamesAsync(CancellationToken cancellationToken = default) =>
        CallInlineAsync(DBusMessageWriter.MethodCall(BusName, BusPath, BusInterface, "ListNames"), static reply =>
        {
            reply.ExpectSignature("as");
            var reader = reply.GetReader();
            var names = new List<string>();
            var end = reader.BeginArray(DBusType.String);
            while (reader.HasNext(end)) names.Add(reader.ReadString());
            return names.ToArray();
        }, cancellationToken: cancellationToken);

    private static uint ReadUInt32(DBusMessage reply)
    {
        reply.ExpectSignature("u");
        return reply.GetReader().ReadUInt32();
    }
}
