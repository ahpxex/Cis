using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Cis.Platform.Linux;

/// <summary>
/// A run of the app the desktop starts to open something the app declares it opens: links of its URL schemes or
/// documents of its types. The desktop opens either by starting the <c>Exec</c> command of the app's desktop entry
/// (<see cref="LinuxDesktopEntry"/>), <c>"app" --cis-open %U</c>, with the links and the files' <c>file:</c> URIs in
/// place of <c>%U</c>: one run for all a launch opens, whose arguments (<see cref="Read"/>) are then the system's, not
/// the app's to read (<c>DesktopApp.AppArguments</c> gives none for it).
/// </summary>
/// <remarks>
/// <para>
/// An app copied onto the machine has no package to install its desktop entry, so it writes one for the user as it
/// starts (<see cref="LinuxLinks.Register"/>), as Windows' runs write their keys and macOS registers a bundle the first
/// time it sees it. Only an app with an executable of its own writes any: run by the <c>dotnet</c> host, a command would
/// run the host, not the app, and a run with <see cref="NoRegistrationVariable"/> set writes nothing. An app run from an
/// AppImage registers the AppImage (<see cref="ThisProgram"/>).
/// </para>
/// <para>
/// Arguments on Linux reach a process as the launcher split them, so unlike Windows' they need no reading from a
/// command line: a link holding a space or a quotation mark is one argument.
/// </para>
/// </remarks>
internal static partial class LinuxSystemRun
{
    /// <summary>The switch the app's desktop entry starts its arguments with; the links and files' URIs follow it, one argument each.</summary>
    public const string OpenSwitch = "--cis-open";

    /// <summary>
    /// The environment variable that, set to 1, keeps the run from writing anything to the user's desktop: no desktop
    /// entry, no MIME types, no recently used files. Tests, CI and an agent's runs (<c>cis-automate launch</c> sets it)
    /// leave the user's system as they found it. The same as Windows'.
    /// </summary>
    public const string NoRegistrationVariable = "CIS_NO_SHELL_REGISTRATION";

    /// <summary>The program the app registers with the desktop (<see cref="ThisProgram"/>), unless <see cref="NoRegistrationVariable"/> says not to; null for none.</summary>
    public static string? RegisteringProgram() =>
        Environment.GetEnvironmentVariable(NoRegistrationVariable) == "1" ? null : ThisProgram();

    /// <summary>
    /// What starts this app again, for commands that outlive this run (a desktop entry's, an autostart entry's): the
    /// AppImage it runs from (<see cref="AppImageOf"/>), whose mounted executable is gone when it ends, else its
    /// executable (<see cref="ThisExecutable"/>); null for the <c>dotnet</c> host.
    /// </summary>
    public static string? ThisProgram() =>
        ThisExecutable() is { } executable ? AppImageOf(executable, Environment.GetEnvironmentVariable) ?? executable : null;

    /// <summary>
    /// The AppImage file <paramref name="executable"/> runs from; null for none. An AppImage's runtime mounts it, runs
    /// the app from there and names the file in <c>APPIMAGE</c> and the mount in <c>APPDIR</c>
    /// (<paramref name="environment"/>): the executable is in that mount, while a program the app starts inherits the
    /// variables but not the place.
    /// </summary>
    public static string? AppImageOf(string executable, Func<string, string?> environment) =>
        environment("APPIMAGE") is { Length: > 0 } image && Path.IsPathFullyQualified(image)
            && environment("APPDIR") is { Length: > 0 } mount && executable.StartsWith(Path.TrimEndingDirectorySeparator(mount) + "/", StringComparison.Ordinal)
            ? image
            : null;

    /// <summary>The executable that runs the app: its own, not the <c>dotnet</c> host's; null for the host.</summary>
    public static string? ThisExecutable()
    {
        var path = Environment.ProcessPath;
        return path is null || Path.GetFileName(path) == "dotnet" ? null : path;
    }

    /// <summary>
    /// The arguments of a system run (<see cref="OpenSwitch"/> and what follows it) among a process's own
    /// (<paramref name="arguments"/>, without its program); null when the run isn't one.
    /// </summary>
    public static IReadOnlyList<string>? Read(IReadOnlyList<string> arguments) =>
        arguments.Count > 0 && arguments[0] == OpenSwitch ? arguments : null;

    /// <summary>
    /// What the arguments after <see cref="OpenSwitch"/> open (see <see cref="LinuxPlatform.OpenedBySystem"/>): a
    /// <c>file:</c> URI or a full path of a file that is there is a file, an absolute link of a scheme in
    /// <paramref name="schemes"/> a link; anything else is left out.
    /// </summary>
    public static void Split(IEnumerable<string> opened, IReadOnlyList<string> schemes, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links)
    {
        var fileList = new List<PickedFile>();
        var linkList = new List<Uri>();
        foreach (var item in opened)
        {
            if (item.Length == 0) continue;
            if (item[0] == '/')
            {
                if (FileOf(item) is { } path) fileList.Add(path);
                continue;
            }
            if (!Uri.TryCreate(item, UriKind.Absolute, out var uri)) continue;
            if (uri.IsFile)
            {
                // A file's URI from another machine (file://host/...) isn't one of this machine's files.
                if ((uri.Host.Length == 0 || uri.Host == "localhost") && FileOf(uri.LocalPath) is { } path) fileList.Add(path);
            }
            else if (schemes.Contains(uri.Scheme.ToLowerInvariant()))
            {
                linkList.Add(uri);
            }
        }
        files = fileList;
        links = linkList;
    }

    /// <summary>The file at <paramref name="path"/>, if it is one the app is asked to open: a full path of a file that is there; null otherwise.</summary>
    public static PickedFile? FileOf(string path) =>
        Path.IsPathFullyQualified(path) && File.Exists(path) ? new PickedFile(path) : null;

    /// <summary>The URL schemes the app declares (<c>CisUrlScheme</c>, the runtime option <c>Cis.UrlSchemes</c>), in lower case, each once; never <c>file</c>.</summary>
    public static IReadOnlyList<string> DeclaredSchemes(Func<string, object?> runtimeOption)
    {
        if (runtimeOption("Cis.UrlSchemes") is not string list) return [];
        return [.. list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(scheme => SchemePattern().IsMatch(scheme) && !scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
            .Select(scheme => scheme.ToLowerInvariant())
            .Distinct()];
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*$")]
    private static partial Regex SchemePattern();

    /// <summary>
    /// Runs the program <paramref name="name"/> found on the <c>PATH</c> with <paramref name="arguments"/>, waiting at
    /// most a few seconds: the desktop's tools that bring its caches up to date (<c>update-desktop-database</c>,
    /// <c>update-mime-database</c>). False when it isn't installed, failed or took too long: the desktop then reads the
    /// files themselves, later.
    /// </summary>
    public static bool RunTool(string name, params string[] arguments)
    {
        if (LinuxPrograms.Find(name) is not { } program) return false;
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            // Read both so a chatty tool never blocks on a full pipe.
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
            {
                process.Kill();
                return false;
            }
            Task.WaitAll(output, error);
            return process.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
