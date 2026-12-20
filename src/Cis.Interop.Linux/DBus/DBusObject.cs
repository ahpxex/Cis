namespace Cis.Interop.Linux;

/// <summary>
/// An object, or a tree of objects, a connection exports (<see cref="DBusConnection.RegisterObject"/>,
/// <see cref="DBusConnection.RegisterObjectTree"/>): for each path it answers which interfaces the object there has.
/// One <see cref="DBusInterface"/> serves every path it is given for, so a tree of many objects (an accessibility
/// tree) is a handler and a few interface objects, not an object per node.
/// </summary>
internal abstract class DBusObject
{
    /// <summary>
    /// The interfaces of the object at <paramref name="path"/> (the registered path, or for a tree one under it), not
    /// counting the standard ones the connection adds; null when there is no object there.
    /// </summary>
    public abstract IReadOnlyList<DBusInterface>? GetInterfaces(string path);

    /// <summary>For a tree: adds the names of the nodes just under <paramref name="path"/>, for introspection.</summary>
    public virtual void GetChildNodes(string path, ICollection<string> names)
    {
    }

    /// <summary>An object with the same interfaces wherever it is registered.</summary>
    public static DBusObject Of(params DBusInterface[] interfaces) => new FixedObject(interfaces);

    private sealed class FixedObject(DBusInterface[] interfaces) : DBusObject
    {
        public override IReadOnlyList<DBusInterface> GetInterfaces(string path) => interfaces;
    }
}

/// <summary>
/// One interface's implementation: its methods and properties, for any number of objects (each call and property
/// access says which path it is for).
/// </summary>
internal abstract class DBusInterface(DBusInterfaceInfo info)
{
    /// <summary>The interface's name and members: the connection introspects it, checks calls' arguments and finds properties by it.</summary>
    public DBusInterfaceInfo Info { get; } = info;

    /// <summary>
    /// Handles a call to one of the interface's methods (its arguments already checked against <see cref="Info"/>
    /// when it describes the method): reply with <see cref="DBusMethodCall.Reply"/> or one of its kin, now or later.
    /// Return false for a method the interface doesn't have. A <see cref="DBusException"/> thrown is sent as the
    /// error reply; an <see cref="InvalidDBusMessageException"/> (reading arguments of other types) as InvalidArgs.
    /// </summary>
    public virtual bool HandleCall(DBusMethodCall call) => false;

    /// <summary>
    /// Writes the value of <paramref name="property"/> (one of <see cref="Info"/>'s, readable) of the object at
    /// <paramref name="path"/>: <paramref name="writer"/> is inside a variant of the property's signature.
    /// </summary>
    public virtual void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer) =>
        throw new DBusException(DBusErrors.UnknownProperty, $"{Info.Name}.{property.Name} has no value.");

    /// <summary>Sets <paramref name="property"/> (writable) of the object at <paramref name="path"/> to <paramref name="value"/>, of the property's type.</summary>
    public virtual void SetProperty(string path, DBusPropertyInfo property, DBusValue value) =>
        throw new DBusException(DBusErrors.PropertyReadOnly, $"{Info.Name}.{property.Name} can't be set.");
}

/// <summary>An interface's name, methods, signals and properties, as introspection describes them.</summary>
internal sealed class DBusInterfaceInfo
{
    public DBusInterfaceInfo(string name, DBusMethodInfo[]? methods = null, DBusSignalInfo[]? signals = null, DBusPropertyInfo[]? properties = null)
    {
        DBusNames.ValidateInterfaceName(name, nameof(name));
        Name = name;
        Methods = methods ?? [];
        Signals = signals ?? [];
        Properties = properties ?? [];
    }

    public string Name { get; }

    public IReadOnlyList<DBusMethodInfo> Methods { get; }

    public IReadOnlyList<DBusSignalInfo> Signals { get; }

    public IReadOnlyList<DBusPropertyInfo> Properties { get; }

    public DBusMethodInfo? FindMethod(string name)
    {
        foreach (var method in Methods)
            if (method.Name == name) return method;
        return null;
    }

    public DBusPropertyInfo? FindProperty(string name)
    {
        foreach (var property in Properties)
            if (property.Name == name) return property;
        return null;
    }
}

/// <summary>A named argument of a method or signal.</summary>
internal sealed class DBusArgInfo
{
    public DBusArgInfo(string name, string signature)
    {
        DBusSignature.ValidateSingle(signature, nameof(signature));
        Name = name;
        Signature = signature;
    }

    public string Name { get; }

    public string Signature { get; }
}

/// <summary>A method: its name, the arguments it takes and those it returns.</summary>
internal sealed class DBusMethodInfo
{
    public DBusMethodInfo(string name, DBusArgInfo[]? inArgs = null, DBusArgInfo[]? outArgs = null)
    {
        DBusNames.ValidateMemberName(name, nameof(name));
        Name = name;
        InArgs = inArgs ?? [];
        OutArgs = outArgs ?? [];
        InSignature = string.Concat(InArgs.Select(arg => arg.Signature));
        OutSignature = string.Concat(OutArgs.Select(arg => arg.Signature));
        DBusSignature.Validate(InSignature, nameof(inArgs));
        DBusSignature.Validate(OutSignature, nameof(outArgs));
    }

    public string Name { get; }

    public IReadOnlyList<DBusArgInfo> InArgs { get; }

    public IReadOnlyList<DBusArgInfo> OutArgs { get; }

    /// <summary>The signature a call's body has.</summary>
    public string InSignature { get; }

    /// <summary>The signature the reply's body has.</summary>
    public string OutSignature { get; }
}

/// <summary>A signal: its name and arguments.</summary>
internal sealed class DBusSignalInfo
{
    public DBusSignalInfo(string name, DBusArgInfo[]? args = null)
    {
        DBusNames.ValidateMemberName(name, nameof(name));
        Name = name;
        Args = args ?? [];
    }

    public string Name { get; }

    public IReadOnlyList<DBusArgInfo> Args { get; }
}

internal enum DBusPropertyAccess
{
    Read,
    Write,
    ReadWrite,
}

/// <summary>A property: its name, type and whether it can be read and written.</summary>
internal sealed class DBusPropertyInfo
{
    public DBusPropertyInfo(string name, string signature, DBusPropertyAccess access = DBusPropertyAccess.Read)
    {
        DBusNames.ValidateMemberName(name, nameof(name));
        DBusSignature.ValidateSingle(signature, nameof(signature));
        Name = name;
        Signature = signature;
        Access = access;
    }

    public string Name { get; }

    public string Signature { get; }

    public DBusPropertyAccess Access { get; }

    public bool IsReadable => Access != DBusPropertyAccess.Write;

    public bool IsWritable => Access != DBusPropertyAccess.Read;
}

/// <summary>
/// A method call a connection received for an exported object, handed to its <see cref="DBusInterface"/>. The
/// <see cref="Message"/> (and its body) is valid while the handler runs; the replies can be sent any time later,
/// from any thread, and only the first counts.
/// </summary>
internal sealed class DBusMethodCall
{
    private int _replied;

    internal DBusMethodCall(DBusConnection connection, DBusMessage message)
    {
        Connection = connection;
        Message = message;
        Serial = message.Serial;
        Sender = message.Sender;
        Path = message.Path!;
        Member = message.Member!;
        Interface = message.Interface;
        ExpectsReply = message.ExpectsReply;
    }

    public DBusConnection Connection { get; }

    /// <summary>The call's message; valid until the handler returns.</summary>
    public DBusMessage Message { get; }

    public uint Serial { get; }

    /// <summary>The calling connection's unique name; null on a peer-to-peer connection.</summary>
    public string? Sender { get; }

    public string Path { get; }

    public string? Interface { get; }

    public string Member { get; }

    /// <summary>Whether the caller wants a reply; when it doesn't, replies are dropped.</summary>
    public bool ExpectsReply { get; }

    /// <summary>Whether a reply (or error) has been sent.</summary>
    public bool Replied => Volatile.Read(ref _replied) != 0;

    /// <summary>A reader of the call's arguments.</summary>
    public DBusMessageReader GetReader() => Message.GetReader();

    /// <summary>A reply with a body of <paramref name="signature"/>, to write and pass to <see cref="Reply"/>.</summary>
    public DBusMessageWriter CreateReply(string signature = "") => DBusMessageWriter.MethodReturn(Serial, Sender, signature);

    /// <summary>Sends <paramref name="reply"/> (from <see cref="CreateReply"/>), which it disposes.</summary>
    public void Reply(DBusMessageWriter reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (!ExpectsReply || Interlocked.Exchange(ref _replied, 1) != 0)
        {
            reply.Dispose();
            return;
        }
        // A caller that has gone (the connection closed) needs no answer.
        Connection.TrySend(reply);
    }

    /// <summary>Replies with no values.</summary>
    public void ReplyEmpty() => Reply(CreateReply());

    /// <summary>Replies with the error <paramref name="errorName"/> and <paramref name="message"/>.</summary>
    public void ReplyError(string errorName, string message)
    {
        if (!ExpectsReply || Interlocked.Exchange(ref _replied, 1) != 0) return;
        Connection.TrySend(DBusMessageWriter.Error(Serial, Sender, errorName, message));
    }
}
