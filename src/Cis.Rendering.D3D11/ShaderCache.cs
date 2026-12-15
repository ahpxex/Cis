using System.Security.Cryptography;
using System.Text;

namespace Cis.Rendering.D3D11;

/// <summary>
/// Compiled shader code kept on disk, so that only an app's first start on a machine, or the first after the shaders or
/// the system's compiler change, waits for the compiler (about two seconds for the pixel shader on CI's machines).
/// </summary>
/// <remarks>
/// <para>
/// A file is named by the SHA-256 of everything the code depends on: the source, entry point, profile, flags and the
/// compiler's identity (<see cref="Interop.Windows.D3DCompiler.Identity"/>). It holds a header, the SHA-256 of the code
/// and the code; one whose header or hash doesn't match (cut short, damaged) is compiled again and replaced. Files are
/// written whole under another name and then moved into place, so a reader never sees half of one, and two processes
/// writing the same file write the same bytes.
/// </para>
/// <para>
/// The folder is the user's local application data, shared by every Cis app of the user: the names keep their code
/// apart, and code they share is compiled once. It holds at most <see cref="MaxFiles"/> files, the oldest written
/// going first. The cache is an optimization: a folder that can't be read or written means compiling, never failing.
/// </para>
/// </remarks>
internal sealed class ShaderCache(string directory)
{
    /// <summary>The most files kept: each Cis version's shaders, for the several apps a user may have.</summary>
    public const int MaxFiles = 64;

    private static ReadOnlySpan<byte> Magic => "CISDXBC1"u8;

    private const int HeaderLength = 8 + 32;

    /// <summary>The folder files are kept in.</summary>
    public string Directory { get; } = directory;

    /// <summary>The cache in the user's local application data, or null where the system names no such folder.</summary>
    public static ShaderCache? ForUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return string.IsNullOrEmpty(local) ? null : new ShaderCache(System.IO.Path.Combine(local, "Cis", "Shaders"));
    }

    /// <summary>The name of the file that keeps the code compiled from these inputs.</summary>
    public static string FileName(string source, string entry, string profile, uint flags, string compiler)
    {
        var key = Encoding.UTF8.GetBytes($"Cis shader cache 1\n{compiler}\n{entry}\n{profile}\n{flags:X8}\n{source}");
        return Convert.ToHexStringLower(SHA256.HashData(key)) + ".dxbc";
    }

    /// <summary>
    /// The code kept under <paramref name="name"/>, or what <paramref name="compile"/> gives, which is then kept;
    /// <paramref name="kept"/> tells which it was.
    /// </summary>
    public byte[] Get(string name, Func<byte[]> compile, out bool kept)
    {
        ArgumentNullException.ThrowIfNull(compile);
        var path = System.IO.Path.Combine(Directory, name);
        var code = TryRead(path);
        kept = code is not null;
        if (code is not null) return code;
        code = compile();
        TryWrite(path, code);
        return code;
    }

    private static byte[]? TryRead(string path)
    {
        byte[] file;
        try
        {
            file = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (file.Length <= HeaderLength || !file.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return null;
        var code = file.AsSpan(HeaderLength);
        return SHA256.HashData(code).AsSpan().SequenceEqual(file.AsSpan(Magic.Length, 32)) ? code.ToArray() : null;
    }

    private void TryWrite(string path, byte[] code)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var file = new byte[HeaderLength + code.Length];
            Magic.CopyTo(file);
            SHA256.HashData(code, file.AsSpan(Magic.Length, 32));
            code.CopyTo(file.AsSpan(HeaderLength));
            File.WriteAllBytes(temporary, file);
            File.Move(temporary, path, overwrite: true);
            KeepNewest();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                // Left for the next write's tidying, which takes every file but the newest.
            }
        }
    }

    /// <summary>Deletes all but the <see cref="MaxFiles"/> files written last.</summary>
    private void KeepNewest()
    {
        var files = new DirectoryInfo(Directory).GetFiles();
        if (files.Length <= MaxFiles) return;
        Array.Sort(files, static (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        foreach (var file in files.AsSpan(MaxFiles))
        {
            try
            {
                file.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Another process has it open, or it went already.
            }
        }
    }
}
