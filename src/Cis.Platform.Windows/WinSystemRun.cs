using Cis.Interop.Windows;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// A run of the app Windows starts to open something the app declares it opens: a link of one of its URL schemes
/// (<see cref="WinUrlSchemes"/>) or a document of one of its types (<see cref="WinDocumentTypes"/>). Windows opens
/// either for an unpackaged program by starting the command of a key among the classes, the link or the file's path put
/// in its <c>%1</c>, one run for each. An entry of the app's jump list is such a run too
/// (<see cref="TileCommandSwitch"/>), handed to the running app (<see cref="WinAppTile"/>), and so is the run COM
/// starts for the user's response to one of the app's toasts (<see cref="WinNotificationRegistration.ActivatorSwitch"/>,
/// then COM's <c>-Embedding</c>), which gets the response from COM once it serves the app's activator, and so is the
/// run Settings starts to uninstall the app (<see cref="UninstallSwitch"/>), which doesn't start the app at all.
/// </summary>
/// <remarks>
/// <para>
/// The app's commands are <c>"app.exe" --cis-open-url "%1"</c> and <c>"app.exe" --cis-open-file "%1"</c>. Windows
/// puts what it opens in them as text, so a link holding a quotation mark splits into more arguments than one
/// (<c>x://a" --data "b</c> gives <c>x://a</c>, <c>--data</c> and <c>b</c>, seen on Windows 11): what the run opens is
/// read from the process's command line as Windows gave it, everything after the switch (<see cref="Read"/>), never from
/// the split arguments, and the run is the system's, whose arguments aren't the app's to read
/// (<c>DesktopApp.AppArguments</c> gives none for it).
/// </para>
/// <para>
/// An app copied onto the machine has no installer to write its keys, so it writes them as it starts, as macOS
/// registers a bundle's schemes and types the first time it sees it: a key of its own (<see cref="OwnerValue"/>) it
/// points at the executable as it is now, one missing it makes, and one another program holds it leaves alone. Only an
/// app with an executable of its own writes any: run by the <c>dotnet</c> host, a command would run the host, not the
/// app (as on macOS outside the bundle, the app opens nothing for the system then), and a run with
/// <see cref="NoRegistrationVariable"/> set writes none.
/// </para>
/// </remarks>
internal static class WinSystemRun
{
    /// <summary>The switch a scheme's command starts its arguments with; the link follows it, quoted.</summary>
    public const string OpenUrlSwitch = "--cis-open-url";

    /// <summary>The switch a document type's command starts its arguments with; the file's path follows it, quoted.</summary>
    public const string OpenFileSwitch = "--cis-open-file";

    /// <summary>
    /// The switch an entry of the app's jump list starts its arguments with; the command's id follows it, quoted
    /// (<see cref="WinAppTile"/>). The run hands it to the running app (<see cref="WinPlatform.HandOverToRunningApp()"/>).
    /// </summary>
    public const string TileCommandSwitch = "--cis-tile-command";

    /// <summary>
    /// The switch Settings' uninstall of the app starts it with (<see cref="WinUninstall"/>): the run takes away what the
    /// app registered and its folder, and doesn't start the app.
    /// </summary>
    public const string UninstallSwitch = "--cis-uninstall";

    /// <summary>The same with nothing asked or shown (the entry's <c>QuietUninstallString</c>, which deployment tools run): an open app makes it fail.</summary>
    public const string QuietUninstallSwitch = "--cis-uninstall-quiet";

    /// <summary>The value of an app's key that says which app wrote it (the app's name): one without it, or with another's, isn't the app's to change.</summary>
    internal const string OwnerValue = "CisApp";

    /// <summary>Where the user's classes are, under the user's key.</summary>
    internal const string ClassesKey = @"Software\Classes";

    /// <summary>The command that starts <paramref name="executable"/> to open what is put in its <c>%1</c>, after <paramref name="switch"/>.</summary>
    internal static string Command(string executable, string @switch) => $"\"{executable}\" {@switch} \"%1\"";

    /// <summary>The icon of a key of the app's: the first in its executable.</summary>
    internal static string Icon(string executable) => $"\"{executable}\",0";

    /// <summary>
    /// The environment variable that, set to 1, keeps the run from writing anything to the user's shell: no keys of the
    /// app's schemes and document types, no jump list. Tests, CI and an agent's runs (<c>cis-automate launch</c> sets it)
    /// leave the user's system as they found it.
    /// </summary>
    public const string NoRegistrationVariable = "CIS_NO_SHELL_REGISTRATION";

    /// <summary>The executable the app registers with the shell: its own (<see cref="ThisExecutable"/>), unless <see cref="NoRegistrationVariable"/> says not to; null for none.</summary>
    internal static string? RegisteringExecutable() =>
        Environment.GetEnvironmentVariable(NoRegistrationVariable) == "1" ? null : ThisExecutable();

    /// <summary>The executable that runs the app: its own, not the <c>dotnet</c> host's; null for the host.</summary>
    internal static string? ThisExecutable()
    {
        var path = Environment.ProcessPath;
        return path is null || string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    /// <summary>
    /// Whether the key at <paramref name="path"/> (under the user's) is <paramref name="owner"/>'s to write: missing, or
    /// written by that app before.
    /// </summary>
    internal static bool IsOwnedOrMissing(string path, string owner)
    {
        using var existing = Registry.CurrentUser.OpenSubKey(path);
        return existing is null || existing.GetValue(OwnerValue) as string == owner;
    }

    /// <summary>Whether the key at <paramref name="path"/> has <paramref name="value"/> as the value named <paramref name="name"/> (its default with "").</summary>
    internal static bool Has(string path, string name, string value)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue(name) as string == value;
    }

    /// <summary>Sets the value named <paramref name="name"/> of the key at <paramref name="path"/> (made if missing) to <paramref name="value"/>.</summary>
    internal static void Set(string path, string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path, writable: true);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    /// <summary>
    /// Runs <paramref name="register"/>, which writes the app's keys and says whether it changed one, telling the shell
    /// when it did; says on standard error what Windows refused, and runs on: the app works without them.
    /// </summary>
    internal static void Register(string what, Func<bool> register)
    {
        try
        {
            if (register()) Shell32.SHChangeNotify(Shell32.SHCNE_ASSOCCHANGED, Shell32.SHCNF_IDLIST, 0, 0);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Console.Error.WriteLine($"cis: the app's {what} weren't registered: {e.Message}");
        }
    }

    /// <summary>
    /// What a command line of one of the app's commands opens: the switch it starts its arguments with, and everything
    /// after it, without the quotation marks around it, whatever it holds (quotation marks, spaces), or null if that
    /// isn't quoted; null if the command line isn't one (its arguments don't start with a switch).
    /// </summary>
    /// <param name="commandLine">The process's command line as Windows gave it (<c>GetCommandLineW</c>).</param>
    public static (string Switch, string? Value)? Read(string commandLine)
    {
        var rest = AfterProgram(commandLine);
        if (SwitchAtStart(rest) is not { } @switch) return null;
        var quoted = rest[@switch.Length..].Trim(" \t");
        return (@switch, quoted.Length >= 2 && quoted[0] == '"' && quoted[^1] == '"' ? quoted[1..^1].ToString() : null);
    }

    /// <summary>The switch <paramref name="arguments"/> start with, followed by a blank or nothing; null if neither.</summary>
    private static string? SwitchAtStart(ReadOnlySpan<char> arguments)
    {
        foreach (var @switch in (ReadOnlySpan<string>)[OpenUrlSwitch, OpenFileSwitch, TileCommandSwitch, WinNotificationRegistration.ActivatorSwitch, UninstallSwitch, QuietUninstallSwitch])
        {
            if (arguments.StartsWith(@switch, StringComparison.Ordinal) && (arguments.Length == @switch.Length || arguments[@switch.Length] is ' ' or '\t'))
                return @switch;
        }
        return null;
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
}
