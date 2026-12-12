using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cis.Desktop;

/// <summary>
/// The DevTools a development build opens with the developer tools' shortcut, and how to start it on an app's
/// automation socket.
/// </summary>
/// <param name="Path">
/// DevTools' main assembly (<c>Cis.DevTools.dll</c>, run by the <c>dotnet</c> host the app runs on), or an executable
/// (a published DevTools).
/// </param>
internal sealed record DevToolsCommand(string Path)
{
    /// <summary>The environment variable that names DevTools, in place of what the build named.</summary>
    public const string Variable = "CIS_DEVTOOLS";

    /// <summary>
    /// The runtime option (<c>runtimeconfig.json</c>) a build that isn't published names DevTools in, from the app's
    /// <c>CisDevTools</c> or <c>CisDevToolsProject</c> (the Cis package's <c>build/Cis.targets</c>).
    /// </summary>
    public const string RuntimeOption = "Cis.DevTools";

    /// <summary>
    /// What the app's environment would give DevTools, and mustn't: the app's own automation socket (DevTools would try
    /// to serve on it), its DevTools (DevTools isn't the app to inspect), and what <c>dotnet watch</c> sets for the app
    /// it watches (its agent, loaded as a startup hook, would take DevTools for that app).
    /// </summary>
    private static readonly string[] s_notInherited =
    [
        DesktopApp.AutomationVariable,
        Variable,
        "DOTNET_STARTUP_HOOKS",
        "DOTNET_MODIFIABLE_ASSEMBLIES",
        "DOTNET_HOTRELOAD_NAMEDPIPE_NAME",
    ];

    /// <summary>What <c>dotnet watch</c> names its own variables with (all of them also left out).</summary>
    private const string WatchPrefix = "DOTNET_WATCH";

    /// <summary>
    /// The DevTools named by the environment (<see cref="Variable"/>), else by the build (<see cref="RuntimeOption"/>);
    /// null when neither names one: a published app.
    /// </summary>
    public static DevToolsCommand? Find(Func<string, string?> environment, Func<string, object?> runtimeOption)
    {
        var path = environment(Variable);
        if (string.IsNullOrEmpty(path)) path = runtimeOption(RuntimeOption) as string;
        return string.IsNullOrEmpty(path) ? null : new DevToolsCommand(System.IO.Path.GetFullPath(path));
    }

    /// <summary>The DevTools this process's environment or build names (see <see cref="Find(Func{string, string?}, Func{string, object?})"/>).</summary>
    public static DevToolsCommand? Find() => Find(Environment.GetEnvironmentVariable, AppContext.GetData);

    /// <summary>Whether <see cref="Path"/> is an assembly the <c>dotnet</c> host runs, rather than an executable.</summary>
    public bool IsAssembly => Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How to start DevTools on the app serving automation at <paramref name="socket"/>, closing when the app quits
    /// (<c>--close-with-target</c>); null, with the reason, when it can't be started from here.
    /// </summary>
    /// <param name="dotnetHost">The <c>dotnet</c> host that runs an assembly (<see cref="FindDotnetHost"/>).</param>
    public ProcessStartInfo? StartInfo(string socket, string? dotnetHost, out string? whyNot)
    {
        whyNot = null;
        if (!File.Exists(Path))
        {
            whyNot = $"DevTools isn't at {Path}: build it (dotnet build tools/Cis.DevTools), or name another with {Variable}.";
            return null;
        }
        ProcessStartInfo info;
        if (IsAssembly)
        {
            if (dotnetHost is null)
            {
                whyNot = $"there is no dotnet host to run {Path} with: put dotnet on the PATH, or name a published DevTools with {Variable}.";
                return null;
            }
            info = new ProcessStartInfo(dotnetHost);
            info.ArgumentList.Add(Path);
        }
        else
        {
            info = new ProcessStartInfo(Path);
        }
        info.ArgumentList.Add("--target");
        info.ArgumentList.Add(socket);
        info.ArgumentList.Add("--close-with-target");
        info.UseShellExecute = false;
        info.WorkingDirectory = System.IO.Path.GetDirectoryName(Path);
        foreach (var name in info.Environment.Keys.ToArray())
        {
            if (Array.IndexOf(s_notInherited, name) >= 0 || name.StartsWith(WatchPrefix, StringComparison.Ordinal)) info.Environment.Remove(name);
        }
        return info;
    }

    /// <summary>
    /// The <c>dotnet</c> host to run DevTools' assembly with: the one running the app (run as <c>dotnet app.dll</c>),
    /// else the one the SDK names (<c>DOTNET_HOST_PATH</c>), else the one beside the runtime the app runs on (an app run
    /// by its own launcher), else the first on the <c>PATH</c>; null when there is none.
    /// </summary>
    public static string? FindDotnetHost()
    {
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.ProcessPath is { } process && string.Equals(System.IO.Path.GetFileName(process), name, StringComparison.OrdinalIgnoreCase))
            return process;
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } named && File.Exists(named)) return named;
        // <root>/shared/Microsoft.NETCore.App/<version>/: empty for an app compiled ahead of time, which has no runtime.
        var runtime = RuntimeEnvironment.GetRuntimeDirectory();
        if (!string.IsNullOrEmpty(runtime))
        {
            var beside = System.IO.Path.GetFullPath(System.IO.Path.Combine(runtime, "..", "..", "..", name));
            if (File.Exists(beside)) return beside;
        }
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = System.IO.Path.Combine(folder, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
