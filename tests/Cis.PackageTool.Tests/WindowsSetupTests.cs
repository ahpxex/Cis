using System.Buffers.Binary;
using System.IO.Compression;
using Cis.Platform.Windows;

namespace Cis.PackageTool.Tests;

public sealed class WindowsSetupTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private string Make(params (string, string?)[] values) =>
        Tool.Build(_app.Describe("win-x64", [("formats", "setup"), .. values]), new FakeRunner(), _ => { }).Single();

    [Fact]
    public void The_installer_is_the_apps_executable_with_its_folder_behind_it()
    {
        _ = _app.ForWindows();
        var setup = File.ReadAllBytes(Make());

        Assert.True(setup.AsSpan().StartsWith(TestApp.Pe(0x800)));
        var payload = SetupPayload.Find(new MemoryStream(setup)) ?? throw new InvalidOperationException("There is no payload.");
        Assert.Equal(1024, payload.Offset);
        // A signature starts on eight bytes: the footer ends there, so signing pads nothing between.
        Assert.Equal(0, setup.Length % 8);
        using var zip = new ZipArchive(new MemoryStream(setup, (int)payload.Offset, (int)payload.Length));
        Assert.Equal(["Cis Notes/Help/Read me.txt", "Cis Notes/Notes.exe", "Cis Notes/cis-app.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(setup.AsSpan((int)payload.Offset, (int)payload.Length)), payload.Sha256.ToArray());
    }

    [Fact]
    public void The_payload_is_found_before_the_signature_added_after_it()
    {
        _ = _app.ForWindows();
        var setup = new MemoryStream();
        setup.Write(File.ReadAllBytes(Make()));
        var whole = SetupPayload.Find(setup);
        // What signtool does: the certificate behind the file, and its place in the security directory.
        var (entry, _, _) = SetupPayload.Signature(setup);
        var end = setup.Length;
        setup.Position = end;
        setup.Write(new byte[1000]);
        var place = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(place, (int)end);
        BinaryPrimitives.WriteInt32LittleEndian(place.AsSpan(4), 1000);
        setup.Position = entry;
        setup.Write(place);

        var found = SetupPayload.Find(setup) ?? throw new InvalidOperationException("There is no payload.");
        Assert.Equal((whole!.Value.Offset, whole.Value.Length), (found.Offset, found.Length));

        // Made from a signed program, the installer starts without the signature, which was of the program alone.
        var again = new MemoryStream();
        again.Write(setup.ToArray());
        _ = SetupPayload.Append(again, new MemoryStream([1, 2, 3]));
        Assert.Equal((0, 0), (SetupPayload.Signature(again).Offset, SetupPayload.Signature(again).Length));
    }

    [Fact]
    public void A_program_that_was_cut_short_or_has_no_payload_has_none()
    {
        _ = _app.ForWindows();
        var setup = File.ReadAllBytes(Make());
        Assert.Null(SetupPayload.Find(new MemoryStream(setup[..^100])));
        Assert.Null(SetupPayload.Find(new MemoryStream(TestApp.Pe(0x800))));
        _ = Assert.Throws<InvalidDataException>(() => SetupPayload.Find(new MemoryStream("not a program"u8.ToArray())));
        // A footer that names a place outside the file.
        BinaryPrimitives.WriteInt64LittleEndian(setup.AsSpan(setup.Length - 64 + 24), long.MaxValue);
        _ = Assert.Throws<InvalidDataException>(() => SetupPayload.Find(new MemoryStream(setup)));
    }

    [Theory]
    [InlineData(0x800, true, 0x800)]
    [InlineData(0, true, 0)]
    [InlineData(-1, true, 0)]
    [InlineData(0x800, false, 0x800)]
    public void Where_a_programs_imports_are_looked_for_is_read_from_its_load_configuration(int flags, bool wide, int read) =>
        Assert.Equal(read, WindowsSetup.DependentLoadFlags(_app.Write("a.exe", TestApp.Pe(flags, wide))));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void No_installer_is_made_of_a_program_that_would_load_a_library_from_beside_it(int flags)
    {
        _ = _app.ForWindows(flags);
        Assert.Contains("would load libraries from there", Assert.Throws<PackageException>(() => Make()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void No_installer_is_made_of_a_program_that_needs_the_files_beside_it()
    {
        _ = _app.ForWindows();
        _ = _app.Write("Notes.dll", TestApp.Pe(0));
        Assert.Contains("PublishAot", Assert.Throws<PackageException>(() => Make()).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The executable the build machine made: that Cis.targets passes the linker its flags can only be read from a real
    /// one, so CI names the one it published (CIS_PUBLISHED_WINDOWS_APP). Its imports come from the system's folder, and
    /// the libraries that pass calls on to others, which the flag doesn't reach, aren't among those loaded as it starts.
    /// </summary>
    [Fact]
    public void A_published_executable_loads_nothing_from_beside_it_as_it_starts()
    {
        if (Environment.GetEnvironmentVariable("CIS_PUBLISHED_WINDOWS_APP") is not { Length: > 0 } program) { Assert.Skip("CIS_PUBLISHED_WINDOWS_APP names no executable published for Windows."); return; }
        Assert.Equal(WindowsSetup.SearchSystem32, WindowsSetup.DependentLoadFlags(program));
        var imports = WindowsSetup.Imports(program);
        Assert.Contains("KERNEL32.dll", imports, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(imports.Intersect(WindowsSetup.Forwarding, StringComparer.OrdinalIgnoreCase));
    }
}
