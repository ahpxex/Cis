namespace Cis.Interop.Linux;

/// <summary>The user dismissed a Secret Service prompt (unlocking a collection, making one, deleting an item).</summary>
internal sealed class SecretPromptDismissedException(string message) : Exception(message);

/// <summary>
/// A client of the freedesktop Secret Service (<c>org.freedesktop.secrets</c>: gnome-keyring, KWallet, KeePassXC):
/// items found by their attributes, read, stored and deleted over an encrypted session
/// (<see cref="SecretSessionKey"/>), with the service's prompts (to unlock a locked collection, to make the default
/// collection) shown and waited for.
/// </summary>
/// <remarks>
/// <para>
/// One session is opened with the service and used for every call; it closes as the client is disposed (or the
/// connection closes). The service may prompt the user for any call: each call waits for the prompt's answer, and one
/// the user dismissed fails with <see cref="SecretPromptDismissedException"/>. Other failures are the service's
/// <see cref="DBusException"/>s.
/// </para>
/// <para>
/// Items are stored in the collection the <c>default</c> alias names (the login keyring), made when there is none, as
/// libsecret stores them; they're found in every collection.
/// </para>
/// </remarks>
internal sealed class SecretService : IDisposable
{
    public const string ServiceName = "org.freedesktop.secrets";
    public const string ServicePath = "/org/freedesktop/secrets";
    public const string ServiceInterface = "org.freedesktop.Secret.Service";
    public const string CollectionInterface = "org.freedesktop.Secret.Collection";
    public const string ItemInterface = "org.freedesktop.Secret.Item";
    public const string PromptInterface = "org.freedesktop.Secret.Prompt";
    public const string SessionInterface = "org.freedesktop.Secret.Session";

    public const string ItemLabelProperty = "org.freedesktop.Secret.Item.Label";
    public const string ItemAttributesProperty = "org.freedesktop.Secret.Item.Attributes";
    public const string CollectionLabelProperty = "org.freedesktop.Secret.Collection.Label";

    public const string IsLockedError = "org.freedesktop.Secret.Error.IsLocked";
    public const string NoSessionError = "org.freedesktop.Secret.Error.NoSession";
    public const string NoSuchObjectError = "org.freedesktop.Secret.Error.NoSuchObject";

    /// <summary>The path the service answers for "no object": no prompt needed, no collection of the alias.</summary>
    public const string NoObject = "/";

    private readonly DBusConnection _connection;
    private readonly SecretSessionKey _key;

    private SecretService(DBusConnection connection, SecretSessionKey key, string session)
    {
        _connection = connection;
        _key = key;
        SessionPath = session;
    }

    /// <summary>The session's object.</summary>
    public string SessionPath { get; }

    /// <summary>
    /// Opens an encrypted session with the service on <paramref name="connection"/>. Fails with
    /// <see cref="DBusException"/>: the service's absence (<see cref="DBusErrors.ServiceUnknown"/>), or
    /// <see cref="DBusErrors.NotSupported"/> from a service that doesn't encrypt (secrets aren't sent in the clear).
    /// </summary>
    public static async Task<SecretService> OpenAsync(DBusConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var key = SecretSessionKey.Create();
        try
        {
            var call = DBusMessageWriter.MethodCall(ServiceName, ServicePath, ServiceInterface, "OpenSession", "sv");
            call.WriteString(SecretSessionKey.Algorithm);
            call.WriteVariant(DBusValue.Bytes(key.PublicKey));
            var (output, session) = await connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("vo");
                var reader = reply.GetReader();
                var value = reader.ReadVariant();
                return (value, reader.ReadObjectPath());
            }, cancellationToken).ConfigureAwait(false);
            if (output.IsDefault || output.Signature != "ay")
                throw new DBusException(DBusErrors.InvalidArgs, "The secret service answered the session's key exchange with something other than its public key.");
            key.Agree(output.AsBytes());
            return new SecretService(connection, key, session);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The secret of the first item whose attributes include <paramref name="attributes"/>, decrypted; null when there
    /// is none. A locked item is unlocked first (which may prompt).
    /// </summary>
    /// <param name="windowId">The window a prompt is shown for (<c>wayland:&lt;handle&gt;</c>), or empty.</param>
    public async Task<byte[]?> GetAsync(IReadOnlyDictionary<string, string> attributes, string windowId, CancellationToken cancellationToken = default)
    {
        var (unlocked, locked) = await SearchAsync(attributes, cancellationToken).ConfigureAwait(false);
        string item;
        if (unlocked.Count > 0)
        {
            item = unlocked[0];
        }
        else if (locked.Count > 0)
        {
            var opened = await UnlockAsync([locked[0]], windowId, cancellationToken).ConfigureAwait(false);
            if (opened.Count == 0) throw new SecretPromptDismissedException("The keyring holding the secret stayed locked.");
            item = opened[0];
        }
        else
        {
            return null;
        }
        var call = DBusMessageWriter.MethodCall(ServiceName, item, ItemInterface, "GetSecret", "o");
        call.WriteObjectPath(SessionPath);
        var (iv, value) = await _connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("(oayays)");
            var reader = reply.GetReader();
            reader.BeginStruct();
            _ = reader.ReadObjectPath();
            var parameters = reader.ReadBytes().ToArray();
            var encrypted = reader.ReadBytes().ToArray();
            _ = reader.ReadString();
            return (parameters, encrypted);
        }, cancellationToken).ConfigureAwait(false);
        return _key.Decrypt(iv, value);
    }

    /// <summary>
    /// Stores <paramref name="secret"/> as an item of the default collection with <paramref name="attributes"/> and
    /// <paramref name="label"/>, in place of one there with the same attributes; items with them in other collections
    /// are deleted, so that one secret answers for them. The collection is made, or unlocked, first if it must be
    /// (which may prompt).
    /// </summary>
    public async Task StoreAsync(IReadOnlyDictionary<string, string> attributes, string label, ReadOnlyMemory<byte> secret, string contentType, string windowId, CancellationToken cancellationToken = default)
    {
        var collection = await DefaultCollectionAsync(windowId, cancellationToken).ConfigureAwait(false);
        var opened = await UnlockAsync([collection], windowId, cancellationToken).ConfigureAwait(false);
        if (opened.Count == 0) throw new SecretPromptDismissedException("The keyring to keep the secret in stayed locked.");

        var (iv, encrypted) = _key.Encrypt(secret.Span);
        var call = DBusMessageWriter.MethodCall(ServiceName, collection, CollectionInterface, "CreateItem", "a{sv}(oayays)b");
        try
        {
            call.BeginArray();
            call.BeginDictEntry();
            call.WriteString(ItemLabelProperty);
            call.WriteVariant(DBusValue.String(label));
            call.EndDictEntry();
            call.BeginDictEntry();
            call.WriteString(ItemAttributesProperty);
            call.WriteVariant(AttributesValue(attributes));
            call.EndDictEntry();
            call.EndArray();
            call.BeginStruct();
            call.WriteObjectPath(SessionPath);
            call.WriteBytes(iv);
            call.WriteBytes(encrypted);
            call.WriteString(contentType);
            call.EndStruct();
            call.WriteBoolean(true);
        }
        catch
        {
            call.Dispose();
            throw;
        }
        var (item, prompt) = await _connection.CallAsync(call, ReadPathAndPrompt, cancellationToken).ConfigureAwait(false);
        if (prompt != NoObject)
        {
            var (dismissed, result) = await PromptAsync(prompt, windowId, cancellationToken).ConfigureAwait(false);
            if (dismissed) throw new SecretPromptDismissedException("The secret wasn't stored: the prompt was dismissed.");
            item = result.Type == DBusType.ObjectPath ? result.AsString() : item;
        }

        // The same attributes in another collection would answer a later search first, with an older secret.
        var (unlocked, locked) = await SearchAsync(attributes, cancellationToken).ConfigureAwait(false);
        foreach (var other in unlocked.Concat(locked))
        {
            if (other != item && !other.StartsWith(collection + "/", StringComparison.Ordinal)) await DeleteAsync(other, windowId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes every item whose attributes include <paramref name="attributes"/>: whether there was one. Locked ones are unlocked first (which may prompt).</summary>
    public async Task<bool> RemoveAsync(IReadOnlyDictionary<string, string> attributes, string windowId, CancellationToken cancellationToken = default)
    {
        var (unlocked, locked) = await SearchAsync(attributes, cancellationToken).ConfigureAwait(false);
        if (locked.Count > 0)
        {
            var opened = await UnlockAsync(locked, windowId, cancellationToken).ConfigureAwait(false);
            if (opened.Count < locked.Count) throw new SecretPromptDismissedException("The keyring holding the secret stayed locked.");
        }
        var items = unlocked.Concat(locked).ToList();
        foreach (var item in items) await DeleteAsync(item, windowId, cancellationToken).ConfigureAwait(false);
        return items.Count > 0;
    }

    /// <summary>The items whose attributes include <paramref name="attributes"/>: those unlocked, and those locked.</summary>
    public Task<(IReadOnlyList<string> Unlocked, IReadOnlyList<string> Locked)> SearchAsync(IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken = default)
    {
        var call = DBusMessageWriter.MethodCall(ServiceName, ServicePath, ServiceInterface, "SearchItems", "a{ss}");
        WriteAttributes(call, attributes);
        return _connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("aoao");
            var reader = reply.GetReader();
            return ((IReadOnlyList<string>)ReadPaths(ref reader), (IReadOnlyList<string>)ReadPaths(ref reader));
        }, cancellationToken);
    }

    /// <summary>
    /// Unlocks <paramref name="objects"/> (items or collections), prompting if the service must: those unlocked, which
    /// leaves out what stayed locked; empty when the prompt was dismissed.
    /// </summary>
    public async Task<IReadOnlyList<string>> UnlockAsync(IReadOnlyList<string> objects, string windowId, CancellationToken cancellationToken = default)
    {
        var call = DBusMessageWriter.MethodCall(ServiceName, ServicePath, ServiceInterface, "Unlock", "ao");
        call.BeginArray();
        foreach (var path in objects) call.WriteObjectPath(path);
        call.EndArray();
        var (unlocked, prompt) = await _connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("aoo");
            var reader = reply.GetReader();
            var paths = ReadPaths(ref reader);
            return (paths, reader.ReadObjectPath());
        }, cancellationToken).ConfigureAwait(false);
        if (prompt == NoObject) return unlocked;
        var (dismissed, result) = await PromptAsync(prompt, windowId, cancellationToken).ConfigureAwait(false);
        if (dismissed) return [];
        var all = new List<string>(unlocked);
        if (result.Signature == "ao")
        {
            for (var i = 0; i < result.Count; i++) all.Add(result[i].AsString());
        }
        return all;
    }

    /// <summary>
    /// Shows the prompt at <paramref name="prompt"/> and waits for the user's answer: whether they dismissed it, and
    /// its result. The subscription to its <c>Completed</c> is made before it is shown, so an answer can't be missed.
    /// </summary>
    public async Task<(bool Dismissed, DBusValue Result)> PromptAsync(string prompt, string windowId, CancellationToken cancellationToken = default)
    {
        var completed = new TaskCompletionSource<(bool, DBusValue)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rule = new DBusMatchRule { Sender = ServiceName, Path = prompt, Interface = PromptInterface, Member = "Completed" };
        using var subscription = await _connection.AddMatchAsync(rule, signal =>
        {
            if (!signal.HasSignature("bv")) return;
            var reader = signal.GetReader();
            var dismissed = reader.ReadBoolean();
            completed.TrySetResult((dismissed, reader.ReadVariant()));
        }, cancellationToken).ConfigureAwait(false);
        void OnDisconnected(DBusException why) => completed.TrySetException(why);
        _connection.Disconnected += OnDisconnected;
        try
        {
            var call = DBusMessageWriter.MethodCall(ServiceName, prompt, PromptInterface, "Prompt", "s");
            call.WriteString(windowId);
            await _connection.CallAsync(call, cancellationToken).ConfigureAwait(false);
            using var cancel = cancellationToken.Register(() =>
            {
                // The service takes its prompt away; the call fails as cancelled either way.
                _connection.TrySend(DBusMessageWriter.MethodCall(ServiceName, prompt, PromptInterface, "Dismiss"));
                completed.TrySetCanceled(cancellationToken);
            });
            if (!_connection.IsConnected) completed.TrySetException(new DBusException(DBusErrors.Disconnected, "The connection to the secret service closed."));
            return await completed.Task.ConfigureAwait(false);
        }
        finally
        {
            _connection.Disconnected -= OnDisconnected;
        }
    }

    /// <summary>The collection the <c>default</c> alias names, made (with that alias) when there is none, which may prompt.</summary>
    public async Task<string> DefaultCollectionAsync(string windowId, CancellationToken cancellationToken = default)
    {
        var read = DBusMessageWriter.MethodCall(ServiceName, ServicePath, ServiceInterface, "ReadAlias", "s");
        read.WriteString("default");
        var collection = await _connection.CallAsync(read, static reply =>
        {
            reply.ExpectSignature("o");
            return reply.GetReader().ReadObjectPath();
        }, cancellationToken).ConfigureAwait(false);
        if (collection != NoObject) return collection;

        var create = DBusMessageWriter.MethodCall(ServiceName, ServicePath, ServiceInterface, "CreateCollection", "a{sv}s");
        create.BeginArray();
        create.BeginDictEntry();
        create.WriteString(CollectionLabelProperty);
        create.WriteVariant(DBusValue.String("Login"));
        create.EndDictEntry();
        create.EndArray();
        create.WriteString("default");
        var (made, prompt) = await _connection.CallAsync(create, ReadPathAndPrompt, cancellationToken).ConfigureAwait(false);
        if (prompt == NoObject) return made;
        var (dismissed, result) = await PromptAsync(prompt, windowId, cancellationToken).ConfigureAwait(false);
        if (dismissed || result.Type != DBusType.ObjectPath || result.AsString() == NoObject)
            throw new SecretPromptDismissedException("There is no keyring to keep the secret in: making one was dismissed.");
        return result.AsString();
    }

    /// <summary>Closes the session (the service forgets its key); the connection stays open.</summary>
    public void Dispose()
    {
        _connection.TrySend(DBusMessageWriter.MethodCall(ServiceName, SessionPath, SessionInterface, "Close"));
        _key.Dispose();
    }

    /// <summary><paramref name="attributes"/> as an <c>a{ss}</c>.</summary>
    public static DBusValue AttributesValue(IReadOnlyDictionary<string, string> attributes)
    {
        var entries = new DBusValue[attributes.Count];
        var i = 0;
        foreach (var (name, value) in attributes.OrderBy(a => a.Key, StringComparer.Ordinal)) entries[i++] = DBusValue.DictEntry(DBusValue.String(name), DBusValue.String(value));
        return DBusValue.Array("{ss}", entries);
    }

    private async Task DeleteAsync(string item, string windowId, CancellationToken cancellationToken)
    {
        var call = DBusMessageWriter.MethodCall(ServiceName, item, ItemInterface, "Delete");
        string prompt;
        try
        {
            prompt = await _connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("o");
                return reply.GetReader().ReadObjectPath();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (exception.ErrorName is NoSuchObjectError or DBusErrors.UnknownObject or DBusErrors.UnknownMethod)
        {
            // Gone already (another client deleted it meanwhile).
            return;
        }
        if (prompt == NoObject) return;
        var (dismissed, _) = await PromptAsync(prompt, windowId, cancellationToken).ConfigureAwait(false);
        if (dismissed) throw new SecretPromptDismissedException("The secret wasn't removed: the prompt was dismissed.");
    }

    private static (string Path, string Prompt) ReadPathAndPrompt(DBusMessage reply)
    {
        reply.ExpectSignature("oo");
        var reader = reply.GetReader();
        var path = reader.ReadObjectPath();
        return (path, reader.ReadObjectPath());
    }

    private static List<string> ReadPaths(ref DBusMessageReader reader)
    {
        var paths = new List<string>();
        var end = reader.BeginArray(DBusType.ObjectPath);
        while (reader.HasNext(end)) paths.Add(reader.ReadObjectPath());
        return paths;
    }

    private static void WriteAttributes(DBusMessageWriter call, IReadOnlyDictionary<string, string> attributes)
    {
        call.BeginArray();
        foreach (var (name, value) in attributes.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            call.BeginDictEntry();
            call.WriteString(name);
            call.WriteString(value);
            call.EndDictEntry();
        }
        call.EndArray();
    }
}
