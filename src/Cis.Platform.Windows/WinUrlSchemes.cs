using System.Text.RegularExpressions;
using Cis.Interop.Windows;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// The URL schemes whose links Windows sends the app (<see cref="IPlatform.UrlSchemes"/>), as Windows sends an
/// unpackaged program a scheme's links: a key of the scheme's name among the user's classes
/// (<c>HKCU\Software\Classes</c>) whose <c>open</c> command runs the program, and Windows starts that command for each
/// link opened, the link put in its <c>%1</c>.
/// </summary>
/// <remarks>
/// <para>
/// The schemes are those the app declares (its <c>CisUrlScheme</c> items, which <c>Cis.targets</c> writes into the
/// runtime option <see cref="DeclaredOption"/>), as a bundle's <c>Info.plist</c> does on macOS. An app copied onto the
/// machine has no installer to write the keys, so the app writes them as it starts (<see cref="Register"/>), as macOS
/// registers a bundle's schemes the first time it sees it: a key of its own it points at the executable as it is now,
/// one missing it makes, and one another program holds it leaves alone, so a scheme some other app answers stays that
/// app's. Only an app with an executable of its own writes any: run by the <c>dotnet</c> host, the command would run
/// the host, not the app (as on macOS outside the bundle, the app has no schemes then).
/// </para>
/// <para>
/// The command is <c>"app.exe" --cis-open-url "%1"</c>. Windows puts the link in it as text, so a link holding a
/// quotation mark splits into more arguments than one (<c>x://a" --data "b</c> gives <c>x://a</c>, <c>--data</c> and
/// <c>b</c>): the link is read from the process's command line as Windows gave it, everything after the switch
/// (<see cref="LinkInCommandLine"/>), never from the split arguments, and the run is the system's, whose arguments
/// aren't the app's to read (<c>DesktopApp.AppArguments</c> gives none for it).
/// </para>
/// </remarks>
internal static partial class WinUrlSchemes
{
    /// <summary>The runtime option the app's declared schemes are in, separated by semicolons.</summary>
    internal const string DeclaredOption = "Cis.UrlSchemes";

    /// <summary>The switch the command a scheme runs starts its arguments with; the link follows it, quoted.</summary>
    public const string OpenUrlSwitch = "--cis-open-url";

    /// <summary>The value of a scheme's key that says which app wrote it (the app's name): one without it, or with another's, isn't the app's to change.</summary>
    internal const string OwnerValue = "CisApp";

    /// <summary>Where the user's classes are, under the user's key.</summary>
    internal const string ClassesKey = @"Software\Classes";

    /// <summary>The schemes the app declares, in lower case, each once; none where the option is missing or holds none.</summary>
    public static IReadOnlyList<string> Declared(Func<string, object?> runtimeOption)
    {
        if (runtimeOption(DeclaredOption) is not string list) return [];
        return [.. list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(scheme => SchemePattern().IsMatch(scheme) && !scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
            .Select(scheme => scheme.ToLowerInvariant())
            .Distinct()];
    }

    /// <summary>The command a scheme runs, which starts <paramref name="executable"/> to open the link in <c>%1</c>.</summary>
    internal static string Command(string executable) => $"\"{executable}\" {OpenUrlSwitch} \"%1\"";

    /// <summary>
    /// Points the keys of <paramref name="schemes"/> under <paramref name="classesKey"/> (the user's classes; the tests
    /// give a key of their own) at <paramref name="executable"/>, for the app named <paramref name="owner"/>: those
    /// missing are made, those the app made before (<see cref="OwnerValue"/>) get the command as it is now, and those
    /// another program holds stay as they are. True if a key changed (the shell is then told the associations did).
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused the change.</exception>
    /// <exception cref="IOException">Windows refused the change.</exception>
    internal static bool Register(IReadOnlyList<string> schemes, string owner, string executable, string classesKey = ClassesKey)
    {
        var command = Command(executable);
        var icon = $"\"{executable}\",0";
        var changed = false;
        foreach (var scheme in schemes)
        {
            var path = $@"{classesKey}\{scheme}";
            using (var existing = Registry.CurrentUser.OpenSubKey(path))
            {
                if (existing is not null && existing.GetValue(OwnerValue) as string != owner) continue;
                if (existing is not null && IsSet(existing, owner, command, icon)) continue;
            }
            using var key = Registry.CurrentUser.CreateSubKey(path, writable: true);
            key.SetValue("", $"URL:{owner}", RegistryValueKind.String);
            key.SetValue("URL Protocol", "", RegistryValueKind.String);
            key.SetValue(OwnerValue, owner, RegistryValueKind.String);
            using (var defaultIcon = key.CreateSubKey("DefaultIcon", writable: true))
                defaultIcon.SetValue("", icon, RegistryValueKind.String);
            using (var open = key.CreateSubKey(@"shell\open\command", writable: true))
                open.SetValue("", command, RegistryValueKind.String);
            changed = true;
        }
        return changed;
    }

    private static bool IsSet(RegistryKey key, string owner, string command, string icon)
    {
        using var open = key.OpenSubKey(@"shell\open\command");
        using var defaultIcon = key.OpenSubKey("DefaultIcon");
        return key.GetValue("URL Protocol") is string && key.GetValue(OwnerValue) as string == owner
            && open?.GetValue("") as string == command && defaultIcon?.GetValue("") as string == icon;
    }

    /// <summary>
    /// Registers the app's declared schemes for the executable that runs it (<see cref="Register"/>), unless the
    /// <c>dotnet</c> host runs it; says on standard error what Windows refused, and runs on: the app works without its
    /// links.
    /// </summary>
    internal static void RegisterThisApp(IReadOnlyList<string> declared, string owner)
    {
        if (declared.Count == 0 || ThisExecutable() is not { } executable) return;
        try
        {
            if (Register(declared, owner, executable)) Shell32.SHChangeNotify(Shell32.SHCNE_ASSOCCHANGED, Shell32.SHCNF_IDLIST, 0, 0);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Console.Error.WriteLine($"cis: the app's URL schemes weren't registered: {e.Message}");
        }
    }

    /// <summary>
    /// Of <paramref name="declared"/>, those whose links Windows sends this executable: the command it runs for the
    /// scheme (<paramref name="commandOf"/>, as Windows finds it: the user's classes over the machine's) is the app's.
    /// </summary>
    internal static IReadOnlyList<string> Served(IReadOnlyList<string> declared, string? executable, Func<string, string?> commandOf)
    {
        if (executable is null) return [];
        var command = Command(executable);
        return [.. declared.Where(scheme => string.Equals(commandOf(scheme)?.Trim(), command, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>The executable that runs the app: its own, not the <c>dotnet</c> host's; null for the host.</summary>
    internal static string? ThisExecutable()
    {
        var path = Environment.ProcessPath;
        return path is null || string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    /// <summary>
    /// The link a command line of a scheme's command (<see cref="Command"/>) carries: everything after the switch,
    /// without the quotation marks around it, whatever it holds (quotation marks, spaces); null if the command line isn't
    /// one: its arguments don't start with the switch, or what follows it isn't quoted.
    /// </summary>
    /// <param name="commandLine">The process's command line as Windows gave it (<c>GetCommandLineW</c>).</param>
    public static string? LinkInCommandLine(string commandLine)
    {
        var rest = AfterProgram(commandLine);
        if (!rest.StartsWith(OpenUrlSwitch, StringComparison.Ordinal)) return null;
        var after = rest[OpenUrlSwitch.Length..];
        if (after.Length == 0 || (after[0] != ' ' && after[0] != '\t')) return null;
        var quoted = after.Trim(" \t");
        return quoted.Length >= 2 && quoted[0] == '"' && quoted[^1] == '"' ? quoted[1..^1].ToString() : null;
    }

    /// <summary>Whether the process's command line starts its arguments with the switch: the system started the run to open a link.</summary>
    public static bool IsSystemRun(string commandLine)
    {
        var rest = AfterProgram(commandLine);
        return rest.StartsWith(OpenUrlSwitch, StringComparison.Ordinal)
            && (rest.Length == OpenUrlSwitch.Length || rest[OpenUrlSwitch.Length] is ' ' or '\t');
    }

    /// <summary>
    /// The command line after the program's name and the blanks after it, the name taken as Windows takes it for a
    /// program (<c>CommandLineToArgvW</c>'s first argument): up to the next quotation mark if it starts with one, else
    /// up to the first blank.
    /// </summary>
    private static ReadOnlySpan<char> AfterProgram(string commandLine)
    {
        var line = commandLine.AsSpan();
        int end;
        if (line.StartsWith("\""))
        {
            var close = line[1..].IndexOf('"');
            end = close < 0 ? line.Length : close + 2;
        }
        else
        {
            end = line.IndexOfAny(' ', '\t');
            if (end < 0) end = line.Length;
        }
        return line[end..].TrimStart(" \t");
    }

    /// <summary>
    /// The link <paramref name="text"/> is, if it is one the app opens: absolute, of one of <paramref name="schemes"/>
    /// (any case), and not a file's; null otherwise.
    /// </summary>
    public static Uri? LinkOf(string text, IReadOnlyList<string> schemes)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.IsFile) return null;
        return schemes.Contains(url.Scheme.ToLowerInvariant()) ? url : null;
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*$")]
    private static partial Regex SchemePattern();
}
