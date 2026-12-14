namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// What crash reports need of macOS: the app's identity, its logs folder, and the system's own crash log of a run,
/// found by name and time in a folder of the test's.
/// </summary>
public sealed class CrashReportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-diagnostic-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("Cis Todo-2026-12-15-031738.ips", true)]
    [InlineData("Cis Todo-2026-12-15-031738.0002.ips", true)]
    [InlineData("Cis Todo-2026-12-15-031738.crash", true)]
    [InlineData("Cis Todo-2026-12-15-031738.diag", false)]
    [InlineData("Cis Todo-2026-12-15-031738.ips.tmp", false)]
    [InlineData("Cis Todo-2026-12-15-031738..ips", false)]
    [InlineData("Cis Todo-2026-12-15-031738.x1.ips", false)]
    // Another process whose name begins with this one's.
    [InlineData("Cis Todo-Helper-2026-12-15-031738.ips", false)]
    [InlineData("Cis Todo-9ca2168b07e7b423-2026-12-15-031738.ips", false)]
    [InlineData("Cis Todo 2-2026-12-15-031738.ips", false)]
    [InlineData("Cis Todo-2026-12-15.ips", false)]
    public void A_crash_logs_name_is_the_process_and_a_time(string name, bool isLog) =>
        Assert.Equal(isLog, MacPlatform.IsCrashLogOf(name, "Cis Todo"));

    [Fact]
    public void The_newest_crash_log_of_the_process_written_since_the_run_started_is_found()
    {
        var started = new DateTimeOffset(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);
        string Log(string name, DateTimeOffset written)
        {
            var path = System.IO.Path.Combine(_folder, name);
            File.WriteAllText(path, "{}");
            File.SetLastWriteTimeUtc(path, written.UtcDateTime);
            return path;
        }
        Log("Cis Todo-2026-12-15-025900.ips", started.AddMinutes(-1));
        Log("Cis Todo-Helper-2026-12-15-030100.ips", started.AddMinutes(1));
        Log("Other-2026-12-15-030100.ips", started.AddMinutes(1));
        Assert.Null(MacPlatform.FindCrashLog(_folder, "Cis Todo", started));

        // The log of a run before, written a moment after the run started, and the run's own, written as it ended.
        Log("Cis Todo-2026-12-15-030000.ips", started.AddSeconds(1));
        var own = Log("Cis Todo-2026-12-15-031000.0001.ips", started.AddMinutes(10));
        Assert.Equal(own, MacPlatform.FindCrashLog(_folder, "Cis Todo", started));
        Assert.Null(MacPlatform.FindCrashLog(_folder, "Cis Todo", started.AddMinutes(11)));
        Assert.Null(MacPlatform.FindCrashLog(System.IO.Path.Combine(_folder, "missing"), "Cis Todo", started));
    }

    [Fact]
    public void The_logs_folder_is_in_the_homes_library_named_for_the_app()
    {
        var logs = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs");
        Assert.Equal(System.IO.Path.Combine(logs, "Cis Todo"), MacPlatform.LogsFolder("Cis Todo"));
        Assert.Equal(System.IO.Path.Combine(logs, "A-B-C"), MacPlatform.LogsFolder("A/B:C"));
        Assert.Equal(System.IO.Path.Combine(logs, "App"), MacPlatform.LogsFolder(".."));
    }

    [Fact]
    public void Run_outside_a_bundle_the_app_is_its_process()
    {
        var identity = MacPlatform.Identity;
        // The test host isn't a bundle with a name: it is named for its process, and has no bundle version.
        Assert.False(string.IsNullOrEmpty(identity.Name));
        Assert.Equal(MacPlatform.ApplicationName(), identity.Name);
    }
}
