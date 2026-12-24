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
/// <param name="State">
/// What the app remembers from one run to the next that the user wouldn't miss: where its windows were
/// (<c>window-placements.json</c>, which Cis keeps there), what was open. The data's folder on macOS and Windows,
/// <c>$XDG_STATE_HOME/Name</c> on Linux.
/// </param>
/// <param name="Logs">
/// What the app notes of its running, crash reports among it. <c>~/Library/Logs/Name</c>,
/// <c>%LOCALAPPDATA%\Name\Logs</c>, <c>$XDG_STATE_HOME/Name/logs</c>.
/// </param>
/// <param name="Temporary">
/// What is needed only while the app runs, in a folder of the user's own, which no other user of the computer can write in
/// or make first: the user's temporary folder on macOS and Windows, which the system empties in time;
/// <c>$XDG_CACHE_HOME/Name/Temporary</c> on Linux, whose <c>/tmp</c> is everyone's, and which only the app empties. An app
/// removes its temporary files once it is done with them.
/// </param>
public sealed record AppFolders(string Data, string Cache, string State, string Logs, string Temporary);
