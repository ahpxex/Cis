namespace Cis.Testing;

/// <summary>
/// Full paths for tests that name files which needn't exist. A path written the Unix way, <c>/tmp/Emma.epub</c>, is
/// full on macOS and Linux but not on Windows, where it lacks a drive, so the APIs that take only full paths refuse
/// it there. <see cref="Rooted"/> turns such a path into a full one on the system the test runs on.
/// </summary>
public static class TestPaths
{
    /// <summary>
    /// <paramref name="unixPath"/>, which starts with <c>/</c>, as a full path here: itself on Unix, and on Windows
    /// the same folders on drive C with the system's separator (<c>C:\tmp\Emma.epub</c>).
    /// </summary>
    public static string Rooted(string unixPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(unixPath);
        if (unixPath[0] != '/') throw new ArgumentException($"'{unixPath}' doesn't start at the root.", nameof(unixPath));
        return OperatingSystem.IsWindows() ? "C:" + unixPath.Replace('/', '\\') : unixPath;
    }
}
