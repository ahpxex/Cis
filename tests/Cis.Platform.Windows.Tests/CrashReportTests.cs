using System.Text;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// What crash reports and DevTools need of Windows outside a run: the app's identity, its logs folder, Windows Error
/// Reporting's own report of a run (found by what it names and its time, in folders of the test's), and bringing a
/// process's window forward.
/// </summary>
public sealed class CrashReportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-wer-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A report as Windows wrote one for a .NET process that failed fast (abridged: it lists much more).</summary>
    private static string Report(string eventType, string? appPath, string? nsAppName)
    {
        var text = new StringBuilder();
        text.Append("Version=1\r\n");
        text.Append("EventType=").Append(eventType).Append("\r\n");
        text.Append("EventTime=134420535148630739\r\nReportType=2\r\nConsent=1\r\n");
        if (nsAppName is not null) text.Append("NsAppName=").Append(nsAppName).Append("\r\n");
        text.Append("OriginalFilename=PowerShell.EXE\r\nIsFatal=1\r\n");
        text.Append("Sig[0].Name=Problem Signature 01\r\nSig[0].Value=powershell.exe\r\n");
        text.Append("FriendlyEventName=Stopped working\r\nAppName=Windows PowerShell\r\n");
        if (appPath is not null) text.Append("AppPath=").Append(appPath).Append("\r\n");
        return text.ToString();
    }

    [Theory]
    [InlineData("CLR20r3", @"C:\Program Files\dotnet\dotnet.exe", "dotnet.exe", true)]
    [InlineData("APPCRASH", @"C:\Apps\Cis Todo\Cis.Todo.exe", null, false)]
    [InlineData("APPCRASH", @"C:\Program Files\dotnet\DOTNET.EXE", null, true)]
    [InlineData("BEX64", null, "dotnet.exe", true)]
    [InlineData("MoAppCrash", @"C:\Program Files\dotnet\dotnet.exe", null, true)]
    // A hang is a report of a process that went on, or was ended by the user.
    [InlineData("AppHangB1", @"C:\Program Files\dotnet\dotnet.exe", "dotnet.exe", false)]
    // The path is what names it: the short name is of the package's app, where there is one.
    [InlineData("APPCRASH", @"C:\Tools\dotnet-helper.exe", "dotnet.exe", false)]
    [InlineData("APPCRASH", null, null, false)]
    public void A_report_tells_of_a_crash_of_the_process_it_names(string eventType, string? appPath, string? nsAppName, bool isCrash) =>
        Assert.Equal(isCrash, WinPlatform.IsCrashReportOf(Report(eventType, appPath, nsAppName), "dotnet.exe"));

    [Fact]
    public void The_newest_report_of_the_process_written_since_the_run_started_is_found()
    {
        var archive = System.IO.Path.Combine(_folder, "ReportArchive");
        var queue = System.IO.Path.Combine(_folder, "ReportQueue");
        var started = new DateTimeOffset(2026, 12, 18, 3, 0, 0, TimeSpan.Zero);
        var count = 0;
        string Write(string folder, string report, DateTimeOffset written)
        {
            // Named as Windows names them: the event, the process cut short, hashes and the report's id.
            var directory = System.IO.Path.Combine(folder, $"AppCrash_dotnet.exe_{++count:x40}_ad921f21_{Guid.NewGuid()}");
            Directory.CreateDirectory(directory);
            var path = System.IO.Path.Combine(directory, "Report.wer");
            File.WriteAllText(path, report, Encoding.Unicode);
            File.SetLastWriteTimeUtc(path, written.UtcDateTime);
            return path;
        }
        var dotnet = Report("CLR20r3", @"C:\Program Files\dotnet\dotnet.exe", "dotnet.exe");
        Write(archive, dotnet, started.AddMinutes(-1));
        Write(archive, Report("CLR20r3", @"C:\Apps\Other.exe", "Other.exe"), started.AddMinutes(1));
        Write(queue, Report("AppHangB1", @"C:\Program Files\dotnet\dotnet.exe", "dotnet.exe"), started.AddMinutes(2));
        Directory.CreateDirectory(System.IO.Path.Combine(archive, "NoReport"));
        string[] folders = [archive, queue, System.IO.Path.Combine(_folder, "missing")];
        Assert.Null(WinPlatform.FindCrashLog(folders, "dotnet.exe", started));

        // The report of a run before, written a moment after this one started, and this run's own, still queued.
        Write(archive, dotnet, started.AddSeconds(1));
        var own = Write(queue, dotnet, started.AddMinutes(10));
        Assert.Equal(own, WinPlatform.FindCrashLog(folders, "dotnet.exe", started));
        Assert.Null(WinPlatform.FindCrashLog(folders, "dotnet.exe", started.AddMinutes(11)));
    }

    [Fact]
    public void The_logs_folder_is_in_local_app_data_named_for_the_app()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(System.IO.Path.Combine(local, "Cis Todo", "Logs"), WinPlatform.LogsFolder("Cis Todo"));
        Assert.Equal(System.IO.Path.Combine(local, "A-B-C-D", "Logs"), WinPlatform.LogsFolder("A/B:C\\D"));
        Assert.Equal(System.IO.Path.Combine(local, "App", "Logs"), WinPlatform.LogsFolder(".."));
        Assert.Equal(System.IO.Path.Combine(local, "Cis", "Logs"), WinPlatform.LogsFolder("Cis. "));
    }

    [Fact]
    public void The_identity_is_the_apps_with_no_identifier_yet()
    {
        var identity = WinPlatform.Identity;
        Assert.False(string.IsNullOrWhiteSpace(identity.Name));
        Assert.Null(identity.Identifier);
    }

    [Fact]
    public void A_process_with_no_window_up_is_not_brought_forward_yet()
    {
        // The test process has made no window; nor has a process that doesn't exist.
        Assert.False(WinPlatform.ActivateProcess(Environment.ProcessId));
        Assert.False(WinPlatform.ActivateProcess(int.MaxValue - 3));
    }
}
