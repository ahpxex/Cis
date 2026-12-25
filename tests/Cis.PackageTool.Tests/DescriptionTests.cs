using System.Text;

namespace Cis.PackageTool.Tests;

public sealed class DescriptionTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private AppDescription Read(params string[] lines)
    {
        var path = Path.Combine(_app.Root, "description.txt");
        File.WriteAllLines(path, lines);
        return AppDescription.Read(path);
    }

    private static string Line(string name, string value) => $"{name}={Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}";

    private static readonly string[] s_whole = [Line("name", "Größe; 100% \"$(x)\""), Line("identifier", "org.example.notes"), Line("version", "1.0.0-rc.1+abc"), Line("executable", "Notes.App")];

    [Fact]
    public void Any_character_of_a_value_comes_through()
    {
        var app = Read([.. s_whole, Line("description", "One line\r\n\r\nand more")]);
        Assert.Equal("Größe; 100% \"$(x)\"", app.Name);
        Assert.Equal("One line", app.Summary);
        Assert.Equal("One line\n\nand more", app.Text());
        // What a build adds behind a '+' isn't part of what orders versions.
        Assert.Equal("1.0.0-rc.1", app.Version);
        Assert.Equal("notes.app", app.PackageName);
        Assert.Equal(app.Name, app.Publisher);
    }

    [Theory]
    [InlineData("identifier", "notes", "isn't an app's identifier")]
    [InlineData("identifier", "org.example\n.notes", "isn't an app's identifier")]
    [InlineData("name", "../notes", "can't name the app's folder")]
    [InlineData("name", "..", "can't name the app's folder")]
    [InlineData("version", "one", "isn't a version")]
    [InlineData("version", "1.0.0; rm", "isn't a version")]
    [InlineData("executable", "bin/notes", "isn't an executable's name")]
    [InlineData("package-name", "Notes", "can't name a Linux package")]
    [InlineData("maintainer", "Me\nEssential: yes", "a line break")]
    [InlineData("colour", "red", "doesn't know")]
    public void A_value_that_would_mean_something_else_in_a_package_is_refused(string name, string value, string says)
    {
        using var app = new TestApp();
        Assert.Contains(says, Assert.Throws<PackageException>(() => app.Describe("linux-x64", (name, value))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_that_is_not_a_value_or_is_there_twice_is_refused()
    {
        _ = Assert.Throws<PackageException>(() => Read([.. s_whole, "formats"]));
        _ = Assert.Throws<PackageException>(() => Read([.. s_whole, "formats=%"]));
        _ = Assert.Throws<PackageException>(() => Read([.. s_whole, s_whole[0]]));
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("0.1.0-preview.1", "0.1.0~preview.1")]
    [InlineData("1.0-rc-2.x", "1.0~rc.2.x")]
    public void A_prerelease_sorts_before_its_release(string version, string package) => Assert.Equal(package, PackageTree.PackageVersion(version));

    [Fact]
    public void The_command_line_says_what_is_wrong_with_it_and_a_failure_is_an_error_to_the_build()
    {
        var error = new StringWriter();
        Assert.Equal(2, Tool.Run(["pack"], TextWriter.Null, error));
        Assert.Contains("build DESCRIPTION", error.ToString(), StringComparison.Ordinal);

        error = new StringWriter();
        Assert.Equal(1, Tool.Run(["build", Path.Combine(_app.Root, "missing.txt")], TextWriter.Null, error));
        // The form MSBuild takes for an error.
        Assert.StartsWith("cis-package : error CISPKG : ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_kinds_the_platform_has_are_made_and_an_unknown_one_is_refused()
    {
        _ = _app.ForLinux();
        var made = Tool.Build(_app.Describe("linux-x64", ("formats", "dmg;setup;deb")), new FakeRunner(), _ => { });
        Assert.Equal(["notes_1.2.0_amd64.deb"], made.Select(Path.GetFileName));
        Assert.Empty(Tool.Build(_app.Describe("linux-x64", ("formats", "dmg")), new FakeRunner(), _ => { }));
        var refused = Assert.Throws<PackageException>(() => Tool.Build(_app.Describe("linux-x64", ("formats", "msi")), new FakeRunner(), _ => { }));
        Assert.Contains("'msi'", refused.Message, StringComparison.Ordinal);
    }
}
