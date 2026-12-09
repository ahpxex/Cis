namespace Cis.Platform;

/// <summary>What the dialog asking the user for files to open offers (<see cref="IPlatformView.OpenFilesAsync"/>).</summary>
public sealed record OpenFileOptions
{
    /// <summary>What the dialog asks for, shown in it (e.g. "Add Books"); empty for the system's default.</summary>
    public string Title { get; init; } = "";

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
