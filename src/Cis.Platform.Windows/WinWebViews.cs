using Cis.Interop.Windows;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// Web pages in the app's windows with WebView2, the Evergreen runtime Windows 11 has and Edge installs on Windows 10:
/// each a window of the engine's in the app's (<see cref="WinWebView"/>).
/// </summary>
/// <remarks>
/// <para>
/// The runtime is found as Microsoft documents finding it installed: by its client id at Edge's updater, whose <c>pv</c>
/// is its version. Its own library (<c>EmbeddedBrowserWebView.dll</c>) then makes the environment, by the function
/// Microsoft's loader calls in it, <c>CreateWebViewEnvironmentWithOptionsInternal</c>.
/// </para>
/// <para>
/// That function isn't documented; the loader (<c>WebView2Loader.dll</c>, or its static library) is what an app is meant
/// to carry. It is called here all the same, so that the framework ships no native library: the loader is linked into
/// apps released years ago, which call this function of whichever runtime is installed today, so the runtime can't
/// change it without breaking them. Everything after it is the published COM interfaces. Should it be gone one day, web
/// views say so (<see cref="Problem"/>) and nothing else changes.
/// </para>
/// <para>
/// What pages keep is under <c>%LOCALAPPDATA%\&lt;app&gt;\WebView2</c>. A view that keeps nothing has a private profile of
/// its own in this process, in memory; another running copy of the app may have the same one.
/// </para>
/// </remarks>
internal sealed unsafe class WinWebViews(WinPlatform platform) : IWebViews
{
    private const string NotInstalled = "The Microsoft Edge WebView2 Runtime, which shows web pages inside apps, isn't installed.";

    // The environment, once made (a reference), and who waits for it while it is being made.
    private ICoreWebView2Environment* _environment;
    private bool _making;
    private readonly List<Waiting> _waiting = [];
    // Why the runtime installed can't be used, if it once couldn't.
    private string? _failure;
    private readonly List<WinWebView> _views = [];
    private readonly HashSet<int> _privateProfiles = [];
    private bool _ended;

    /// <summary>Told once the environment is there, or why there is none.</summary>
    private sealed record Waiting(Action<nint> Made, Action<string> Failed);

    /// <inheritdoc/>
    public string Engine => FindRuntime() is { } runtime ? $"WebView2 {runtime.Version}" : "WebView2";

    /// <inheritdoc/>
    public string? Problem => FindRuntime() is null ? NotInstalled : _failure;

    internal WinPlatform Platform => platform;

    /// <inheritdoc/>
    public IWebView Create(WebViewOptions options, IWebViewHandler handler)
    {
        WebBridge.Check(options);
        ArgumentNullException.ThrowIfNull(handler);
        platform.Dispatcher.VerifyAccess();
        if (Problem is { } problem) throw new InvalidOperationException(problem);
        var view = new WinWebView(this, options, handler);
        _views.Add(view);
        return view;
    }

    internal void Remove(WinWebView view) => _views.Remove(view);

    /// <summary>The platform's run ends: what pages are left close with it.</summary>
    internal void End()
    {
        _ended = true;
        while (_views.Count > 0) _views[^1].End();
        _waiting.Clear();
        Com.Release(ref _environment);
    }

    /// <summary>A private profile no other view of this process has, to give back (<see cref="ReturnPrivateProfile"/>).</summary>
    internal int TakePrivateProfile()
    {
        var number = 1;
        while (!_privateProfiles.Add(number)) number++;
        return number;
    }

    internal void ReturnPrivateProfile(int number) => _privateProfiles.Remove(number);

    /// <summary>
    /// Has <paramref name="made"/> called with the environment (an <see cref="ICoreWebView2Environment"/>, the platform's
    /// own reference), or <paramref name="failed"/> with why there is none: later, on the UI thread.
    /// </summary>
    internal void WithEnvironment(Action<nint> made, Action<string> failed)
    {
        _waiting.Add(new Waiting(made, failed));
        if (_environment is not null)
        {
            platform.Dispatcher.Post(() => Settle(null));
            return;
        }
        if (_making) return;
        _making = true;
        if (Make() is { } problem)
        {
            _making = false;
            platform.Dispatcher.Post(() => Settle(problem));
        }
    }

    /// <summary>The engine's browser process ended, and the environment with it: the next view makes another.</summary>
    internal void ForgetEnvironment() => Com.Release(ref _environment);

    private void Settle(string? problem)
    {
        if (_ended) return;
        if (_environment is null && problem is null)
        {
            // Forgotten between a view's asking and now.
            if (_waiting.Count > 0 && !_making && Make() is { } again) Settle(again);
            return;
        }
        _failure = problem;
        var waiting = _waiting.ToArray();
        _waiting.Clear();
        foreach (var view in waiting)
        {
            if (problem is null) view.Made((nint)_environment);
            else view.Failed(problem);
        }
    }

    /// <summary>Starts making the environment; why it can't, or null.</summary>
    private string? Make()
    {
        if (FindRuntime() is not { } runtime) return NotInstalled;
        // Kept loaded: the engine's threads run in it until the process ends.
        var module = Toasts.LoadLibraryExW(runtime.Library, 0, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (module == 0) return $"The WebView2 Runtime {runtime.Version} couldn't be loaded.";
        var entry = Kernel32.GetProcAddress(module, "CreateWebViewEnvironmentWithOptionsInternal"u8);
        if (entry == 0) return $"The WebView2 Runtime {runtime.Version} isn't one this app can use.";
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), WinPlatform.FolderName(WinPlatform.Identity.Name), "WebView2");
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The folder web pages keep their data in couldn't be made: {ex.Message}";
        }
        var completion = ComObjects.InterfaceOf<IEnvironmentCreatedHandler>(new WebViewCompletion((result, made) =>
        {
            _making = false;
            if (_ended) return;
            if (result >= 0 && made != 0)
            {
                _ = ((IUnknown*)made)->AddRef();
                _environment = (ICoreWebView2Environment*)made;
                Settle(null);
            }
            else
            {
                Settle($"The WebView2 Runtime {runtime.Version} didn't start: 0x{result:X8}.");
            }
        }));
        try
        {
            var result = WebView2.CreateEnvironment(entry, folder, completion);
            return result < 0 ? $"The WebView2 Runtime {runtime.Version} didn't start: 0x{result:X8}." : null;
        }
        finally
        {
            _ = ((IUnknown*)completion)->Release();
        }
    }

    private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x0008;

    /// <summary>The runtime installed: its version and the library of it an app loads.</summary>
    internal sealed record Runtime(string Version, string Library);

    /// <summary>The runtime installed for the machine, else for the user; null for none.</summary>
    internal static Runtime? FindRuntime()
    {
        // Edge's updater is a 32-bit program: its keys are among those programs'.
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        return FindRuntime(machine, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86))
            ?? FindRuntime(Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    internal static Runtime? FindRuntime(RegistryKey root, string programs)
    {
        using var client = root.OpenSubKey($@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{WebView2.RuntimeClientId}");
        // One taken out can leave its key with no version, or 0.0.0.0.
        if (client?.GetValue("pv") is not string text || !Version.TryParse(text, out var version) || version == new Version(0, 0, 0, 0)) return null;
        var folder = client.GetValue("location") as string ?? Path.Combine(programs, "Microsoft", "EdgeWebView", "Application");
        var library = Path.Combine(folder, version.ToString(), "EBWebView", Architecture, "EmbeddedBrowserWebView.dll");
        return Path.IsPathFullyQualified(library) && File.Exists(library) ? new Runtime(version.ToString(), library) : null;
    }

    private static string Architecture => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        System.Runtime.InteropServices.Architecture.X86 => "x86",
        _ => "x64",
    };
}
