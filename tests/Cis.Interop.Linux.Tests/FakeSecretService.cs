namespace Cis.Interop.Linux.Tests;

/// <summary>
/// A stand-in for a Secret Service (gnome-keyring, KWallet) on a private bus, as the specification has one: it owns
/// <c>org.freedesktop.secrets</c>, opens encrypted sessions (<c>dh-ietf1024-sha256-aes128-cbc-pkcs7</c>, the server's
/// half of the exchange), keeps collections of items with attributes and secrets, locks collections, and asks through
/// prompt objects that the test answers (or that answer themselves, <see cref="PromptAnswer"/>).
/// </summary>
/// <remarks>
/// Secrets are kept as the client meant them: each is decrypted with its session's key as it is stored, and encrypted
/// again for the session that reads it, so a client whose key exchange or encryption were wrong reads garbage or fails.
/// Shared with the Linux backend's tests, which link the file.
/// </remarks>
internal sealed class FakeSecretService : IDisposable
{
    public const string Root = "/org/freedesktop/secrets";

    private readonly Lock _lock = new();
    private readonly Dictionary<string, SecretSessionKey?> _sessions = [];
    private readonly Dictionary<string, Collection> _collections = [];
    private readonly Dictionary<string, string> _aliases = [];
    private readonly Dictionary<string, Func<bool, DBusValue>> _prompts = [];
    private readonly List<IDisposable> _registrations = [];
    private int _next;

    private FakeSecretService(DBusConnection connection) => Connection = connection;

    public DBusConnection Connection { get; }

    /// <summary>How the prompts answer when shown: accepted (true), dismissed (false), or left for the test (null).</summary>
    public bool? PromptAnswer { get; set; } = true;

    /// <summary>The window ids prompts were shown for, in order.</summary>
    public List<string> PromptWindows { get; } = [];

    /// <summary>The prompts shown and not yet answered (when <see cref="PromptAnswer"/> is null).</summary>
    public List<string> PendingPrompts { get; } = [];

    /// <summary>Every method called, as <c>Interface.Member</c>, in order.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The algorithms sessions were asked for.</summary>
    public List<string> Algorithms { get; } = [];

    public static async Task<FakeSecretService> StartAsync(PrivateBus bus, bool withDefaultCollection = true)
    {
        var service = new FakeSecretService(await bus.ConnectAsync().Within());
        if (withDefaultCollection)
        {
            var login = service.AddCollection("login", locked: false);
            service._aliases["default"] = login;
        }
        service._registrations.Add(service.Connection.RegisterObjectTree(Root, new Objects(service)));
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await service.Connection.RequestNameAsync(SecretService.ServiceName).Within());
        return service;
    }

    /// <summary>Adds a collection named <paramref name="name"/>: its path.</summary>
    public string AddCollection(string name, bool locked)
    {
        lock (_lock)
        {
            var path = $"{Root}/collection/{name}";
            _collections[path] = new Collection(path) { Locked = locked };
            return path;
        }
    }

    /// <summary>Locks or unlocks a collection.</summary>
    public void SetLocked(string collection, bool locked)
    {
        lock (_lock) _collections[collection].Locked = locked;
    }

    /// <summary>Puts an item in <paramref name="collection"/> directly, as another client would have: its path.</summary>
    public string AddItem(string collection, IReadOnlyDictionary<string, string> attributes, string secret, string label = "")
    {
        lock (_lock)
        {
            var owner = _collections[collection];
            var path = $"{collection}/{++_next}";
            owner.Items[path] = new Item(path, label, new Dictionary<string, string>(attributes), System.Text.Encoding.UTF8.GetBytes(secret), "text/plain");
            return path;
        }
    }

    /// <summary>The items kept now, by path: their collection, label, attributes, secret (as text) and content type.</summary>
    public IReadOnlyList<(string Collection, string Path, string Label, IReadOnlyDictionary<string, string> Attributes, string Secret, string ContentType)> Items
    {
        get
        {
            lock (_lock)
            {
                return [.. _collections.Values.SelectMany(c => c.Items.Values.Select(i =>
                    (c.Path, i.Path, i.Label, (IReadOnlyDictionary<string, string>)i.Attributes, System.Text.Encoding.UTF8.GetString(i.Secret), i.ContentType)))];
            }
        }
    }

    /// <summary>Answers the prompt at <paramref name="prompt"/>, as the user would.</summary>
    public void AnswerPrompt(string prompt, bool accept)
    {
        Func<bool, DBusValue> complete;
        lock (_lock)
        {
            complete = _prompts[prompt];
            _prompts.Remove(prompt);
            PendingPrompts.Remove(prompt);
        }
        var result = complete(accept);
        var signal = DBusMessageWriter.Signal(prompt, SecretService.PromptInterface, "Completed", "bv");
        signal.WriteBoolean(!accept);
        signal.WriteVariant(accept ? result : DBusValue.String(""));
        Connection.Send(signal);
    }

    public void Dispose()
    {
        foreach (var registration in _registrations) registration.Dispose();
        Connection.Dispose();
    }

    private string AddPrompt(Func<bool, DBusValue> complete)
    {
        lock (_lock)
        {
            var path = $"{Root}/prompt/p{++_next}";
            _prompts[path] = complete;
            return path;
        }
    }

    private SecretSessionKey Session(string path) => (_sessions.TryGetValue(path, out var key) ? key : null)
        ?? throw new DBusException(SecretService.NoSessionError, "No such session.");

    private bool HandleService(DBusMethodCall call)
    {
        lock (Calls) Calls.Add("Service." + call.Member);
        var reader = call.GetReader();
        switch (call.Member)
        {
            case "OpenSession":
                {
                    var algorithm = reader.ReadString();
                    var input = reader.ReadVariant();
                    lock (Algorithms) Algorithms.Add(algorithm);
                    if (algorithm != SecretSessionKey.Algorithm) throw new DBusException(DBusErrors.NotSupported, "Algorithm not supported.");
                    var key = SecretSessionKey.Create();
                    key.Agree(input.AsBytes());
                    string path;
                    lock (_lock)
                    {
                        path = $"{Root}/session/s{++_next}";
                        _sessions[path] = key;
                    }
                    var reply = call.CreateReply("vo");
                    reply.WriteVariant(DBusValue.Bytes(key.PublicKey));
                    reply.WriteObjectPath(path);
                    call.Reply(reply);
                    return true;
                }
            case "SearchItems":
                {
                    var wanted = ReadAttributes(reader.ReadValue("a{ss}"));
                    var unlocked = new List<string>();
                    var locked = new List<string>();
                    lock (_lock)
                    {
                        foreach (var collection in _collections.Values)
                        {
                            foreach (var item in collection.Items.Values)
                            {
                                if (!wanted.All(w => item.Attributes.TryGetValue(w.Key, out var v) && v == w.Value)) continue;
                                (collection.Locked ? locked : unlocked).Add(item.Path);
                            }
                        }
                    }
                    var reply = call.CreateReply("aoao");
                    WritePaths(reply, unlocked);
                    WritePaths(reply, locked);
                    call.Reply(reply);
                    return true;
                }
            case "Unlock":
                {
                    var objects = reader.ReadValue("ao");
                    var already = new List<string>();
                    var toUnlock = new List<string>();
                    lock (_lock)
                    {
                        for (var i = 0; i < objects.Count; i++)
                        {
                            var path = objects[i].AsString();
                            var collection = _collections.Values.FirstOrDefault(c => c.Path == path || c.Items.ContainsKey(path));
                            if (collection is null) continue;
                            (collection.Locked ? toUnlock : already).Add(path);
                        }
                    }
                    var prompt = SecretService.NoObject;
                    if (toUnlock.Count > 0)
                    {
                        prompt = AddPrompt(accept =>
                        {
                            if (!accept) return DBusValue.Array("o");
                            lock (_lock)
                            {
                                foreach (var path in toUnlock) _collections.Values.First(c => c.Path == path || c.Items.ContainsKey(path)).Locked = false;
                            }
                            return DBusValue.Array("o", [.. toUnlock.Select(DBusValue.ObjectPath)]);
                        });
                    }
                    var reply = call.CreateReply("aoo");
                    WritePaths(reply, already);
                    reply.WriteObjectPath(prompt);
                    call.Reply(reply);
                    return true;
                }
            case "ReadAlias":
                {
                    var name = reader.ReadString();
                    string path;
                    lock (_lock) path = _aliases.TryGetValue(name, out var found) ? found : SecretService.NoObject;
                    var reply = call.CreateReply("o");
                    reply.WriteObjectPath(path);
                    call.Reply(reply);
                    return true;
                }
            case "CreateCollection":
                {
                    var properties = reader.ReadValue("a{sv}");
                    var alias = reader.ReadString();
                    var label = properties.TryGetValue(SecretService.CollectionLabelProperty, out var l) ? l.AsVariant().AsString() : "";
                    // As gnome-keyring does, making a collection asks for its password.
                    var prompt = AddPrompt(accept =>
                    {
                        if (!accept) return DBusValue.ObjectPath(SecretService.NoObject);
                        var path = AddCollection(label.Length > 0 ? label.ToLowerInvariant() : "c" + Interlocked.Increment(ref _next), locked: false);
                        lock (_lock)
                        {
                            if (alias.Length > 0) _aliases[alias] = path;
                        }
                        return DBusValue.ObjectPath(path);
                    });
                    var reply = call.CreateReply("oo");
                    reply.WriteObjectPath(SecretService.NoObject);
                    reply.WriteObjectPath(prompt);
                    call.Reply(reply);
                    return true;
                }
            default:
                return false;
        }
    }

    private bool HandleCollection(DBusMethodCall call)
    {
        lock (Calls) Calls.Add("Collection." + call.Member);
        if (call.Member != "CreateItem") return false;
        var reader = call.GetReader();
        var properties = reader.ReadValue("a{sv}");
        var secret = reader.ReadValue("(oayays)");
        var replace = reader.ReadBoolean();
        string path;
        lock (_lock)
        {
            var collection = _collections[call.Path];
            if (collection.Locked) throw new DBusException(SecretService.IsLockedError, "The collection is locked.");
            var key = Session(secret[0].AsString());
            var value = key.Decrypt(secret[1].AsBytes(), secret[2].AsBytes());
            var attributes = properties.TryGetValue(SecretService.ItemAttributesProperty, out var a) ? ReadAttributes(a.AsVariant()) : [];
            var label = properties.TryGetValue(SecretService.ItemLabelProperty, out var l) ? l.AsVariant().AsString() : "";
            var existing = replace ? collection.Items.Values.FirstOrDefault(i => i.Attributes.Count == attributes.Count && attributes.All(w => i.Attributes.TryGetValue(w.Key, out var v) && v == w.Value)) : null;
            path = existing?.Path ?? $"{call.Path}/{++_next}";
            collection.Items[path] = new Item(path, label, attributes, value, secret[3].AsString());
        }
        var reply = call.CreateReply("oo");
        reply.WriteObjectPath(path);
        reply.WriteObjectPath(SecretService.NoObject);
        call.Reply(reply);
        return true;
    }

    private bool HandleItem(DBusMethodCall call)
    {
        lock (Calls) Calls.Add("Item." + call.Member);
        switch (call.Member)
        {
            case "GetSecret":
                {
                    var session = call.GetReader().ReadObjectPath();
                    byte[] iv, encrypted;
                    string contentType;
                    lock (_lock)
                    {
                        var collection = _collections.Values.First(c => c.Items.ContainsKey(call.Path));
                        if (collection.Locked) throw new DBusException(SecretService.IsLockedError, "The item is locked.");
                        var item = collection.Items[call.Path];
                        (iv, encrypted) = Session(session).Encrypt(item.Secret);
                        contentType = item.ContentType;
                    }
                    var reply = call.CreateReply("(oayays)");
                    reply.BeginStruct();
                    reply.WriteObjectPath(session);
                    reply.WriteBytes(iv);
                    reply.WriteBytes(encrypted);
                    reply.WriteString(contentType);
                    reply.EndStruct();
                    call.Reply(reply);
                    return true;
                }
            case "Delete":
                {
                    lock (_lock)
                    {
                        var collection = _collections.Values.First(c => c.Items.ContainsKey(call.Path));
                        if (collection.Locked) throw new DBusException(SecretService.IsLockedError, "The item is locked.");
                        collection.Items.Remove(call.Path);
                    }
                    var reply = call.CreateReply("o");
                    reply.WriteObjectPath(SecretService.NoObject);
                    call.Reply(reply);
                    return true;
                }
            default:
                return false;
        }
    }

    private bool HandlePrompt(DBusMethodCall call)
    {
        lock (Calls) Calls.Add("Prompt." + call.Member);
        switch (call.Member)
        {
            case "Prompt":
                var window = call.GetReader().ReadString();
                lock (PromptWindows) PromptWindows.Add(window);
                call.ReplyEmpty();
                if (PromptAnswer is { } accept) AnswerPrompt(call.Path, accept);
                else lock (_lock) PendingPrompts.Add(call.Path);
                return true;
            case "Dismiss":
                call.ReplyEmpty();
                AnswerPrompt(call.Path, accept: false);
                return true;
            default:
                return false;
        }
    }

    private bool HandleSession(DBusMethodCall call)
    {
        lock (Calls) Calls.Add("Session." + call.Member);
        if (call.Member != "Close") return false;
        lock (_lock)
        {
            if (_sessions.Remove(call.Path, out var key)) key?.Dispose();
        }
        call.ReplyEmpty();
        return true;
    }

    /// <summary>The sessions open now.</summary>
    public int OpenSessions
    {
        get
        {
            lock (_lock) return _sessions.Count;
        }
    }

    private static Dictionary<string, string> ReadAttributes(DBusValue value)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < value.Count; i++) attributes[value[i][0].AsString()] = value[i][1].AsString();
        return attributes;
    }

    private static void WritePaths(DBusMessageWriter writer, List<string> paths)
    {
        writer.BeginArray();
        foreach (var path in paths) writer.WriteObjectPath(path);
        writer.EndArray();
    }

    private sealed class Collection(string path)
    {
        public string Path { get; } = path;

        public bool Locked { get; set; }

        public Dictionary<string, Item> Items { get; } = [];
    }

    private sealed record Item(string Path, string Label, Dictionary<string, string> Attributes, byte[] Secret, string ContentType);

    /// <summary>The service's objects: the service itself, its collections and their items, sessions and prompts.</summary>
    private sealed class Objects(FakeSecretService service) : DBusObject
    {
        private readonly DBusInterface _service = new TestInterface(new DBusInterfaceInfo(SecretService.ServiceInterface), service.HandleService);
        private readonly DBusInterface _collection = new TestInterface(new DBusInterfaceInfo(SecretService.CollectionInterface), service.HandleCollection);
        private readonly DBusInterface _item = new TestInterface(new DBusInterfaceInfo(SecretService.ItemInterface), service.HandleItem);
        private readonly DBusInterface _prompt = new TestInterface(new DBusInterfaceInfo(SecretService.PromptInterface), service.HandlePrompt);
        private readonly DBusInterface _session = new TestInterface(new DBusInterfaceInfo(SecretService.SessionInterface), service.HandleSession);

        public override IReadOnlyList<DBusInterface>? GetInterfaces(string path)
        {
            if (path == Root) return [_service];
            lock (service._lock)
            {
                if (service._collections.ContainsKey(path)) return [_collection];
                if (service._collections.Values.Any(c => c.Items.ContainsKey(path))) return [_item];
                if (service._prompts.ContainsKey(path)) return [_prompt];
                if (service._sessions.ContainsKey(path)) return [_session];
            }
            return null;
        }
    }
}
