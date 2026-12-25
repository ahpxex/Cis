using System.Text;
using Cis.Graphics;
using Cis.Storage;
using Cis.Threading;
using Path = System.IO.Path;

namespace Cis.Platform.Linux;

/// <summary>
/// Which apps the desktop opens files and links with (<see cref="IDefaultApps"/>), as the MIME applications
/// specification orders them (<see cref="LinuxMimeApps"/>), and making this app the first by the user's own
/// <c>mimeapps.list</c>, where the desktop's settings and Open With write it too.
/// </summary>
/// <remarks>
/// An app is its desktop entry: this app's is written as it starts (<see cref="LinuxLinks.Register"/>) or installed with
/// it, and only a type it lists can be asked for. A sandboxed app sees neither the others' entries nor the user's list.
/// </remarks>
/// <param name="dispatcher">Where the tasks complete.</param>
/// <param name="dirs">Where the entries, the MIME database and the lists are.</param>
/// <param name="desktopFileId">This app's desktop file id.</param>
/// <param name="runsAsItself">Whether the app runs as its own executable, which its entry's command starts.</param>
/// <param name="isSandboxed">Whether it runs in a sandbox.</param>
/// <param name="declaredType">The MIME type the app declares for a file's name; null for none.</param>
/// <param name="images">Where icons come from.</param>
internal sealed class LinuxDefaultApps(Dispatcher dispatcher, XdgDirectories dirs, string desktopFileId, bool runsAsItself, bool isSandboxed,
    Func<string, string?> declaredType, LinuxFileImages images) : IDefaultApps
{
    private const string Defaults = "Default Applications";
    private const string Removed = "Removed Associations";

    public bool CanFind => !isSandboxed;

    public Task<InstalledApp?> FindForFileAsync(string path)
    {
        IFileImages.Check(path, 1);
        dispatcher.VerifyAccess();
        if (isSandboxed) return Task.FromResult<InstalledApp?>(null);
        return dispatcher.Complete(Task.Run(() =>
        {
            if (Directory.Exists(path)) return AppFor("inode/directory");
            return File.Exists(path) ? AppFor(images.TypeOf(path)) : null;
        }));
    }

    public Task<InstalledApp?> FindAsync(DefaultAppTarget target)
    {
        dispatcher.VerifyAccess();
        if (isSandboxed) return Task.FromResult<InstalledApp?>(null);
        return dispatcher.Complete(Task.Run(() => TypeOf(target) is { } type ? AppFor(type) : null));
    }

    public Task<Bitmap?> GetIconAsync(InstalledApp app, int pixels)
    {
        ArgumentNullException.ThrowIfNull(app);
        IFileImages.Check(app.Path ?? "/", pixels);
        dispatcher.VerifyAccess();
        return app.Path is null ? Task.FromResult<Bitmap?>(null) : images.GetEntryIconAsync(app.Path, pixels);
    }

    public Task<DefaultAppChange> MakeDefaultAsync(DefaultAppTarget target)
    {
        dispatcher.VerifyAccess();
        return dispatcher.Complete(Task.Run(() => MakeDefault(target)));
    }

    private DefaultAppChange MakeDefault(DefaultAppTarget target)
    {
        if (isSandboxed) throw new InvalidOperationException("An app in a sandbox can't make itself the default: the user does, in the desktop's settings.");
        if (!runsAsItself) throw new InvalidOperationException($"The app runs under the dotnet host, so the desktop can't open {target} with it.");
        if (TypeOf(target) is not { } type || LinuxDesktopEntry.FindInstalled(desktopFileId, dirs.DataSearchPath) is not { } path
            || !LinuxDesktopEntry.ReadFile(path).GetValueOrDefault("MimeType", "").Split(';').Contains(type, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The app's desktop entry ({desktopFileId}) doesn't say it opens {target} (CisUrlScheme, CisDocumentType).");
        }
        if (LinuxMimeApps.DefaultFor(type, dirs) == desktopFileId) return DefaultAppChange.Made;
        var list = Path.Combine(dirs.ConfigHome, "mimeapps.list");
        // Where the list is a link to the user's own copy (their dotfiles), the copy changes and the link stays.
        if (File.Exists(list) && File.ResolveLinkTarget(list, returnFinalTarget: true) is { } real) list = real.FullName;
        AtomicFile.Write(list, Encoding.UTF8.GetBytes(WithDefault(File.Exists(list) ? File.ReadAllText(list) : "", type, desktopFileId)));
        // A desktop's own list (gnome-mimeapps.list) counts before the common one: what is opened now is what counts.
        return LinuxMimeApps.DefaultFor(type, dirs) == desktopFileId ? DefaultAppChange.Made : DefaultAppChange.Refused;
    }

    /// <summary>
    /// <paramref name="list"/> (a <c>mimeapps.list</c>'s text) with <paramref name="desktopFileId"/> the first default of
    /// <paramref name="type"/>, those there after it, and no longer removed from it; every other line as it was.
    /// </summary>
    internal static string WithDefault(string list, string type, string desktopFileId)
    {
        var lines = list.Length == 0 ? [] : new List<string>(list.TrimEnd('\n').Split('\n'));
        var group = "";
        var (header, written) = (-1, false);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                group = line[1..^1];
                if (group == Defaults && header < 0) header = i;
                continue;
            }
            var equals = line.IndexOf('=');
            if (equals <= 0 || line[0] == '#' || !line[..equals].Trim().Equals(type, StringComparison.OrdinalIgnoreCase)) continue;
            var others = line[(equals + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(id => id != desktopFileId);
            if (group == Defaults && !written)
            {
                lines[i] = Line(others.Prepend(desktopFileId));
                written = true;
            }
            else if (group == Removed)
            {
                lines[i] = Line(others);
                if (lines[i].EndsWith('=')) lines.RemoveAt(i--);
            }
        }
        if (!written)
        {
            if (header < 0)
            {
                if (lines.Count > 0) lines.Add("");
                lines.Add($"[{Defaults}]");
                header = lines.Count - 1;
            }
            lines.Insert(header + 1, Line([desktopFileId]));
        }
        return string.Join('\n', lines) + "\n";

        string Line(IEnumerable<string> ids) => $"{type}={string.Concat(ids.Select(id => id + ";"))}";
    }

    private string? TypeOf(DefaultAppTarget target) =>
        target.IsScheme ? LinuxMimeApps.SchemeType(target.Name) : declaredType("x." + target.Name) ?? LinuxMimeApps.MimeTypeOf("x." + target.Name, dirs);

    private InstalledApp? AppFor(string type)
    {
        if (LinuxMimeApps.DefaultFor(type, dirs) is not { } id || LinuxDesktopEntry.FindInstalled(id, dirs.DataSearchPath) is not { } path) return null;
        var entry = LinuxDesktopEntry.ReadFile(path);
        return new InstalledApp(LinuxDesktopEntry.NameOf(entry, Environment.GetEnvironmentVariable) ?? Path.GetFileNameWithoutExtension(id), path, id, id == desktopFileId);
    }
}
