namespace Cis.Interop.Linux;

// Signals: subscriptions with match rules, and the owners of the well-known names rules name as senders.
internal sealed partial class DBusConnection
{
    private SignalSubscription[] _subscriptions = [];
    private readonly Dictionary<string, NameOwnerWatch> _owners = [];

    /// <summary>
    /// Subscribes <paramref name="handler"/> to the signals <paramref name="rule"/> matches: adds the rule on the bus,
    /// and completes once the bus has it, from when on every matching signal reaches the handler (on the delivery
    /// context, in order). Disposing the result stops the handler (no call after <see cref="IDisposable.Dispose"/>
    /// returns on the delivery context) and removes the rule.
    /// </summary>
    /// <remarks>
    /// A rule's sender may be a well-known name: the connection then follows the name's owner (signals carry the
    /// owner's unique name) and matches the signals of whoever owns it at the time.
    /// </remarks>
    public async Task<IDisposable> AddMatchAsync(DBusMatchRule rule, DBusSignalHandler handler, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(handler);
        rule.Validate();
        if (!IsBus && rule.Sender is not null) throw new ArgumentException("A peer-to-peer connection has no senders to match.", nameof(rule));
        var watch = IsBus && rule.Sender is not null && !DBusMatchRule.IsLiteralSender(rule.Sender) ? WatchNameOwner(rule.Sender) : null;
        var subscription = new SignalSubscription(this, rule, handler, watch);
        lock (_stateLock) _subscriptions = [.. _subscriptions, subscription];
        try
        {
            if (watch is not null) await watch.Ready.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (IsBus)
            {
                subscription.RuleSent = true;
                // The rule takes effect where the reply is read, in order with the signals that follow it.
                await CallInlineAsync(BusCall("AddMatch", rule.ToString()), _ =>
                {
                    subscription.IsActive = true;
                    return true;
                }, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else
            {
                subscription.IsActive = true;
            }
        }
        catch (DBusException exception) when (exception.ErrorName != DBusErrors.Disconnected)
        {
            // The bus refused the rule: there is nothing to remove.
            subscription.RuleSent = false;
            subscription.Dispose();
            throw;
        }
        catch
        {
            subscription.Dispose();
            throw;
        }
        return subscription;
    }

    private void RemoveSubscription(SignalSubscription subscription)
    {
        lock (_stateLock)
        {
            var index = Array.IndexOf(_subscriptions, subscription);
            if (index < 0) return;
            _subscriptions = [.. _subscriptions.AsSpan(0, index), .. _subscriptions.AsSpan(index + 1)];
        }
        if (subscription.RuleSent && IsConnected) TrySend(BusCall("RemoveMatch", subscription.Rule.ToString()));
        if (subscription.Watch is { } watch) ReleaseNameOwner(watch);
    }

    /// <summary>The subscriptions <paramref name="signal"/> goes to: one, several (an array), or none (null). On the reader thread.</summary>
    private object? MatchSubscriptions(DBusMessage signal)
    {
        object? target = null;
        List<SignalSubscription>? several = null;
        foreach (var subscription in Volatile.Read(ref _subscriptions))
        {
            if (!subscription.IsActive || !subscription.Rule.Matches(signal, subscription.Watch?.Owner)) continue;
            if (target is null)
            {
                target = subscription;
                continue;
            }
            several ??= [(SignalSubscription)target];
            several.Add(subscription);
        }
        return several is null ? target : several.ToArray();
    }

    /// <summary>Follows <c>NameOwnerChanged</c> for the names being watched; on the reader thread, before the signal's subscriptions see it.</summary>
    private void TrackNameOwner(DBusMessage signal)
    {
        if (!IsBus || !Ascii(signal.MemberUtf8, "NameOwnerChanged") || !Ascii(signal.InterfaceUtf8, BusInterface)
            || !Ascii(signal.SenderUtf8, BusName) || !signal.HasSignature("sss"))
        {
            return;
        }
        var reader = signal.GetReader();
        var name = reader.ReadString();
        _ = reader.ReadString();
        var owner = reader.ReadString();
        NameOwnerWatch? watch;
        lock (_stateLock) _owners.TryGetValue(name, out watch);
        watch?.Owner = owner.Length == 0 ? null : owner;
    }

    private NameOwnerWatch WatchNameOwner(string name)
    {
        NameOwnerWatch? watch;
        bool added;
        lock (_stateLock)
        {
            added = !_owners.TryGetValue(name, out watch);
            if (added) _owners[name] = watch = new NameOwnerWatch(name);
            watch!.References++;
        }
        if (added) _ = ResolveNameOwnerAsync(watch);
        return watch;
    }

    /// <summary>
    /// Starts following <paramref name="watch"/>'s name: first the rule for its <c>NameOwnerChanged</c>, then its
    /// current owner. The bus answers in order, so a change it reports before the owner's answer is older than the
    /// answer, which replaces it, and one after it is newer; both are applied on the reader thread as they come.
    /// </summary>
    private async Task ResolveNameOwnerAsync(NameOwnerWatch watch)
    {
        try
        {
            await CallInlineAsync(BusCall("AddMatch", watch.Rule.ToString()), static _ => true).ConfigureAwait(false);
            watch.RuleSent = true;
            var call = DBusMessageWriter.MethodCall(BusName, BusPath, BusInterface, "GetNameOwner", "s");
            call.WriteString(watch.Name);
            await CallInlineAsync(call, reply =>
            {
                if (reply.Type == DBusMessageType.Error)
                {
                    if (reply.ErrorName != DBusErrors.NameHasNoOwner) throw new DBusException(reply.ErrorName!, reply.ErrorMessage ?? "");
                    watch.Owner = null;
                    return true;
                }
                reply.ExpectSignature("s");
                watch.Owner = reply.GetReader().ReadString();
                return true;
            }, readErrors: true).ConfigureAwait(false);
            watch.ReadySource.TrySetResult();
        }
        catch (Exception exception)
        {
            watch.ReadySource.TrySetException(exception);
        }
    }

    private void ReleaseNameOwner(NameOwnerWatch watch)
    {
        lock (_stateLock)
        {
            if (--watch.References > 0) return;
            _owners.Remove(watch.Name);
        }
        if (watch.RuleSent && IsConnected) TrySend(BusCall("RemoveMatch", watch.Rule.ToString()));
    }

    /// <summary>A call to the bus itself with one string argument.</summary>
    private static DBusMessageWriter BusCall(string member, string argument)
    {
        var call = DBusMessageWriter.MethodCall(BusName, BusPath, BusInterface, member, "s");
        call.WriteString(argument);
        return call;
    }

    private static bool Ascii(ReadOnlySpan<byte> bytes, string text) => System.Text.Ascii.Equals(bytes, text);

    /// <summary>A subscription: its rule and handler, and whether the bus has the rule yet.</summary>
    private sealed class SignalSubscription(DBusConnection connection, DBusMatchRule rule, DBusSignalHandler handler, NameOwnerWatch? watch) : IDisposable
    {
        private int _disposed;

        public DBusMatchRule Rule { get; } = rule;

        public NameOwnerWatch? Watch { get; } = watch;

        /// <summary>Whether matching signals go to the handler: from when the bus has confirmed the rule. Set on the reader thread.</summary>
        public bool IsActive
        {
            get => Volatile.Read(ref field);
            set => Volatile.Write(ref field, value);
        }

        /// <summary>Whether <c>AddMatch</c> went to the bus, so disposing sends <c>RemoveMatch</c>.</summary>
        public bool RuleSent { get; set; }

        public void Invoke(DBusMessage signal)
        {
            if (Volatile.Read(ref _disposed) != 0 || connection.IsDisposed) return;
            handler(signal);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            IsActive = false;
            connection.RemoveSubscription(this);
        }
    }

    /// <summary>Who owns a well-known name that rules name as their sender; shared by the subscriptions that name it.</summary>
    private sealed class NameOwnerWatch(string name)
    {
        public string Name { get; } = name;

        public int References { get; set; }

        /// <summary>The owner's unique name, null when nobody owns it; written and read on the reader thread.</summary>
        public string? Owner { get; set; }

        public bool RuleSent { get; set; }

        public TaskCompletionSource ReadySource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Ready => ReadySource.Task;

        public DBusMatchRule Rule { get; } = new DBusMatchRule
        {
            Sender = BusName,
            Path = BusPath,
            Interface = BusInterface,
            Member = "NameOwnerChanged",
            Args = { [0] = name },
        };
    }
}
