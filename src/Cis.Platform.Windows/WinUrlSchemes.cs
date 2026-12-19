using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// The URL schemes whose links Windows sends the app (<see cref="IPlatform.UrlSchemes"/>), as Windows sends an
/// unpackaged program a scheme's links: a key of the scheme's name among the classes whose <c>open</c> command runs the
/// program, which Windows starts for each link opened (<see cref="WinSystemRun"/>).
/// </summary>
/// <remarks>
/// The schemes are those the app declares (its <c>CisUrlScheme</c> items, which <c>Cis.targets</c> writes into the
/// runtime option <see cref="DeclaredOption"/>), as a bundle's <c>Info.plist</c> does on macOS. The app writes their
/// keys among the user's classes as it starts (<see cref="Register"/>), leaving one another program holds alone, so a
/// scheme some other app answers stays that app's.
/// </remarks>
internal static partial class WinUrlSchemes
{
    /// <summary>The runtime option the app's declared schemes are in, separated by semicolons.</summary>
    internal const string DeclaredOption = "Cis.UrlSchemes";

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
    internal static string Command(string executable) => WinSystemRun.Command(executable, WinSystemRun.OpenUrlSwitch);

    /// <summary>
    /// Points the keys of <paramref name="schemes"/> under <paramref name="classesKey"/> (the user's classes; the tests
    /// give a key of their own) at <paramref name="executable"/>, for the app named <paramref name="owner"/>: those
    /// missing are made, those the app made before (<see cref="WinSystemRun.OwnerValue"/>) get the command as it is now,
    /// and those another program holds stay as they are. True if a key changed.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused the change.</exception>
    /// <exception cref="IOException">Windows refused the change.</exception>
    internal static bool Register(IReadOnlyList<string> schemes, string owner, string executable, string classesKey = WinSystemRun.ClassesKey)
    {
        var command = Command(executable);
        var icon = WinSystemRun.Icon(executable);
        var changed = false;
        foreach (var scheme in schemes)
        {
            var path = $@"{classesKey}\{scheme}";
            if (!WinSystemRun.IsOwnedOrMissing(path, owner) || IsSet(path, owner, command, icon)) continue;
            using (var key = Registry.CurrentUser.CreateSubKey(path, writable: true))
            {
                key.SetValue("", $"URL:{owner}", RegistryValueKind.String);
                key.SetValue("URL Protocol", "", RegistryValueKind.String);
                key.SetValue(WinSystemRun.OwnerValue, owner, RegistryValueKind.String);
            }
            WinSystemRun.Set($@"{path}\DefaultIcon", "", icon);
            WinSystemRun.Set($@"{path}\shell\open\command", "", command);
            changed = true;
        }
        return changed;
    }

    private static bool IsSet(string path, string owner, string command, string icon)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue("URL Protocol") is string && key.GetValue(WinSystemRun.OwnerValue) as string == owner
            && WinSystemRun.Has($@"{path}\shell\open\command", "", command) && WinSystemRun.Has($@"{path}\DefaultIcon", "", icon);
    }

    /// <summary>
    /// Of <paramref name="declared"/>, those whose links Windows sends <paramref name="executable"/> (null: the
    /// <c>dotnet</c> host, none): the command it runs for the scheme (<paramref name="commandOf"/>, as Windows finds it:
    /// the user's classes over the machine's) is the app's.
    /// </summary>
    internal static IReadOnlyList<string> Served(IReadOnlyList<string> declared, string? executable, Func<string, string?> commandOf)
    {
        if (executable is null) return [];
        var command = Command(executable);
        return [.. declared.Where(scheme => string.Equals(commandOf(scheme)?.Trim(), command, StringComparison.OrdinalIgnoreCase))];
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
