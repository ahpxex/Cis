namespace Cis.Interop.Linux;

/// <summary>
/// A D-Bus call or connection failed: the peer answered with an error, or the connection couldn't be made, was lost or
/// was closed. <see cref="ErrorName"/> is the error's D-Bus name: the peer's, or one of the standard names in
/// <see cref="DBusErrors"/> for failures found here.
/// </summary>
internal sealed class DBusException : Exception
{
    public DBusException(string errorName, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorName = errorName;
    }

    /// <summary>The error's name, such as <c>org.freedesktop.DBus.Error.ServiceUnknown</c>.</summary>
    public string ErrorName { get; }

    /// <summary>The text the error came with (the error reply's first argument, when it is a string).</summary>
    public string ErrorMessage => base.Message;

    public override string Message => $"{ErrorName}: {base.Message}";

    /// <summary>
    /// Whether the error says that what was called isn't there (no owner of the name, no such object, interface or
    /// method) rather than that the call failed: a service the desktop doesn't run, or one too old to have it.
    /// </summary>
    public bool IsAbsence => ErrorName is DBusErrors.ServiceUnknown or DBusErrors.NameHasNoOwner or DBusErrors.UnknownObject
        or DBusErrors.UnknownInterface or DBusErrors.UnknownMethod;
}

/// <summary>
/// Bytes read from a connection, or a message's contents, don't follow the D-Bus wire format or don't have the types
/// the reader expected. Every check of untrusted input fails with this exception and no other.
/// </summary>
internal sealed class InvalidDBusMessageException(string message) : Exception(message);

/// <summary>The standard error names (those of the reference implementation, which other peers send too).</summary>
internal static class DBusErrors
{
    public const string Failed = "org.freedesktop.DBus.Error.Failed";
    public const string NoMemory = "org.freedesktop.DBus.Error.NoMemory";
    public const string ServiceUnknown = "org.freedesktop.DBus.Error.ServiceUnknown";
    public const string NameHasNoOwner = "org.freedesktop.DBus.Error.NameHasNoOwner";
    public const string NoReply = "org.freedesktop.DBus.Error.NoReply";
    public const string BadAddress = "org.freedesktop.DBus.Error.BadAddress";
    public const string NotSupported = "org.freedesktop.DBus.Error.NotSupported";
    public const string LimitsExceeded = "org.freedesktop.DBus.Error.LimitsExceeded";
    public const string AccessDenied = "org.freedesktop.DBus.Error.AccessDenied";
    public const string AuthFailed = "org.freedesktop.DBus.Error.AuthFailed";
    public const string NoServer = "org.freedesktop.DBus.Error.NoServer";
    public const string Timeout = "org.freedesktop.DBus.Error.Timeout";
    public const string Disconnected = "org.freedesktop.DBus.Error.Disconnected";
    public const string InvalidArgs = "org.freedesktop.DBus.Error.InvalidArgs";
    public const string InvalidSignature = "org.freedesktop.DBus.Error.InvalidSignature";
    public const string UnknownMethod = "org.freedesktop.DBus.Error.UnknownMethod";
    public const string UnknownObject = "org.freedesktop.DBus.Error.UnknownObject";
    public const string UnknownInterface = "org.freedesktop.DBus.Error.UnknownInterface";
    public const string UnknownProperty = "org.freedesktop.DBus.Error.UnknownProperty";
    public const string PropertyReadOnly = "org.freedesktop.DBus.Error.PropertyReadOnly";
    public const string MatchRuleInvalid = "org.freedesktop.DBus.Error.MatchRuleInvalid";
}
