using System.Diagnostics;
using Cis.Interop.Windows;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// Compiled code is kept on disk and read back instead of compiling again, under a name that changes with anything the
/// code depends on; a damaged file is compiled again and replaced, and the folder stays bounded.
/// </summary>
public sealed class ShaderCacheTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-shader-cache-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Code_compiled_once_is_read_back_by_the_next_process_instead_of_compiling()
    {
        var compiles = 0;
        byte[] Compile()
        {
            compiles++;
            return [1, 2, 3, 4, 5];
        }
        var first = new ShaderCache(_folder.FullName).Get("a.dxbc", Compile, out var kept);
        Assert.False(kept);
        // A new cache over the same folder is the next process.
        var second = new ShaderCache(_folder.FullName).Get("a.dxbc", Compile, out kept);
        Assert.True(kept);
        Assert.Equal(1, compiles);
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("cut short")]
    [InlineData("one byte changed")]
    [InlineData("empty")]
    [InlineData("another format")]
    public void A_damaged_file_is_compiled_again_and_replaced(string damage)
    {
        var cache = new ShaderCache(_folder.FullName);
        byte[] code = [10, 20, 30, 40, 50, 60];
        cache.Get("b.dxbc", () => code, out _);
        var path = System.IO.Path.Combine(_folder.FullName, "b.dxbc");
        var file = File.ReadAllBytes(path);
        file = damage switch
        {
            "cut short" => file[..^2],
            "one byte changed" => [.. file[..^1], (byte)(file[^1] ^ 1)],
            "empty" => [],
            _ => [.. "NOTDXBC!"u8, .. file[8..]],
        };
        File.WriteAllBytes(path, file);

        var compiles = 0;
        var read = new ShaderCache(_folder.FullName).Get("b.dxbc", () =>
        {
            compiles++;
            return code;
        }, out var kept);
        Assert.False(kept);
        Assert.Equal(1, compiles);
        Assert.Equal(code, read);
        new ShaderCache(_folder.FullName).Get("b.dxbc", () => throw new InvalidOperationException("Compiled again."), out kept);
        Assert.True(kept);
    }

    [Fact]
    public void Anything_the_code_depends_on_names_another_file()
    {
        var name = ShaderCache.FileName("source", "main", "ps_5_0", 1, "compiler 1");
        Assert.EndsWith(".dxbc", name, StringComparison.Ordinal);
        Assert.Equal(name, ShaderCache.FileName("source", "main", "ps_5_0", 1, "compiler 1"));
        string[] others =
        [
            ShaderCache.FileName("source ", "main", "ps_5_0", 1, "compiler 1"),
            ShaderCache.FileName("source", "main2", "ps_5_0", 1, "compiler 1"),
            ShaderCache.FileName("source", "main", "vs_5_0", 1, "compiler 1"),
            ShaderCache.FileName("source", "main", "ps_5_0", 2, "compiler 1"),
            ShaderCache.FileName("source", "main", "ps_5_0", 1, "compiler 2"),
        ];
        Assert.Equal(others.Length + 1, others.Append(name).Distinct().Count());
    }

    [Fact]
    public void The_folder_keeps_only_the_newest_files()
    {
        var cache = new ShaderCache(_folder.FullName);
        var start = DateTime.UtcNow.AddHours(-1);
        for (var i = 0; i < ShaderCache.MaxFiles + 5; i++)
        {
            cache.Get($"{i}.dxbc", () => [(byte)i], out _);
            // Written a second apart, oldest first, whatever the file system's clock resolution.
            File.SetLastWriteTimeUtc(System.IO.Path.Combine(_folder.FullName, $"{i}.dxbc"), start.AddSeconds(i));
        }
        cache.Get("last.dxbc", () => [1], out _);
        var left = _folder.GetFiles().Select(f => f.Name).ToHashSet();
        Assert.Equal(ShaderCache.MaxFiles, left.Count);
        Assert.Contains("last.dxbc", left);
        for (var i = 0; i <= 5; i++) Assert.DoesNotContain($"{i}.dxbc", left);
        Assert.Contains($"{ShaderCache.MaxFiles + 4}.dxbc", left);
    }

    [Fact]
    public void A_folder_that_cannot_be_written_means_compiling_not_failing()
    {
        // A file where the folder should be.
        var blocked = System.IO.Path.Combine(_folder.FullName, "file");
        File.WriteAllBytes(blocked, [0]);
        var cache = new ShaderCache(System.IO.Path.Combine(blocked, "Shaders"));
        var compiles = 0;
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal([7], cache.Get("c.dxbc", () =>
            {
                compiles++;
                return [7];
            }, out var kept));
            Assert.False(kept);
        }
        Assert.Equal(2, compiles);
    }

    [Fact]
    public void A_compiler_that_cannot_be_told_apart_means_compiling_without_keeping()
    {
        Assert.Null(D3D11Device.CompiledShaders.Identify(() => throw new IOException("The file went.")));
        Assert.Null(D3D11Device.CompiledShaders.Identify(() => throw new WindowsException("GetModuleFileNameW failed.", unchecked((int)0x80070005))));
        Assert.Equal("compiler", D3D11Device.CompiledShaders.Identify(() => "compiler"));

        var code = D3D11Device.CompiledShaders.Get(new ShaderCache(_folder.FullName), null, Shaders.VertexEntry, Shaders.VertexProfile, out var kept);
        Assert.NotEmpty(code);
        Assert.False(kept);
        Assert.Empty(_folder.GetFileSystemInfos());
    }

    [Fact]
    public void The_tests_keep_their_code_in_a_folder_of_their_own()
    {
        var folder = Assert.IsType<ShaderCache>(D3D11Device.CompiledShaders.Cache).Directory;
        Assert.StartsWith(System.IO.Path.GetTempPath(), folder, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(ShaderCache.ForUser()?.Directory, folder);
    }

    [Fact]
    public void The_renderers_pixel_shader_read_back_from_disk_takes_a_fraction_of_compiling_it()
    {
        var cache = new ShaderCache(_folder.FullName);
        var compiler = D3DCompiler.Identity();
        TestContext.Current.TestOutputHelper?.WriteLine($"Compiler: {compiler}");
        var started = Stopwatch.GetTimestamp();
        var compiled = D3D11Device.CompiledShaders.Get(cache, compiler, Shaders.PixelEntry, Shaders.PixelProfile, out var kept);
        var compiling = Stopwatch.GetElapsedTime(started);
        Assert.False(kept);
        started = Stopwatch.GetTimestamp();
        var read = D3D11Device.CompiledShaders.Get(new ShaderCache(_folder.FullName), compiler, Shaders.PixelEntry, Shaders.PixelProfile, out kept);
        var reading = Stopwatch.GetElapsedTime(started);
        Assert.True(kept);
        Assert.Equal(compiled, read);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"The pixel shader compiled in {compiling.TotalMilliseconds:F1} ms and was read back in {reading.TotalMilliseconds:F2} ms.");
        Assert.True(reading < compiling / 10, $"Reading back took {reading.TotalMilliseconds:F2} ms, compiling {compiling.TotalMilliseconds:F1} ms.");
    }
}
