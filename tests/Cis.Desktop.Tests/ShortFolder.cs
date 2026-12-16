using Cis.UI.Automation;

namespace Cis.Desktop.Tests;

/// <summary>
/// A folder of the user's alone (<see cref="PrivateFolder.TryCreate"/>), deleted when disposed. On Unix it is under
/// <c>/tmp</c>, short, so that sockets in it keep within a socket path's limit (macOS's own temporary folder is already
/// some 50 bytes long); on Windows, where a channel is a pipe whose name doesn't grow with the path, it is in the
/// temporary folder.
/// </summary>
internal sealed class ShortFolder : IDisposable
{
    public ShortFolder()
    {
        var parent = OperatingSystem.IsWindows() ? System.IO.Path.GetTempPath() : "/tmp";
        Path = System.IO.Path.Combine(parent, "cisd-" + Guid.NewGuid().ToString("N")[..8]);
        if (!PrivateFolder.TryCreate(Path, out var problem)) throw new InvalidOperationException(problem);
    }

    public string Path { get; }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
