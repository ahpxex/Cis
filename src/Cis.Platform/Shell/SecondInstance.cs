namespace Cis.Platform;

/// <summary>
/// Another run of the app, started while this one runs, as it handed itself over to this one before quitting (see
/// <see cref="IApplication.OnSecondInstance"/>): what it was started with, and where.
/// </summary>
/// <param name="Arguments">Its command-line arguments, as its <c>Main</c> got them (the program's own path not among them).</param>
/// <param name="WorkingDirectory">
/// The folder it was started in, a full path: relative paths among <paramref name="Arguments"/> are relative to it, not
/// to this run's (<see cref="ResolvePath"/>).
/// </param>
public sealed record SecondInstance(IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    /// <summary>The most arguments one run hands over; the channel refuses more.</summary>
    public const int MaxArguments = 4096;

    /// <summary>The most bytes of arguments and working directory (UTF-8) one run hands over; the channel refuses more.</summary>
    public const int MaxBytes = 1 << 20;

    /// <summary><paramref name="path"/>, one of <see cref="Arguments"/>, as a full path: relative to the other run's folder.</summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> isn't a path (empty, or with a character no path has).</exception>
    public string ResolvePath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0')) throw new ArgumentException("A path has no NUL character.", nameof(path));
        return Path.GetFullPath(path, WorkingDirectory);
    }
}
