using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

public sealed partial class WinPlatform
{
    /// <summary>The files and links the system started this run to open, told once the app has launched.</summary>
    private IReadOnlyList<PickedFile> _launchFiles = [];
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
        WinUrlSchemes.Served(DeclaredUrlSchemes, WinSystemRun.ThisExecutable(),
            scheme => WinShell.Query(scheme, Shell32.ASSOCF_IS_PROTOCOL | Shell32.ASSOCF_INIT_IGNOREUNKNOWN, Shell32.ASSOCSTR_COMMAND));

    /// <summary>
    /// Writes the keys of the app's declared schemes and document types for its executable (<see cref="WinSystemRun"/>),
    /// its capabilities, by which Settings offers it as their default (<see cref="WinDefaultPrograms"/>), and its entry among the installed apps (<see cref="WinUninstall"/>), and reads what the system started this run to
    /// open, for once the app has launched.
    /// </summary>
    private void StartSystemRuns()
    {
        if (WinSystemRun.RegisteringExecutable() is { } executable)
        {
            var owner = Identity.Name;
            if (DeclaredUrlSchemes.Count > 0) WinSystemRun.Register("URL schemes", () => WinUrlSchemes.Register(DeclaredUrlSchemes, owner, executable));
            var types = WinDocumentTypes.Declared(AppContext.GetData, owner);
            if (types.Count > 0) WinSystemRun.Register("document types", () => WinDocumentTypes.Register(types, owner, executable, AppId));
            if (types.Count + DeclaredUrlSchemes.Count > 0) WinSystemRun.Register("capabilities", () => WinDefaultPrograms.Register(DeclaredUrlSchemes, types, owner, executable, WinRegistrationKeys.User));
            WinUninstall.RegisterThisApp(owner);
        }
        if (SystemRunArguments is { } arguments) _ = OpenedBySystem(arguments, out _launchFiles, out _launchLinks);
    }

    /// <summary>Tells the app what the system started this run to open, once it has launched: files first, as on macOS.</summary>
    private void TellSystemRun()
    {
        if (!Failed && _launchFiles.Count > 0) _application.OnOpenFiles(_launchFiles);
        if (!Failed && _launchLinks.Count > 0) _application.OnOpenUrls(_launchLinks);
    }

    /// <summary>
    /// When the system started this process to open a link or a document of the app's (the command of one of its URL
    /// schemes or document types, see <see cref="WinSystemRun"/>), or for an entry of its jump list no run took
    /// (<see cref="HandOverToRunningApp()"/>), the arguments that say so, written cleanly: the
    /// switch, then what it opens as one argument, whatever it held (nothing after the switch if the command line had
    /// nothing quoted there); null for a run started any other way. The process's own arguments are then the system's,
    /// not the app's to read: a link can put options among them. Readable on any thread, before <see cref="Run"/>.
    /// </summary>
    public static unsafe IReadOnlyList<string>? SystemRunArguments
    {
        get
        {
            // The installer's options are its own, not the app's to read.
            if (WinSetup.IsThisRun) return [WinSetup.RunSwitch];
            if (WinSystemRun.Read(new string(Kernel32.GetCommandLineW())) is not var (@switch, value)) return null;
            return value is null ? [@switch] : [@switch, value];
        }
    }

    /// <summary>
    /// What <paramref name="arguments"/> of a run (<see cref="SystemRunArguments"/>, or what another run handed over)
    /// ask the app to open as the system's: false when they aren't a system run's; else true, with the file they carry
    /// if it is there (<paramref name="files"/>), or the link if it is an absolute link, not a file's, of a scheme the
    /// app declares (<paramref name="links"/>), or neither.
    /// </summary>
    public static bool OpenedBySystem(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        files = [];
        links = [];
        if (arguments.Count == 0) return false;
        if (arguments[0] == WinSystemRun.OpenUrlSwitch)
        {
            if (arguments.Count == 2 && WinUrlSchemes.LinkOf(arguments[1], DeclaredUrlSchemes) is { } url) links = [url];
            return true;
        }
        if (arguments[0] == WinSystemRun.OpenFileSwitch)
        {
            if (arguments.Count == 2 && WinDocumentTypes.FileOf(arguments[1]) is { } file) files = [file];
            return true;
        }
        // An entry of a jump list no run answered for (HandOverToRunningApp), the run COM started for a toast's response
        // (which comes from COM), or the uninstall or the installer (which never start the app): the system's run,
        // opening nothing.
        return arguments[0] is WinSystemRun.TileCommandSwitch or WinNotificationRegistration.ActivatorSwitch or WinSystemRun.UninstallSwitch
            or WinSystemRun.QuietUninstallSwitch or WinSetup.RunSwitch;
    }
}
