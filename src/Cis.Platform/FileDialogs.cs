namespace Cis.Platform;

/// <summary>What the system's file dialogs have in common: what they say, and where they start.</summary>
public abstract record FileDialogOptions
{
    private protected FileDialogOptions()
    {
    }

    /// <summary>What the dialog asks for, shown in it (e.g. "Add Books"); empty for the system's default.</summary>
    public string Title { get; init; } = "";

    /// <summary>
    /// A sentence in the dialog saying more than <see cref="Title"/> can, such as what becomes of the files; empty for
    /// none.
    /// </summary>
    /// <remarks>
    /// On macOS, where the dialog is a sheet without a title, it is shown above the files, in place of the title. On
    /// Windows it stands under the files. The Linux desktops' dialogs have no place for it: it is their title when
    /// <see cref="Title"/> is empty, and isn't shown otherwise, so say nothing here the user must have read.
    /// </remarks>
    public string Message { get; init; } = "";

    /// <summary>
    /// What the button that accepts the choice says (e.g. "Add", "Export"), without an access key; empty for the
    /// system's word for it ("Open", "Save").
    /// </summary>
    public string AcceptLabel { get; init; } = "";

    /// <summary>
    /// The full path of the folder the dialog starts in; null for the system's choice (on macOS, where the user last
    /// was).
    /// </summary>
    public string? StartFolder { get; init; }

    /// <summary>
    /// Whether the dialog shows files and folders the system hides (those whose names start with a dot, or with the
    /// hidden attribute on Windows), whatever the user has file windows show. False leaves it to the system: the user can
    /// still have the dialog show them.
    /// </summary>
    /// <remarks>The Linux desktops' dialogs can't be asked: there it is always the user's to turn on, in the dialog.</remarks>
    public bool ShowsHiddenFiles { get; init; }
}

/// <summary>What the dialog asking the user for files to open offers (<see cref="IPlatformView.OpenFilesAsync"/>).</summary>
public sealed record OpenFileOptions : FileDialogOptions
{
    /// <summary>Whether the user may choose several files at once.</summary>
    public bool AllowMultiple { get; init; }

    /// <summary>
    /// The kinds of file the user may choose; empty for any file. Where the system's dialog can't offer the kinds one
    /// at a time (macOS), it offers every one of them at once.
    /// </summary>
    public IReadOnlyList<FileType> FileTypes { get; init; } = [];
}

/// <summary>A kind of file the user may choose, by the extensions of its names.</summary>
public sealed record FileType
{
    /// <param name="name">What to call the kind where the dialog names it (e.g. "EPUB book").</param>
    /// <param name="extensions">
    /// The extensions of its files' names, without the dot (e.g. "epub"), matched without regard to case.
    /// </param>
    /// <exception cref="ArgumentException">No extension is given, or one is empty, holds a dot or a path separator.</exception>
    public FileType(string name, IReadOnlyList<string> extensions)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(extensions);
        if (extensions.Count == 0) throw new ArgumentException("A file type needs at least one extension.", nameof(extensions));
        foreach (var extension in extensions)
        {
            if (string.IsNullOrEmpty(extension) || extension.AsSpan().IndexOfAny(".\\/") >= 0)
                throw new ArgumentException($"\"{extension}\" isn't an extension: give it without the dot, e.g. \"epub\".", nameof(extensions));
        }
        Name = name;
        Extensions = [.. extensions];
    }

    public string Name { get; }

    public IReadOnlyList<string> Extensions { get; }

    /// <summary>Whether a file called <paramref name="fileName"/> is of this kind, by its extension.</summary>
    public bool Matches(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var extension = System.IO.Path.GetExtension(fileName.AsSpan());
        if (extension.Length < 2) return false;
        foreach (var candidate in Extensions)
        {
            if (extension[1..].Equals(candidate, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

/// <summary>A file the user chose to open.</summary>
/// <remarks>
/// On desktop systems a chosen file is a file on disk, at <see cref="Path"/>. Where the system hands out no path (on
/// Android, a document from another app), <see cref="Path"/> is null and the file is read through
/// <see cref="OpenRead"/>, which works on every platform.
/// </remarks>
public sealed class PickedFile
{
    private readonly Func<Stream>? _open;

    /// <summary>A file on disk.</summary>
    /// <param name="path">Its full path.</param>
    public PickedFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" isn't a full path.", nameof(path));
        Path = path;
        Name = System.IO.Path.GetFileName(path);
    }

    /// <summary>A file with no path, read through <paramref name="openRead"/>.</summary>
    /// <param name="name">Its name, as the user saw it in the dialog.</param>
    /// <param name="openRead">Opens it for reading, from the start, each time it is called; from any thread.</param>
    public PickedFile(string name, Func<Stream> openRead)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(openRead);
        Name = name;
        _open = openRead;
    }

    /// <summary>The file's name, with its extension.</summary>
    public string Name { get; }

    /// <summary>The file's full path, or null where the system gives none (see the remarks).</summary>
    public string? Path { get; }

    /// <summary>
    /// Opens the file for reading, from the start: a new stream each call, which the caller disposes. Callable from any
    /// thread; reading a large file belongs on a thread other than the UI thread.
    /// </summary>
    public Stream OpenRead() => _open is not null
        ? _open() ?? throw new InvalidOperationException($"Opening \"{Name}\" gave no stream.")
        : File.OpenRead(Path!);

    public override string ToString() => Path ?? Name;
}

/// <summary>What the dialog asking the user where to save a file offers (<see cref="IPlatformView.SaveFileAsync"/>).</summary>
public sealed record SaveFileOptions : FileDialogOptions
{
    /// <summary>The name the dialog starts with, which the user may change (e.g. "Reminders.json"); empty for none.</summary>
    public string SuggestedName { get; init; } = "";

    /// <summary>
    /// The kinds of file it may be saved as; empty for any. The system gives the name the first kind's extension when the
    /// user's has none of them.
    /// </summary>
    public IReadOnlyList<FileType> FileTypes { get; init; } = [];
}

/// <summary>What the dialog asking the user for folders offers (<see cref="IPlatformView.OpenFoldersAsync"/>).</summary>
public sealed record OpenFolderOptions : FileDialogOptions
{
    /// <summary>Whether the user may choose several folders at once.</summary>
    public bool AllowMultiple { get; init; }
}

/// <summary>Where the user chose to save a file.</summary>
/// <remarks>
/// On desktop systems it is a path on disk, which the system's dialog checked the user may replace when a file is there
/// already. Where the system hands out no path (on Android, a document another app keeps), <see cref="Path"/> is null and
/// the file is written through <see cref="OpenWrite"/>, which works on every platform.
/// </remarks>
public sealed class SaveDestination
{
    private readonly Func<Stream>? _open;

    /// <summary>A file on disk, which may not exist yet.</summary>
    /// <param name="path">Its full path.</param>
    public SaveDestination(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" isn't a full path.", nameof(path));
        if (System.IO.Path.GetFileName(path).Length == 0) throw new ArgumentException($"\"{path}\" names no file.", nameof(path));
        Path = path;
        Name = System.IO.Path.GetFileName(path);
    }

    /// <summary>A file with no path, written through <paramref name="openWrite"/>.</summary>
    /// <param name="name">Its name, as the user gave it in the dialog.</param>
    /// <param name="openWrite">Opens it for writing, empty, each time it is called; from any thread.</param>
    public SaveDestination(string name, Func<Stream> openWrite)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(openWrite);
        Name = name;
        _open = openWrite;
    }

    /// <summary>The file's name, with its extension.</summary>
    public string Name { get; }

    /// <summary>The file's full path, or null where the system gives none (see the remarks).</summary>
    public string? Path { get; }

    /// <summary>
    /// Opens the file for writing, empty (made if it isn't there, emptied if it is): a new stream each call, which the
    /// caller disposes. Callable from any thread; writing much belongs on a thread other than the UI thread. To leave the
    /// file whole when writing fails part way, write a file next to it and move it over (<see cref="Cis.Storage.AtomicFile"/> does).
    /// </summary>
    public Stream OpenWrite() => _open is not null
        ? _open() ?? throw new InvalidOperationException($"Opening \"{Name}\" gave no stream.")
        : new FileStream(Path!, FileMode.Create, FileAccess.Write, FileShare.None);

    public override string ToString() => Path ?? Name;
}

/// <summary>A folder the user chose.</summary>
public sealed class PickedFolder
{
    /// <summary>A folder on disk.</summary>
    /// <param name="path">Its full path.</param>
    public PickedFolder(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" isn't a full path.", nameof(path));
        Path = System.IO.Path.TrimEndingDirectorySeparator(path);
        Name = System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
    }

    /// <summary>The folder's name (the root's path for a root).</summary>
    public string Name { get; }

    /// <summary>The folder's full path.</summary>
    public string Path { get; }

    public override string ToString() => Path;
}
