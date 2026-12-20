namespace Cis.Platform.Linux;

/// <summary>Where installed programs are: a program named without a folder is looked up in <c>PATH</c>, as the shell and <c>execvp</c> do.</summary>
internal static class LinuxPrograms
{
    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>
    /// The full path of <paramref name="program"/>: as it is when it names a folder (holds a <c>/</c>), else the first
    /// folder of <c>PATH</c> (<c>/usr/bin:/bin</c> when it isn't set, as <c>execvp</c> has it) that holds it; null when
    /// it isn't there or isn't an executable file, as a desktop entry's <c>TryExec</c> asks.
    /// </summary>
    public static string? Find(string program)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (program.Length == 0) return null;
        if (program.Contains('/', StringComparison.Ordinal)) return IsExecutable(program) ? program : null;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.Combine(folder, program);
            if (IsExecutable(path)) return path;
        }
        return null;
    }

    /// <summary>Whether <paramref name="program"/> is an installed program (<see cref="Find"/>).</summary>
    public static bool IsInstalled(string program) => Find(program) is not null;

    private static bool IsExecutable(string path)
    {
        try
        {
            return File.Exists(path) && (File.GetUnixFileMode(path) & AnyExecute) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
