using System.Diagnostics;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Tests that time work, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too.
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>
/// The backend end to end, in a real window: <c>Cis.Platform.Windows.WindowTests</c> runs <see cref="WinPlatform"/> in a
/// process of its own, checks frames, pixels, input, sizes and states, the clipboard and closing, then runs it again
/// several times, as the app throwing into it from different places, and exits with 0 when everything it checked held.
/// Its output says what failed otherwise. It needs the desktop: run in a session without one (a service's), it can't
/// show its window, and this test fails saying so. It times the frames while the window is resized on every one, so it
/// runs with the timed tests, other test assemblies kept off: run beside them on CI, a thread sleeping 5 ms at a time
/// in it woke up to 104 ms late.
/// </summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public class WindowTests
{
    // Over the host's own limits (the web pages' is 180 seconds), which say what hung.
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(200);

    [Fact]
    public Task A_real_window_draws_takes_input_resizes_and_closes() => Run();

    /// <summary>
    /// What needs no window, silently: a video written and played back, a stream of sound, speech at volume zero and into
    /// samples, what the system shows as playing.
    /// </summary>
    [Fact]
    public Task Sound_speech_and_videos_go_through_the_systems_services_unheard() => Run("--sound");

    /// <summary>The WebView2 Runtime's pages in a real window; skipped where it isn't installed, or another app keeps Windows' keyboard.</summary>
    [Fact]
    public Task Web_pages_load_talk_with_the_app_and_give_the_keyboard_back() => Run("--web");

    private static async Task Run(params string[] arguments)
    {
        // The host is built next to this assembly: artifacts/bin/<project>/<configuration>/.
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Name;
        var host = System.IO.Path.GetFullPath(System.IO.Path.Combine(
            AppContext.BaseDirectory, "..", "..", "Cis.Platform.Windows.WindowTests", configuration, "Cis.Platform.Windows.WindowTests.dll"));
        Assert.True(File.Exists(host), $"The window test host was not built: {host}");

        var start = new ProcessStartInfo(DotnetHost(), [host, .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(s_patience);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The window test host did not exit within {s_patience.TotalSeconds} s.\n{await output}\n{await errors}");
        }
        Assert.True(process.ExitCode == 0, $"The window test host exited with {process.ExitCode}.\n{await output}\n{await errors}");
        var notChecked = (await output).Split('\n').Where(line => line.StartsWith("NOT CHECKED: ", StringComparison.Ordinal)).ToList();
        if (notChecked.Count > 0) Assert.Skip($"Every other check passed, but some could not be made here:\n{string.Join('\n', notChecked)}");
    }

    /// <summary>
    /// The <c>dotnet</c> that runs this test: <c>DOTNET_HOST_PATH</c> when the SDK set it, else the one whose shared
    /// runtime is loaded (dotnet/shared/Microsoft.NETCore.App/&lt;version&gt;/). Not whatever is first on the path.
    /// </summary>
    private static string DotnetHost()
    {
        var fromSdk = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(fromSdk) && File.Exists(fromSdk)) return fromSdk;
        var runtime = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return System.IO.Path.GetFullPath(System.IO.Path.Combine(runtime, "..", "..", "..", "dotnet.exe"));
    }
}
