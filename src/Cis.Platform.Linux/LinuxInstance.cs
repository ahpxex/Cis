using System.Security.Cryptography;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// One run of an app per id at a time, on the session bus (an app's <c>DesktopOptions.SingleInstance</c> on Linux): the
/// first run owns a bus name made from the id and serves a method there; a later run, finding the name owned, calls the
/// method with its arguments and folder (<see cref="SecondInstance"/>) and the token that lets the first run's window
/// come forward, learns the first run's process, and doesn't run. The way GApplication and KDE's single-instance apps
/// do it.
/// </summary>
/// <remarks>
/// <para>
/// The bus decides who is first: a name has one owner, given to the first to ask, and taken back by the bus as the
/// owner's connection closes, however its process ends; the name is the lock and the channel at once, so no run can
/// hand itself to a run that is going. A run that finds the name owned but the owner gone when it calls asks for the
/// name again; one whose call isn't answered within <see cref="MessageTime"/> has handed over all the same (the owner
/// has the message), as with the socket the other systems use.
/// </para>
/// <para>
/// Only the user's processes are on the session bus, but any of them can call: what comes is read within the limits a
/// run hands over (<see cref="SecondInstance.MaxArguments"/>, <see cref="SecondInstance.MaxBytes"/>, a full path for the
/// folder), and a call that isn't within them is refused without stopping the server.
/// </para>
/// <para>
/// A later run passes on the token its launcher gave it (<c>XDG_ACTIVATION_TOKEN</c>, as GApplication's
/// <c>activation-token</c>): the first run keeps it before it tells the app of the later run, and brings the window the
/// app shows or brings forward for it to the front with it.
/// </para>
/// </remarks>
public sealed class LinuxInstance : IDisposable
{
    /// <summary>The interface the first run serves.</summary>
    public const string InterfaceName = "io.github.ahpxex.Cis.Instance";

    /// <summary>Where the first run serves it.</summary>
    public const string ObjectPath = "/io/github/ahpxex/Cis/Instance";

    /// <summary>How long a later run waits for the first to answer its call.</summary>
    internal static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(5);

    private static readonly DBusInterfaceInfo s_info = new(InterfaceName,
        methods: [new("HandOver", [new("arguments", "as"), new("working_directory", "s"), new("platform_data", "a{sv}")], [new("process", "u")])]);

    private readonly DBusConnection _connection;
    private readonly Lock _gate = new();
    private readonly List<(SecondInstance Instance, string? Token)> _waiting = [];
    private IDisposable? _registration;
    private Action<SecondInstance, string?>? _deliver;
    private bool _disposed;

    private LinuxInstance(DBusConnection connection, string busName)
    {
        _connection = connection;
        BusName = busName;
    }

    /// <summary>The bus name this run owns for its id.</summary>
    public string BusName { get; }

    /// <summary>
    /// The bus name for <paramref name="id"/>: a hash of it, so any id makes a valid name, under the framework's own
    /// prefix (64 bits of it tell apart the ids of one user's apps). In a Flatpak (<paramref name="flatpakId"/>) it is
    /// under the Flatpak's application id: a sandboxed app may own no names but those.
    /// </summary>
    internal static string BusNameOf(string id, string? flatpakId) =>
        (flatpakId ?? "io.github.ahpxex.Cis") + ".Instance.I" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16];

    /// <summary>The bus name for <paramref name="id"/> where the app runs.</summary>
    internal static string BusNameOf(string id) => BusNameOf(id, LinuxSandbox.IsFlatpak ? LinuxSandbox.AppId : null);

    /// <summary>
    /// Makes this run the one for <paramref name="id"/>, or hands <paramref name="arguments"/> and
    /// <paramref name="workingDirectory"/> over to the run that is (<paramref name="handedOver"/>), on the user's session
    /// bus; with no session bus to use, neither (null, not handed over): the app then claims the id some other way.
    /// Called before the run, on any thread; blocks for at most <paramref name="wait"/> (and a call's
    /// <see cref="MessageTime"/>).
    /// </summary>
    /// <returns>This run's hold, serving later runs until disposed; null once handed over, or without a bus.</returns>
    /// <exception cref="ArgumentException">
    /// More arguments, or longer ones, than a run hands over (<see cref="SecondInstance.MaxArguments"/>,
    /// <see cref="SecondInstance.MaxBytes"/>), or a folder that isn't a full path.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The name stays owned by something that doesn't answer as a run of the app would, for all of <paramref name="wait"/>.
    /// </exception>
    public static LinuxInstance? Claim(string id, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan wait, out bool handedOver)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        Check(arguments, workingDirectory);
        handedOver = false;
        if (DBusAddress.SessionBusAddress() is not { } address) return null;
        // The launcher's token is the later run's to pass on, not its children's.
        var token = Environment.GetEnvironmentVariable("XDG_ACTIVATION_TOKEN");
        DBusConnection connection;
        try
        {
            connection = DBusConnection.ConnectAsync(address, new DBusConnectionOptions()).GetAwaiter().GetResult();
        }
        catch (DBusException e)
        {
            Console.Error.WriteLine($"cis: the session bus can't be used to find another run of the app: {e.Message}");
            return null;
        }
        var held = Claim(connection, id, arguments, workingDirectory, string.IsNullOrEmpty(token) ? null : token, wait, out handedOver);
        if (handedOver && token is not null) Environment.SetEnvironmentVariable("XDG_ACTIVATION_TOKEN", null);
        return held;
    }

    /// <summary>As the other overload, on <paramref name="connection"/> (which a hold keeps, and which is closed otherwise), passing on <paramref name="token"/>.</summary>
    internal static LinuxInstance? Claim(DBusConnection connection, string id, IReadOnlyList<string> arguments, string workingDirectory, string? token, TimeSpan wait, out bool handedOver)
    {
        handedOver = false;
        try
        {
            Check(arguments, workingDirectory);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
        var name = BusNameOf(id);
        var instance = new LinuxInstance(connection, name);
        var started = Environment.TickCount64;
        try
        {
            // Served before the name is owned: whoever finds the name finds the method.
            instance._registration = connection.RegisterObject(ObjectPath, DBusObject.Of(new Interface(instance)));
            string? refused = null;
            while (true)
            {
                var reply = connection.RequestNameAsync(name).GetAwaiter().GetResult();
                if (reply is DBusRequestNameReply.PrimaryOwner or DBusRequestNameReply.AlreadyOwner) return instance;
                switch (HandOver(connection, name, arguments, workingDirectory, token, out refused))
                {
                    case HandOverResult.Done:
                        handedOver = true;
                        instance.Dispose();
                        return null;
                    case HandOverResult.Gone:
                        break;
                }
                if (Environment.TickCount64 - started > (long)wait.TotalMilliseconds)
                {
                    throw new InvalidOperationException(refused is null
                        ? $"Another run of the app owns {name} on the session bus but doesn't answer."
                        : $"What owns {name} on the session bus isn't a run of the app: {refused}");
                }
                Thread.Sleep(50);
            }
        }
        catch (DBusException e)
        {
            instance.Dispose();
            Console.Error.WriteLine($"cis: the session bus can't be used to find another run of the app: {e.Message}");
            return null;
        }
        catch
        {
            instance.Dispose();
            throw;
        }
    }

    private enum HandOverResult
    {
        Done,
        Gone,
        Refused,
    }

    private static HandOverResult HandOver(DBusConnection connection, string name, IReadOnlyList<string> arguments, string workingDirectory, string? token, out string? refused)
    {
        refused = null;
        var call = DBusMessageWriter.MethodCall(name, ObjectPath, InterfaceName, "HandOver", "assa{sv}");
        call.BeginArray();
        foreach (var argument in arguments) call.WriteString(argument);
        call.EndArray();
        call.WriteString(workingDirectory);
        call.BeginArray();
        if (token is not null)
        {
            call.BeginDictEntry();
            call.WriteString("activation-token");
            call.WriteVariant(DBusValue.String(token));
            call.EndDictEntry();
        }
        call.EndArray();
        using var timeout = new CancellationTokenSource(MessageTime);
        try
        {
            connection.CallAsync(call, timeout.Token).GetAwaiter().GetResult();
            return HandOverResult.Done;
        }
        catch (OperationCanceledException)
        {
            // Sent: the run that owns the name has it, or is gone; don't hand over twice.
            return HandOverResult.Done;
        }
        catch (DBusException e) when (e.ErrorName is DBusErrors.ServiceUnknown or DBusErrors.NameHasNoOwner or DBusErrors.NoReply)
        {
            // The owner went between the asking and the call: ask for the name again.
            return HandOverResult.Gone;
        }
        catch (DBusException e) when (e.ErrorName != DBusErrors.Disconnected)
        {
            refused = $"{e.ErrorName}: {e.Message}";
            return HandOverResult.Refused;
        }
    }

    /// <summary>
    /// From now, hands each later run to <paramref name="deliver"/> (on the thread that reads the bus: it posts to the
    /// UI thread), those that came before first, in order. While the app runs, the token a later run passed on is kept
    /// on the UI thread before the run is told, and spent after.
    /// </summary>
    public void Deliver(Action<SecondInstance> deliver)
    {
        ArgumentNullException.ThrowIfNull(deliver);
        Deliver((instance, token) =>
        {
            var platform = LinuxPlatform.Current;
            if (platform is null || token is null)
            {
                deliver(instance);
                return;
            }
            platform.Dispatcher.Post(() => platform.KeepActivationToken(token));
            deliver(instance);
            platform.Dispatcher.Post(() =>
            {
                if (!platform.Failed) platform.UseActivationToken();
            });
        });
    }

    /// <summary>As the other overload, with the token each later run passed on (null if none).</summary>
    internal void Deliver(Action<SecondInstance, string?> deliver)
    {
        (SecondInstance, string?)[] waiting;
        lock (_gate)
        {
            _deliver = deliver;
            waiting = [.. _waiting];
            _waiting.Clear();
        }
        foreach (var (instance, token) in waiting) deliver(instance, token);
    }

    /// <summary>Stops serving: the bus takes the name back, for the next run to be the first.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _deliver = null;
        }
        _registration?.Dispose();
        _connection.Dispose();
    }

    private static void Check(IReadOnlyList<string> arguments, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        if (arguments.Count > SecondInstance.MaxArguments)
            throw new ArgumentException($"A run hands over at most {SecondInstance.MaxArguments} arguments, not {arguments.Count}.", nameof(arguments));
        var bytes = Encoding.UTF8.GetByteCount(workingDirectory);
        foreach (var argument in arguments) bytes += Encoding.UTF8.GetByteCount(argument);
        if (bytes > SecondInstance.MaxBytes)
            throw new ArgumentException($"A run hands over at most {SecondInstance.MaxBytes} bytes of arguments and folder, not {bytes}.", nameof(arguments));
        if (!Path.IsPathFullyQualified(workingDirectory)) throw new ArgumentException($"The folder {workingDirectory} isn't a full path.", nameof(workingDirectory));
    }

    private void OnHandOver(DBusMethodCall call)
    {
        if (!call.Message.HasSignature("assa{sv}"))
        {
            call.ReplyError(DBusErrors.InvalidArgs, "HandOver takes the arguments, the folder and the platform's data.");
            return;
        }
        var reader = call.GetReader();
        var arguments = new List<string>();
        var bytes = 0;
        var end = reader.BeginArray(DBusType.String);
        while (reader.HasNext(end))
        {
            var argument = reader.ReadString();
            bytes += Encoding.UTF8.GetByteCount(argument);
            if (arguments.Count == SecondInstance.MaxArguments || bytes > SecondInstance.MaxBytes)
            {
                call.ReplyError(DBusErrors.LimitsExceeded, $"A run hands over at most {SecondInstance.MaxArguments} arguments and {SecondInstance.MaxBytes} bytes.");
                return;
            }
            arguments.Add(argument);
        }
        var folder = reader.ReadString();
        bytes += Encoding.UTF8.GetByteCount(folder);
        if (bytes > SecondInstance.MaxBytes || !Path.IsPathFullyQualified(folder))
        {
            call.ReplyError(DBusErrors.InvalidArgs, "The folder is a full path, within the bytes a run hands over.");
            return;
        }
        var data = reader.ReadValue("a{sv}");
        string? token = null;
        if (data.TryGetValue("activation-token", out var value) && value.AsVariant().WithoutVariants() is { Type: DBusType.String } text && text.AsString().Length > 0)
            token = text.AsString();
        var instance = new SecondInstance(arguments, folder);
        Action<SecondInstance, string?>? deliver;
        lock (_gate)
        {
            deliver = _deliver;
            if (deliver is null && !_disposed) _waiting.Add((instance, token));
        }
        deliver?.Invoke(instance, token);
        var reply = call.CreateReply("u");
        reply.WriteUInt32((uint)Environment.ProcessId);
        call.Reply(reply);
    }

    private sealed class Interface(LinuxInstance owner) : DBusInterface(s_info)
    {
        public override bool HandleCall(DBusMethodCall call)
        {
            if (call.Member != "HandOver") return false;
            owner.OnHandOver(call);
            return true;
        }
    }
}
