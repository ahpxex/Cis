using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;
using static Cis.UI.Testing.Expectations;

[assembly: CisSessions]

namespace Cis.Counter.Tests;

/// <summary>
/// The counter launched on the headless platform in the repository's test fonts, every frame checked (damage against a
/// full redraw, the scene before left alone, every accessibility change told, the layout), and used as its user uses
/// it: through what assistive technology reads and the view's input. Written as end-to-end tests are written for any
/// Cis app: a session (<see cref="AppSession"/>), locators, and expectations that wait.
/// </summary>
public sealed class CounterTests
{
    private static AppSession Launch(ColorScheme colorScheme = ColorScheme.Light, TraceMode? trace = null) =>
        AppSession.Launch(new CounterApp(), new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions { ColorScheme = colorScheme }),
            Trace = trace,
        });

    /// <summary>The count shown: the one text that is a number.</summary>
    private static Locator Count(AppSession ui, string count) => ui.GetByText(count);

    [Fact]
    public void The_buttons_count_up_and_down_by_the_step_chosen_and_reset_goes_back_to_none()
    {
        using var ui = Launch();
        var increase = ui.GetByRole(AccessibilityRole.Button, "Increase");
        var decrease = ui.GetByRole(AccessibilityRole.Button, "Decrease");
        var reset = ui.GetByRole(AccessibilityRole.Button, "Reset");
        var step = ui.GetByRole(AccessibilityRole.PopUpButton, "Step");
        Expect(Count(ui, "0")).ToBeVisible();
        Expect(reset).ToBeDisabled();

        increase.Click();
        increase.Click();
        Expect(Count(ui, "2")).ToBeVisible();
        Expect(reset).ToBeEnabled();

        step.SelectOption("100");
        Expect(step).ToHaveValue("100");
        increase.Click();
        Expect(Count(ui, "102")).ToBeVisible();
        decrease.Click();
        decrease.Click();
        Expect(Count(ui, "-98")).ToBeVisible();

        reset.Click();
        Expect(Count(ui, "0")).ToBeVisible();
        Expect(reset).ToBeDisabled();
        // The step chosen stays.
        Expect(step).ToHaveValue("100");
    }

    [Fact]
    public void Every_control_is_named_and_reached_with_Tab_in_order()
    {
        using var ui = Launch();
        var controls = ui.Driver.Nodes().Where(n => n.Role is AccessibilityRole.Button or AccessibilityRole.PopUpButton);
        Assert.Equal(["Decrease", "Increase", "Step", "Reset"], controls.Select(n => n.Label));

        // Reset is disabled, so Tab passes it by.
        var reached = new List<string?>();
        for (var i = 0; i < 3; i++)
        {
            ui.Press(Key.Tab);
            reached.Add(ui.Focused?.Label);
        }
        Assert.Equal(["Decrease", "Increase", "Step"], reached);
    }

    [Fact]
    public void It_shows_its_icon_while_it_runs_and_its_icon_files_read_as_macOS_reads_them()
    {
        using var ui = Launch();
        var icon = Assert.IsType<Graphics.Bitmap>(ui.Platform.ApplicationIcon);
        var png = Path.Combine(AppContext.BaseDirectory, "AppIcon.png");
        Assert.Equal(Graphics.PngDecoder.Decode(File.ReadAllBytes(png)).Pixels.ToArray(), icon.Pixels.ToArray());
        AppIconFiles.Check(Path.Combine(AppContext.BaseDirectory, "AppIcon.icns"), png);
    }

    [Fact]
    public void Its_icon_file_for_Windows_reads_as_Windows_reads_it() => AppIconFiles.CheckIco(Path.Combine(AppContext.BaseDirectory, "AppIcon.ico"));

    /// <summary>
    /// The app published for Windows with NativeAOT (each executable CIS_WINDOWS_EXECUTABLES names, separated by ';',
    /// which CI sets after publishing it for x64 and Arm64) carries its icon, as the shell extracts it, and the
    /// framework's application manifest as it is written (Cis.targets): neither is lost on the way from the managed
    /// assembly to the native executable. It is a windowed program, opening no console window, and the publish wrote
    /// the app's folder beside it, which describes the app (cis-app.json) as its updates and uninstall read it.
    /// </summary>
    [Fact]
    public void Its_Windows_executables_carry_its_icon_and_the_frameworks_manifest()
    {
        var executables = Environment.GetEnvironmentVariable("CIS_WINDOWS_EXECUTABLES");
        if (string.IsNullOrEmpty(executables)) Assert.Skip("CIS_WINDOWS_EXECUTABLES names no executable published for Windows.");
        var manifest = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Cis.app.manifest"));
        foreach (var executable in executables.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(File.Exists(executable), $"{executable} was published");
            AppIconFiles.CheckExecutableIcon(executable, Path.Combine(AppContext.BaseDirectory, "AppIcon.ico"));
            Assert.Equal(manifest.Trim(), AppIconFiles.ExecutableManifest(executable)?.TrimStart('\uFEFF').Trim());
            Assert.Equal(2, AppIconFiles.ExecutableSubsystem(executable));
            var folder = Path.Combine(Path.GetDirectoryName(executable)!, "Cis Counter");
            Assert.True(File.Exists(Path.Combine(folder, "Cis.Counter.exe")), $"{folder} holds the app");
            Assert.Matches("""^\{"identifier":"io\.github\.ahpxex\.cis\.counter","name":"Cis Counter","version":"[0-9]+(\.[0-9]+){0,2}","executable":"Cis\.Counter\.exe"\}$""",
                File.ReadAllText(Path.Combine(folder, "cis-app.json")).Trim());
        }
    }

    [Fact]
    public void The_walk_script_runs_through_the_automation_server()
    {
        using var ui = Launch();
        var output = Directory.CreateTempSubdirectory("cis-counter-walk-").FullName;
        try
        {
            var replies = ui.RunScript(Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"), new Dictionary<string, string> { ["OUT"] = output });
            Assert.Equal("close", replies[^1].Step.Words[0]);
            ui.WaitUntil(() => ui.View.IsClosed);
            Assert.Equal(3, Directory.GetFiles(output, "*.png").Length);
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    [Fact]
    public void A_walk_that_runs_out_of_time_says_which_command_it_was_waiting_on()
    {
        using var ui = Launch(trace: TraceMode.Off);
        var script = Path.GetTempFileName();
        try
        {
            // The second command waits ten seconds for what never shows; the walk has a fraction of that.
            File.WriteAllText(script, "wait label=0 role=Text\nwait label=never role=Text timeout=10\n");
            var timeout = Assert.Throws<ExpectationException>(() => ui.RunScript(script, timeout: TimeSpan.FromMilliseconds(500)));
            Assert.EndsWith($"{Path.GetFileName(script)}: 1 of 2 commands were answered, and it was waiting on line 2: wait label=never role=Text timeout=10",
                timeout.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void It_looks_right_in_light_and_dark_with_the_steps_open(ColorScheme scheme)
    {
        using var ui = Launch(scheme);
        ui.GetByRole(AccessibilityRole.Button, "Increase").Click();
        ui.GetByRole(AccessibilityRole.PopUpButton, "Step").Click();
        Expect(ui).ToMatchScreenshot($"counter-{scheme.ToString().ToLowerInvariant()}");
    }
}
