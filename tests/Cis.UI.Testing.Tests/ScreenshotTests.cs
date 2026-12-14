using Cis.Graphics;
using Cis.Platform;
using static Cis.UI.Testing.Expectations;
using Path = System.IO.Path;

namespace Cis.UI.Testing.Tests;

/// <summary>Screenshots compared with baselines beside the test's source, written out when they differ, accepted on request.</summary>
public sealed class ScreenshotTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-screenshot-tests-");

    public void Dispose() => _folder.Delete(recursive: true);

    /// <summary>A test source file in the temporary folder, so baselines go in its <c>Snapshots</c> folder.</summary>
    private string Source => Path.Combine(_folder.FullName, "FakeTests.cs");

    private string Snapshots => Path.Combine(_folder.FullName, "Snapshots");

    private string In(string file) => Path.Combine(Snapshots, file);

    [Fact]
    public void Without_a_baseline_it_fails_with_what_was_drawn_and_updating_accepts_it()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());

        var failure = Assert.Throws<ExpectationException>(() => Expect(ui).ToMatchScreenshot("counter", callerFile: Source));
        Assert.StartsWith("There is no baseline for the screenshot \"counter\".", failure.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(In("counter.actual.png")));
        Assert.False(File.Exists(In("counter.png")));

        Screenshots.Match(Snapshots, "counter", ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, 1, update: true);
        Expect(ui).ToMatchScreenshot("counter", callerFile: Source);

        Assert.True(File.Exists(In("counter.png")));
        Assert.False(File.Exists(In("counter.actual.png")));
    }

    [Fact]
    public void A_difference_writes_what_was_drawn_and_where_it_differs_until_accepted()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());
        Screenshots.Match(Snapshots, "counter", ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, 1, update: true);
        var before = File.ReadAllBytes(In("counter.png"));
        ui.GetByRole(AccessibilityRole.Button, "Add").Click();

        var failure = Assert.Throws<ExpectationException>(() => Expect(ui).ToMatchScreenshot("counter", callerFile: Source));

        Assert.StartsWith("The screenshot \"counter\" differs from its baseline: ", failure.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(In("counter.actual.png")));
        Assert.True(File.Exists(In("counter.diff.png")));
        Assert.Equal(before, File.ReadAllBytes(In("counter.png")));

        Screenshots.Match(Snapshots, "counter", ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, 1, update: true);
        Expect(ui).ToMatchScreenshot("counter", callerFile: Source);
        Assert.NotEqual(before, File.ReadAllBytes(In("counter.png")));
        Assert.False(File.Exists(In("counter.actual.png")));
        Assert.False(File.Exists(In("counter.diff.png")));
    }

    [Fact]
    public void A_locators_screenshot_is_its_node_alone()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());
        var add = ui.GetByRole(AccessibilityRole.Button, "Add");

        Assert.Throws<ExpectationException>(() => Expect(add).ToMatchScreenshot("add", callerFile: Source));

        var shot = PngDecoder.Decode(File.ReadAllBytes(In("add.actual.png")));
        var bounds = add.Node.Bounds;
        var scale = ui.View.Metrics.Scale;
        Assert.InRange(shot.Width, (int)(bounds.Width * scale), (int)Math.Ceiling(bounds.Width * scale) + 1);
        Assert.InRange(shot.Height, (int)(bounds.Height * scale), (int)Math.Ceiling(bounds.Height * scale) + 1);
    }
}
