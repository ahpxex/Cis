namespace Cis.PackageTool.Tests;

/// <summary>What is run to sign and notarize, with the system's programs stood in for: nothing here signs or calls Apple.</summary>
public sealed class SigningTests : IDisposable
{
    private const string Identity = "Developer ID Application: Example (ABCDE12345)";

    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void The_app_is_notarized_and_stapled_before_it_is_packed_and_the_image_signed_after()
    {
        var app = _app.Describe("osx-arm64", ("app", Path.Combine(_app.Root, "Cis Notes.app")), ("sign-identity", Identity), ("notary-profile", "notes"));
        var runner = new FakeRunner(c => c.Contains("submit") ? new CommandResult(0, """{"id":"1","status":"Accepted"}""", "") : null);

        MacSigning.NotarizeApp(app, runner, _ => { });
        MacSigning.SignAndNotarize(app, "Notes.dmg", runner, _ => { });

        var zip = runner.Commands[0][^1];
        Assert.Equal(
        [
            ["/usr/bin/ditto", "-c", "-k", "--keepParent", app.App, zip],
            ["/usr/bin/xcrun", "notarytool", "submit", zip, "--keychain-profile", "notes", "--wait", "--output-format", "json"],
            ["/usr/bin/xcrun", "stapler", "staple", app.App],
            ["/usr/bin/codesign", "--sign", Identity, "--timestamp", "Notes.dmg"],
            ["/usr/bin/xcrun", "notarytool", "submit", "Notes.dmg", "--keychain-profile", "notes", "--wait", "--output-format", "json"],
            ["/usr/bin/xcrun", "stapler", "staple", "Notes.dmg"],
        ], runner.Commands);
        Assert.False(File.Exists(zip));
    }

    [Fact]
    public void Nothing_is_signed_or_sent_when_the_app_names_no_one()
    {
        var runner = new FakeRunner();
        MacSigning.NotarizeApp(_app.Describe("osx-arm64"), runner, _ => { });
        MacSigning.SignAndNotarize(_app.Describe("osx-arm64"), "Notes.dmg", runner, _ => { });
        Assert.Empty(runner.Commands);

        var refused = Assert.Throws<PackageException>(() => MacSigning.NotarizeApp(_app.Describe("osx-arm64", ("notary-profile", "notes")), runner, _ => { }));
        Assert.Contains("CisCodeSignIdentity", refused.Message, StringComparison.Ordinal);
        Assert.Empty(runner.Commands);
    }

    [Theory]
    [InlineData("""{"id":"7","status":"Invalid"}""", 0, "Invalid")]
    [InlineData("no network", 69, "notarytool ended with 69")]
    public void What_Apple_refuses_fails_with_its_reasons_and_is_not_stapled(string answer, int exitCode, string says)
    {
        var app = _app.Describe("osx-arm64", ("sign-identity", Identity), ("notary-profile", "notes"));
        var runner = new FakeRunner(c => c.Contains("submit") ? new CommandResult(exitCode, answer, "") : c.Contains("log") ? new CommandResult(0, "The binary is not signed.", "") : null);
        var refused = Assert.Throws<PackageException>(() => MacSigning.SignAndNotarize(app, "Notes.dmg", runner, _ => { })).Message;
        Assert.Contains(says, refused, StringComparison.Ordinal);
        Assert.Contains(answer.StartsWith('{') ? "The binary is not signed." : answer, refused, StringComparison.Ordinal);
        Assert.DoesNotContain(runner.Commands, c => c.Contains("stapler"));
    }

    [Fact]
    public void A_disk_image_holds_the_app_and_a_link_to_Applications()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("A Mac's disk image is made on a Mac.");
        var app = _app.Describe("osx-x64", ("app", Path.Combine(_app.Root, "Cis Notes.app")));
        string? staged = null;
        var runner = new FakeRunner(c =>
        {
            if (c[0] != "/usr/bin/hdiutil") return null;
            staged = c[c.ToList().IndexOf("-srcfolder") + 1];
            Assert.Equal("/Applications", new FileInfo(Path.Combine(staged, "Applications")).LinkTarget);
            // Its mode becomes the disk's own folder's.
            if (!OperatingSystem.IsWindows()) Assert.Equal(PackageEntry.FolderMode, File.GetUnixFileMode(staged));
            return null;
        });

        var image = DiskImage.Write(app, _app.Output, runner);

        Assert.Equal("Cis-Notes-1.2.0-x64.dmg", Path.GetFileName(image));
        Assert.Equal(["/usr/bin/ditto", app.App, Path.Combine(staged!, "Cis Notes.app")], runner.Commands[0]);
        Assert.Equal(["/usr/bin/hdiutil", "create", "-ov", "-volname", "Cis Notes", "-srcfolder", staged!, "-fs", "HFS+", "-format", "ULFO", image], runner.Commands[1]);
        Assert.False(Directory.Exists(staged));
    }

    [Fact]
    public void Signtool_signs_with_the_certificate_named_and_a_timestamp()
    {
        var runner = new FakeRunner();
        var app = _app.Describe("win-x64", ("sign-thumbprint", "0123456789 ABCDEF0123 456789ABCD EF01234567"));
        Authenticode.Sign(app, @"C:\out\Notes Setup.exe", runner, () => "signtool.exe");
        Assert.Equal(["signtool.exe", "sign", "/sha1", "0123456789ABCDEF0123456789ABCDEF01234567", "/fd", "SHA256", "/tr", "http://timestamp.digicert.com", "/td", "SHA256", @"C:\out\Notes Setup.exe"], Assert.Single(runner.Commands));

        var refused = Assert.Throws<PackageException>(() => Authenticode.Sign(_app.Describe("win-x64", ("sign-thumbprint", "/f key.pfx")), "a.exe", runner, () => "signtool.exe"));
        Assert.Contains("isn't a certificate's thumbprint", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_signing_command_is_split_without_a_shell_and_given_the_file()
    {
        var runner = new FakeRunner();
        var app = _app.Describe("win-x64", ("sign-command", "\"/opt/My Tools/sign\"  --name \"$(whoami) & x\" --in=%1"));
        Authenticode.Sign(app, "/out/a b.exe", runner, () => throw new InvalidOperationException());
        Assert.Equal(["/opt/My Tools/sign", "--name", "$(whoami) & x", "--in=/out/a b.exe"], Assert.Single(runner.Commands));

        foreach (var wrong in (string[])["sign --in", "\"sign %1", "%1"])
        {
            _ = Assert.Throws<PackageException>(() => Authenticode.Sign(_app.Describe("win-x64", ("sign-command", wrong)), "a.exe", runner, () => ""));
        }
    }

    [Fact]
    public void Every_program_of_a_Windows_app_is_signed_before_it_is_packed_and_the_installer_after()
    {
        _ = _app.ForWindows();
        _ = _app.Write("own.dll", TestApp.Pe(0));
        // Signed already, as the runtime's libraries are by Microsoft: its security directory names a signature.
        var signed = TestApp.Pe(0);
        signed[88 + 112 + 32 + 1] = 4;
        _ = _app.Write("theirs.dll", signed);

        var runner = new FakeRunner();
        var made = Tool.Build(_app.Describe("win-x64", ("formats", "setup"), ("sign-command", "sign %1")), runner, _ => { });

        Assert.Equal(["Cis-Notes-1.2.0-x64-Setup.exe"], made.Select(Path.GetFileName));
        Assert.Equal(["Notes.exe", "own.dll", "Cis-Notes-1.2.0-x64-Setup.exe"], runner.Commands.Select(c => Path.GetFileName(c[1])));
        Assert.Equal(made.Select(Path.GetFileName), Directory.EnumerateFiles(_app.Output).Select(Path.GetFileName));
    }
}
