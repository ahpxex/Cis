using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;

namespace Cis.Counter.Tests;

/// <summary>
/// The counter launched on the headless platform in the repository's test fonts, every frame checked (damage against a
/// full redraw, the scene before left alone, every accessibility change told, the layout), and used as its user uses
/// it: through what assistive technology reads and the view's input.
/// </summary>
public sealed class CounterTests
{
    private sealed class Harness : IDisposable
    {
        public Harness(ColorScheme colorScheme = ColorScheme.Light)
        {
            Platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions
            {
                ColorScheme = colorScheme,
                CheckDamage = true,
                CheckSceneLifetime = true,
                CheckAccessibility = true,
            }));
            App = new CounterApp();
            Platform.Launch(App);
            View = Platform.Views[^1];
            View.SetFocus(true);
            Session = new WindowSession(Platform, View, App.MainWindow!, FramePacing.SameTime, auditLayout: true);
            Session.Frames();
        }

        public HeadlessPlatform Platform { get; }

        public CounterApp App { get; }

        public HeadlessView View { get; }

        public WindowSession Session { get; }

        public WindowDriver Driver => Session.Driver;

        public void Click(string label, AccessibilityRole? role = null)
        {
            Driver.Click(label, role);
            Session.Frames();
        }

        /// <summary>The count shown: the one text that is a number.</summary>
        public string Count => Driver.Labels(AccessibilityRole.Text).Single(l => l is not null && l.Any(char.IsDigit))!;

        public bool IsEnabled(string label) => !Driver.Find(label, AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled);

        public void Dispose()
        {
            if (!View.IsClosed) App.MainWindow!.Close();
        }
    }

    [Fact]
    public void The_buttons_count_up_and_down_by_the_step_chosen_and_reset_goes_back_to_none()
    {
        using var ui = new Harness();
        Assert.Equal("0", ui.Count);
        Assert.False(ui.IsEnabled("Reset"));

        ui.Click("Increase");
        ui.Click("Increase");
        Assert.Equal("2", ui.Count);
        Assert.True(ui.IsEnabled("Reset"));

        ui.Click("Step", AccessibilityRole.PopUpButton);
        ui.Click("100", AccessibilityRole.MenuItem);
        Assert.Equal("100", ui.Driver.Find("Step", AccessibilityRole.PopUpButton).Value);
        ui.Click("Increase");
        Assert.Equal("102", ui.Count);
        ui.Click("Decrease");
        ui.Click("Decrease");
        Assert.Equal("-98", ui.Count);

        ui.Click("Reset");
        Assert.Equal("0", ui.Count);
        Assert.False(ui.IsEnabled("Reset"));
        // The step chosen stays.
        Assert.Equal("100", ui.Driver.Find("Step", AccessibilityRole.PopUpButton).Value);
    }

    [Fact]
    public void Every_control_is_named_and_reached_with_Tab_in_order()
    {
        using var ui = new Harness();
        var roles = ui.Driver.Nodes().Where(n => n.Role is AccessibilityRole.Button or AccessibilityRole.PopUpButton).ToList();
        Assert.Equal(["Decrease", "Increase", "Step", "Reset"], roles.Select(n => n.Label));

        // Reset is disabled, so Tab passes it by.
        var reached = new List<string?>();
        for (var i = 0; i < 3; i++)
        {
            ui.Driver.Press(Key.Tab);
            ui.Session.Frames();
            reached.Add(ui.Driver.Find(n => n.States.HasFlag(AccessibilityStates.Focused), "focused").Label);
        }
        Assert.Equal(["Decrease", "Increase", "Step"], reached);
    }

    [Fact]
    public void It_shows_its_icon_while_it_runs_and_its_icon_files_read_as_macOS_reads_them()
    {
        using var ui = new Harness();
        var icon = Assert.IsType<Graphics.Bitmap>(ui.Platform.ApplicationIcon);
        var png = Path.Combine(AppContext.BaseDirectory, "AppIcon.png");
        Assert.Equal(Graphics.PngDecoder.Decode(File.ReadAllBytes(png)).Pixels.ToArray(), icon.Pixels.ToArray());
        AppIconFiles.Check(Path.Combine(AppContext.BaseDirectory, "AppIcon.icns"), png);
    }

    [Fact]
    public void The_walk_script_runs_through_the_automation_server()
    {
        using var ui = new Harness();
        var output = Directory.CreateTempSubdirectory("cis-counter-walk-").FullName;
        try
        {
            var replies = AutomationWalk.Run(ui.Platform, ui.App, Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"),
                new Dictionary<string, string> { ["OUT"] = output });
            Assert.Equal("close", replies[^1].Step.Words[0]);
            ui.Platform.RunUntil(() => ui.View.IsClosed);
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
        using var ui = new Harness();
        var script = Path.GetTempFileName();
        try
        {
            // The second command waits ten seconds for what never shows; the walk has a fraction of that.
            File.WriteAllText(script, "wait label=0 role=Text\nwait label=never role=Text timeout=10\n");
            var timeout = Assert.Throws<TimeoutException>(() =>
                AutomationWalk.Run(ui.Platform, ui.App, script, new Dictionary<string, string>(), TimeSpan.FromMilliseconds(500)));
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
        using var ui = new Harness(scheme);
        ui.Click("Increase");
        ui.Click("Step", AccessibilityRole.PopUpButton);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"counter-{scheme.ToString().ToLowerInvariant()}");
    }
}
