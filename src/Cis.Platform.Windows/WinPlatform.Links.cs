using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

public sealed partial class WinPlatform
{
    /// <summary>The links the system started this run to open, told once the app has launched.</summary>
    private IReadOnlyList<Uri> _launchLinks = [];

    /// <summary>The schemes the app declares (<see cref="WinUrlSchemes.Declared"/>).</summary>
    private static IReadOnlyList<string> DeclaredUrlSchemes => s_declaredUrlSchemes ??= WinUrlSchemes.Declared(AppContext.GetData);

    private static IReadOnlyList<string>? s_declaredUrlSchemes;

    /// <inheritdoc/>
    /// <remarks>
    /// Those of the app's declared schemes whose key in the classes Windows reads (the user's over the machine's) runs
    /// this executable (<see cref="WinUrlSchemes"/>): none when the <c>dotnet</c> host runs the app, and not one another
    /// program holds.
    /// </remarks>
    public IReadOnlyList<string> UrlSchemes =>
        WinUrlSchemes.Served(DeclaredUrlSchemes, WinUrlSchemes.ThisExecutable(),
            scheme => WinShell.Query(scheme, Shell32.ASSOCF_IS_PROTOCOL | Shell32.ASSOCF_INIT_IGNOREUNKNOWN, Shell32.ASSOCSTR_COMMAND));

    /// <summary>
    /// When the system started this process to open a link (the command a URL scheme of the app runs, see
    /// <see cref="WinUrlSchemes"/>), the arguments that say so, written cleanly: the switch, then the link as one
    /// argument, whatever it held (none after the switch if the command line had no quoted link); null for a run started
    /// any other way. The process's own arguments are then the system's, not the app's to read: a link can put options
    /// among them. Readable on any thread, before <see cref="Run"/>.
    /// </summary>
    public static unsafe IReadOnlyList<string>? SystemRunArguments
    {
        get
        {
            var commandLine = new string(Kernel32.GetCommandLineW());
            if (!WinUrlSchemes.IsSystemRun(commandLine)) return null;
            return WinUrlSchemes.LinkInCommandLine(commandLine) is { } link ? [WinUrlSchemes.OpenUrlSwitch, link] : [WinUrlSchemes.OpenUrlSwitch];
        }
    }

    /// <summary>
    /// What <paramref name="arguments"/> of a run (<see cref="SystemRunArguments"/>, or what another run handed over)
    /// ask the app to open as the system's: null when they aren't a system run's, else the link they carry if it is an
    /// absolute link, not a file's, of a scheme the app declares, or none.
    /// </summary>
    public static IReadOnlyList<Uri>? LinksIn(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count == 0 || arguments[0] != WinUrlSchemes.OpenUrlSwitch) return null;
        return arguments.Count == 2 && WinUrlSchemes.LinkOf(arguments[1], DeclaredUrlSchemes) is { } url ? [url] : [];
    }
}
