namespace Cis.Desktop.Tests;

/// <summary>
/// A folder of the user's alone (mode 700) under <c>/tmp</c>, deleted when disposed: short, so that sockets in it keep
/// within a socket path's limit (macOS's own temporary folder is already some 50 bytes long).
/// </summary>
internal sealed class ShortFolder : IDisposable
{
    public ShortFolder()
    {
        Path = System.IO.Path.Combine("/tmp", "cisd-" + Guid.NewGuid().ToString("N")[..8]);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Path);
        else Directory.CreateDirectory(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public string Path { get; }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
