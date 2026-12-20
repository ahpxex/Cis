namespace Cis.Interop.Linux;

/// <summary>What polkit answered a check of an action for a subject (<see cref="Polkit.CheckAuthorizationAsync"/>).</summary>
/// <param name="IsAuthorized">Whether the subject is authorized: implicitly, by a rule, or by authenticating just now.</param>
/// <param name="IsChallenge">
/// Whether it would be authorized once the user authenticated: so answered when the check didn't allow the user to be
/// asked, or did and no authentication agent was there to ask them.
/// </param>
/// <param name="Details">What else polkit said, such as <see cref="Polkit.DismissedDetail"/>.</param>
internal readonly record struct PolkitAuthorization(bool IsAuthorized, bool IsChallenge, IReadOnlyDictionary<string, string> Details)
{
    /// <summary>Whether the user dismissed the authentication agent's dialog.</summary>
    public bool WasDismissed => Details.TryGetValue(Polkit.DismissedDetail, out var dismissed) && dismissed == "true";
}

/// <summary>An action polkit has registered (<see cref="Polkit.EnumerateActionsAsync"/>): its id, texts and annotations.</summary>
internal sealed record PolkitAction(string Id, string Description, string Message, IReadOnlyDictionary<string, string> Annotations);

/// <summary>
/// A client of polkit's authority (<c>org.freedesktop.PolicyKit1</c> on the system bus): checking whether a subject is
/// authorized for an action, which, when the check allows it and the action's policy asks for authentication, has the
/// desktop's authentication agent ask the user; cancelling such a check; and the actions registered, which come from
/// the <c>.policy</c> files installed in polkit's actions folders.
/// </summary>
/// <remarks>
/// A caller that isn't root may check only subjects of its own user, without details (polkitd refuses details from
/// anyone but root and an action's owners, as they could change what the agent's dialog says), so the dialog says
/// the action's own message. Failures are the authority's <see cref="DBusException"/>s: an action that isn't
/// registered is <see cref="FailedError"/>, no polkit at all <see cref="DBusErrors.ServiceUnknown"/>.
/// </remarks>
internal static class Polkit
{
    public const string AuthorityName = "org.freedesktop.PolicyKit1";
    public const string AuthorityPath = "/org/freedesktop/PolicyKit1/Authority";
    public const string AuthorityInterface = "org.freedesktop.PolicyKit1.Authority";

    /// <summary>The error of a check that failed (an action not registered, among others).</summary>
    public const string FailedError = "org.freedesktop.PolicyKit1.Error.Failed";

    /// <summary>The error of a check cancelled (<see cref="CancelCheckAuthorization"/>).</summary>
    public const string CancelledError = "org.freedesktop.PolicyKit1.Error.Cancelled";

    /// <summary>The detail saying the user dismissed the agent's dialog ("true").</summary>
    public const string DismissedDetail = "polkit.dismissed";

    /// <summary><c>CheckAuthorizationFlags.AllowUserInteraction</c>: the agent may ask the user.</summary>
    public const uint AllowUserInteraction = 1;

    /// <summary>
    /// Checks whether the connection named <paramref name="busName"/> (on the system bus: the subject is the process
    /// behind it, and its user) is authorized for <paramref name="actionId"/>, the authentication agent asking the user
    /// when <paramref name="allowUserInteraction"/> and the action wants it; the answer comes once the user answered.
    /// <paramref name="cancellationId"/> names the check for <see cref="CancelCheckAuthorization"/> (empty for
    /// none).
    /// </summary>
    public static Task<PolkitAuthorization> CheckAuthorizationAsync(DBusConnection systemBus, string busName, string actionId, bool allowUserInteraction, string cancellationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(systemBus);
        var call = DBusMessageWriter.MethodCall(AuthorityName, AuthorityPath, AuthorityInterface, "CheckAuthorization", "(sa{sv})sa{ss}us");
        call.WriteValue(DBusValue.Struct(DBusValue.String("system-bus-name"), DBusValue.Dictionary(new KeyValuePair<string, DBusValue>("name", DBusValue.String(busName)))));
        call.WriteString(actionId);
        call.WriteValue(DBusValue.Array("{ss}"));
        call.WriteUInt32(allowUserInteraction ? AllowUserInteraction : 0);
        call.WriteString(cancellationId);
        return systemBus.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("(bba{ss})");
            var result = reply.GetReader().ReadValue("(bba{ss})");
            var details = new Dictionary<string, string>(StringComparer.Ordinal);
            var map = result[2];
            for (var i = 0; i < map.Count; i++) details[map[i][0].AsString()] = map[i][1].AsString();
            return new PolkitAuthorization(result[0].AsBoolean(), result[1].AsBoolean(), details);
        }, cancellationToken);
    }

    /// <summary>
    /// Asks the authority to cancel the check named <paramref name="cancellationId"/>, which then fails with
    /// <see cref="CancelledError"/>, its dialog closed; sent without waiting for the answer, so that it can be sent as
    /// the connection is about to close. False where the connection has closed.
    /// </summary>
    public static bool CancelCheckAuthorization(DBusConnection systemBus, string cancellationId)
    {
        ArgumentNullException.ThrowIfNull(systemBus);
        var call = DBusMessageWriter.MethodCall(AuthorityName, AuthorityPath, AuthorityInterface, "CancelCheckAuthorization", "s");
        call.WriteString(cancellationId);
        return systemBus.TrySend(call);
    }

    /// <summary>The actions registered, their texts in polkit's own locale.</summary>
    public static Task<List<PolkitAction>> EnumerateActionsAsync(DBusConnection systemBus, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(systemBus);
        var call = DBusMessageWriter.MethodCall(AuthorityName, AuthorityPath, AuthorityInterface, "EnumerateActions", "s");
        call.WriteString("");
        return systemBus.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("a(ssssssuuua{ss})");
            var actions = reply.GetReader().ReadValue("a(ssssssuuua{ss})");
            var list = new List<PolkitAction>(actions.Count);
            for (var i = 0; i < actions.Count; i++)
            {
                var action = actions[i];
                var annotations = new Dictionary<string, string>(StringComparer.Ordinal);
                var map = action[9];
                for (var j = 0; j < map.Count; j++) annotations[map[j][0].AsString()] = map[j][1].AsString();
                list.Add(new PolkitAction(action[0].AsString(), action[1].AsString(), action[2].AsString(), annotations));
            }
            return list;
        }, cancellationToken);
    }
}

/// <summary>
/// A client of fprintd (<c>net.reactivated.Fprint</c> on the system bus), the freedesktop fingerprint service: the
/// default reader and the fingers the user enrolled on it, which PAM's <c>pam_fprintd</c> verifies.
/// </summary>
/// <remarks>
/// The service is started by the bus as it is first called. Failures are its <see cref="DBusException"/>s: no reader is
/// <see cref="NoSuchDeviceError"/>, no fingers enrolled <see cref="NoEnrolledPrintsError"/>, fprintd not installed
/// <see cref="DBusErrors.ServiceUnknown"/>.
/// </remarks>
internal static class Fprint
{
    public const string ServiceName = "net.reactivated.Fprint";
    public const string ManagerPath = "/net/reactivated/Fprint/Manager";
    public const string ManagerInterface = "net.reactivated.Fprint.Manager";
    public const string DeviceInterface = "net.reactivated.Fprint.Device";

    public const string NoSuchDeviceError = "net.reactivated.Fprint.Error.NoSuchDevice";
    public const string NoEnrolledPrintsError = "net.reactivated.Fprint.Error.NoEnrolledPrints";

    /// <summary>The default reader's object.</summary>
    public static Task<string> GetDefaultDeviceAsync(DBusConnection systemBus, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(systemBus);
        var call = DBusMessageWriter.MethodCall(ServiceName, ManagerPath, ManagerInterface, "GetDefaultDevice");
        return systemBus.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("o");
            return reply.GetReader().ReadObjectPath();
        }, cancellationToken);
    }

    /// <summary>The fingers the calling user enrolled on the reader at <paramref name="device"/> ("right-index-finger").</summary>
    public static Task<string[]> ListEnrolledFingersAsync(DBusConnection systemBus, string device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(systemBus);
        var call = DBusMessageWriter.MethodCall(ServiceName, device, DeviceInterface, "ListEnrolledFingers", "s");
        // No user named: the caller's own.
        call.WriteString("");
        return systemBus.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("as");
            var fingers = reply.GetReader().ReadValue("as");
            var list = new string[fingers.Count];
            for (var i = 0; i < list.Length; i++) list[i] = fingers[i].AsString();
            return list;
        }, cancellationToken);
    }
}
