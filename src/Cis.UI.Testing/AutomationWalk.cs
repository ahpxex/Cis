using Cis.Platform.Headless;
using Cis.UI.Automation;
using Xunit;

namespace Cis.UI.Testing;

/// <summary>
/// Runs an automation script (<see cref="AutomationScript"/>) against an app on the headless platform, through the
/// same socket server and client an agent uses on a real window: so the samples' walk scripts, which people and
/// agents run against real windows, are checked by the tests and can't drift from the apps.
/// </summary>
/// <remarks>
/// The client runs on another thread; the test's thread is the app's UI thread, and runs the work the server posts
/// to it until the script ends, with the platform's clock following real time
/// (<see cref="HeadlessPlatform.RunInRealTime(Func{bool}, TimeSpan?, string?)"/>), so the app's timers (a pause after typing, a delayed save) fire as
/// they do in a real window.
/// </remarks>
public static class AutomationWalk
{
    /// <summary>
    /// Runs the script in <paramref name="scriptPath"/> to its end, and returns what each command replied; fails the
    /// test at the first command that fails, saying which and why.
    /// </summary>
    /// <param name="variables">The script's <c>${NAME}</c> variables.</param>
    /// <param name="timeout">
    /// How long the whole script may take in real time: two minutes unless given, either multiplied by
    /// <see cref="HeadlessPlatform.WaitScaleVariable"/>. Running out names the command the script was waiting on.
    /// </param>
    public static IReadOnlyList<(AutomationStep Step, AutomationReply Reply)> Run(HeadlessPlatform platform, Application app, string scriptPath,
        IReadOnlyDictionary<string, string> variables, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(variables);
        var steps = AutomationScript.Parse(File.ReadAllText(scriptPath), name => variables.GetValueOrDefault(name));
        var folder = Directory.CreateTempSubdirectory("cis-walk-").FullName;
        try
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var server = AutomationServer.Start(app, Path.Combine(folder, "s"));
            var replies = new List<(AutomationStep, AutomationReply)>();
            // The command sent and not yet answered, for a walk that runs out of time to say where it stopped.
            var current = -1;
            var walk = Task.Run(async () =>
            {
                using var client = await AutomationClient.ConnectAsync(server.SocketPath, TimeSpan.FromSeconds(5)).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The automation server didn't take the connection.");
                for (var i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    Volatile.Write(ref current, i);
                    var reply = await client.SendAsync(step.Request).ConfigureAwait(false);
                    lock (replies) replies.Add((step, reply));
                    if (!reply.Ok) return;
                }
            });
            // The condition is checked when work is posted: the walk's end is posted, so it is seen at once.
            _ = walk.ContinueWith(_ => platform.Dispatcher.Post(() => { }), TaskScheduler.Default);
            try
            {
                platform.RunInRealTime(walk, timeout ?? TimeSpan.FromMinutes(2));
            }
            catch (TimeoutException ex)
            {
                var at = Volatile.Read(ref current);
                var where = at < 0
                    ? "it never sent its first command."
                    : $"{at} of {steps.Count} commands were answered, and it was waiting on line {steps[at].Line}: {steps[at]}";
                throw new TimeoutException($"{ex.Message}\n{Path.GetFileName(scriptPath)}: {where}", ex);
            }
            walk.GetAwaiter().GetResult();
            lock (replies)
            {
                if (replies is [.., var (step, reply)] && !reply.Ok)
                    Assert.Fail($"{Path.GetFileName(scriptPath)}:{step.Line}: {step}\n{reply.Error}");
                return replies.ToList();
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
