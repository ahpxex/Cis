namespace Cis.Platform;

/// <summary>
/// The system's store of the user's secrets (the keychain on macOS): small texts, such as a password or a token, kept
/// encrypted for the user rather than in the app's own files. Each is found by the service it is for and an account,
/// which the app names.
/// </summary>
/// <remarks>
/// <para>
/// Every call does its work on a thread other than the UI thread, as the system may stop it to ask the user whether the
/// app may use the secret (on macOS, for an app whose signature changed since it saved one); an <c>await</c> on the UI
/// thread carries on there. A call the user refuses, or that the system can't carry out, fails with
/// <see cref="SecretStoreException"/>, which the app catches: it is no bug of the app's.
/// </para>
/// <para>
/// The service and the account are the secret's name, not part of it: the system may show them (macOS's Keychain
/// Access lists the service as the item's name) without asking. Name the service after the app and what the secret is
/// for, so that apps don't share it by chance.
/// </para>
/// </remarks>
public interface ISecretStore
{
    /// <summary>The secret kept for <paramref name="service"/> and <paramref name="account"/>, or null if there is none.</summary>
    /// <exception cref="ArgumentException"><paramref name="service"/> or <paramref name="account"/> is empty.</exception>
    /// <exception cref="SecretStoreException">The user or the system refused (in the task).</exception>
    Task<string?> GetAsync(string service, string account);

    /// <summary>Keeps <paramref name="secret"/> for <paramref name="service"/> and <paramref name="account"/>, in place of any kept before.</summary>
    /// <exception cref="ArgumentException"><paramref name="service"/> or <paramref name="account"/> is empty.</exception>
    /// <exception cref="SecretStoreException">The user or the system refused (in the task).</exception>
    Task SetAsync(string service, string account, string secret);

    /// <summary>Forgets the secret kept for <paramref name="service"/> and <paramref name="account"/>: whether there was one.</summary>
    /// <exception cref="ArgumentException"><paramref name="service"/> or <paramref name="account"/> is empty.</exception>
    /// <exception cref="SecretStoreException">The user or the system refused (in the task).</exception>
    Task<bool> RemoveAsync(string service, string account);
}

/// <summary>
/// The secret store couldn't do what it was asked: the user refused the app the secret or cancelled the system's
/// question, or the system has no store to keep it in or couldn't use it. The message says why, in the system's words.
/// </summary>
public sealed class SecretStoreException : Exception
{
    public SecretStoreException()
    {
    }

    public SecretStoreException(string message) : base(message)
    {
    }

    public SecretStoreException(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <param name="message">Why, in words for the user.</param>
    /// <param name="status">The system's code for it (an <c>OSStatus</c> on macOS).</param>
    public SecretStoreException(string message, int status) : base(message)
    {
        Status = status;
    }

    /// <summary>
    /// The system's code for what went wrong (an <c>OSStatus</c> on macOS), or 0 where it gave none. On macOS one code
    /// (<c>errSecAuthFailed</c>) is both the user refusing the app the secret and a locked keychain the system may not
    /// ask to unlock, so the code doesn't tell whether the user said no.
    /// </summary>
    public int Status { get; }
}
