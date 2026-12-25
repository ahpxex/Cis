using System.Diagnostics;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The backend end to end, in a real window: <c>Cis.Platform.MacOS.WindowTests</c> runs <see cref="MacPlatform"/> on its
/// own main thread (a test host cannot give it one), checks input, live resizing and closing from inside a handler,
/// then runs it again several times, as the app throwing into it from a posted callback, a timer, a click, a frame or a
/// closing view (the platform tells the app once, calls nothing else of it but OnClosed, and Run rethrows that
/// exception), and exits with 0 when everything it checked held. Its output says what failed otherwise. A check it could not make here
/// (one that needs the application active, which macOS refuses while the user works in another) skips the test rather
/// than passing it. It times frames while the window is resized live, so it runs with the timed tests, other test
/// assemblies kept off (on a busy machine the longest frame measured the wait for a core).
/// </summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public class WindowTests
{
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(90);

    [Fact]
    public Task A_real_window_receives_input_resizes_live_and_closes_from_a_handler() => Run();

    /// <summary>
    /// What needs the main thread but no window, silently: a video written and played back, a stream of sound, speech at
    /// volume zero and into samples, what the system shows as playing.
    /// </summary>
    [Fact]
    public Task Sound_speech_and_videos_go_through_the_systems_services_unheard() => Run("--sound");

    /// <summary>WebKit's pages in a real window, which it does whether or not anything is seen of it: covered, or the screen locked.</summary>
    [Fact]
    public Task Web_pages_load_talk_with_the_app_and_give_the_keyboard_back() => Run("--web");

    private static async Task Run(params string[] arguments)
    {
        // The host is built next to this assembly: artifacts/bin/<project>/<configuration>/.
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Name;
        var host = System.IO.Path.GetFullPath(System.IO.Path.Combine(
            AppContext.BaseDirectory, "..", "..", "Cis.Platform.MacOS.WindowTests", configuration, "Cis.Platform.MacOS.WindowTests.dll"));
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
        return System.IO.Path.GetFullPath(System.IO.Path.Combine(runtime, "..", "..", "..", "dotnet"));
    }
}
