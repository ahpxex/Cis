using Cis.UI.Testing;

namespace Cis.DevTools.Tests;

public sealed class WalkTests : IDisposable
{
    private readonly TargetApp _target = new();
    private readonly DevToolsHarness _devTools;

    public WalkTests() => _devTools = new DevToolsHarness(_target.SocketPath);

    public void Dispose()
    {
        _devTools.Dispose();
        _target.Dispose();
    }

    [Fact]
    public void The_walk_script_runs_through_DevTools_automation_server_inspecting_an_app()
    {
        var output = Directory.CreateTempSubdirectory("cis-devtools-walk-").FullName;
        try
        {
            var replies = AutomationWalk.Run(_devTools.Platform, _devTools.App, Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"),
                new Dictionary<string, string> { ["OUT"] = output });

            Assert.Equal("close", replies[^1].Step.Words[0]);
            _devTools.Platform.RunUntil(() => _devTools.View.IsClosed);
            Assert.Equal(6, Directory.GetFiles(output, "*.png").Length);
            // What the walk turned on in the app is off again: flashing, picking, the frames told.
            var inspector = _devTools.Inspector;
            Assert.False(inspector.Flashing.Peek());
            Assert.False(inspector.Picking.Peek());
            Assert.False(inspector.WatchingFrames.Peek());
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }
}
