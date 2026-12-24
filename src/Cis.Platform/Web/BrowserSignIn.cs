namespace Cis.Platform;

/// <summary>
/// The system's own way for an app to have the user sign in with a web service in their browser, where they may be
/// signed in already and the app never sees what they type: on macOS, a sheet of the default browser's
/// (<c>ASWebAuthenticationSession</c>). Systems without one (Windows, Linux) leave it to the app to open the browser and
/// listen for the answer, which <c>Application.SignInAsync</c> of Cis.UI does.
/// </summary>
public interface IBrowserSignIn
{
    /// <summary>
    /// Opens <paramref name="url"/> for the user to sign in, over <paramref name="view"/>, until the service sends the
    /// browser to a URL of <paramref name="callbackScheme"/>. The system asks the user first whether the app may use the
    /// service to sign in. On the UI thread.
    /// </summary>
    /// <param name="view">The view it shows over; null for the app's active one.</param>
    /// <param name="url">The service's page, <c>https</c> (or <c>http</c>, for a service under test).</param>
    /// <param name="callbackScheme">The scheme of the URL that ends it, without a colon; it needn't be one the app declares.</param>
    /// <param name="isPrivate">Whether the browser starts without the user's cookies, and keeps none.</param>
    /// <returns>The URL it ended at; null when the user cancelled.</returns>
    /// <exception cref="InvalidOperationException">It can't be shown now (in the task).</exception>
    Task<Uri?> SignInAsync(IPlatformView? view, Uri url, string callbackScheme, bool isPrivate, CancellationToken cancellation = default);
}
