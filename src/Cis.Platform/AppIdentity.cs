namespace Cis.Platform;

/// <summary>
/// The app as the system knows it: what a crash report (and anything else telling of the app outside it) names it by.
/// </summary>
/// <param name="Name">The app's name as the system shows it (on macOS, its bundle's, or its process's run outside one).</param>
/// <param name="Version">The app's version (on macOS, the bundle's short version and build: <c>1.2.0 (42)</c>); null where it has none.</param>
/// <param name="Identifier">The app's identifier (on macOS, its bundle identifier; on Windows, its app user model id, from the same <c>CisBundleIdentifier</c>); null where it has none.</param>
public sealed record AppIdentity(string Name, string? Version, string? Identifier);
