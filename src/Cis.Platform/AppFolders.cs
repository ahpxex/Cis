namespace Cis.Platform;

/// <summary>
/// Where an app keeps its files for the user, by the platform's conventions (<see cref="IPlatform.Folders"/>). The folders
/// may not exist yet: writing with <c>AtomicFile</c> makes them, or <see cref="Directory.CreateDirectory(string)"/>.
/// </summary>
/// <param name="Data">
/// What the user would miss: their documents' library, their settings. Backed up with the rest of theirs.
/// <c>~/Library/Application Support/Name</c> on macOS, <c>%LOCALAPPDATA%\Name</c> on Windows,
/// <c>$XDG_DATA_HOME/Name</c> on Linux.
/// </param>
/// <param name="Cache">
/// What the app can make or fetch again; the user and the system may empty it at any time.
/// <c>~/Library/Caches/Name</c>, <c>%LOCALAPPDATA%\Name\Cache</c>, <c>$XDG_CACHE_HOME/Name</c>.
/// </param>
/// <param name="Logs">
/// What the app notes of its running, crash reports among it. <c>~/Library/Logs/Name</c>,
/// <c>%LOCALAPPDATA%\Name\Logs</c>, <c>$XDG_STATE_HOME/Name</c>.
/// </param>
/// <param name="Temporary">
/// What is needed only while the app runs; the system empties it in time. Made with the folder's own permissions, which on
/// Linux let other users of the computer read it: what is secret goes elsewhere.
/// </param>
public sealed record AppFolders(string Data, string Cache, string Logs, string Temporary);
