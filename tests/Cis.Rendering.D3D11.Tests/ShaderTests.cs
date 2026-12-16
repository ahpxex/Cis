using System.Diagnostics;
using System.Runtime.InteropServices;
using Cis.Interop.Windows;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// The HLSL compiles with the system's compiler, strictly and with warnings as errors, and the C# mirrors of its
/// structs match the layout the compiler chose, read back through its reflection of the compiled code. Neither needs a
/// device, only <c>d3dcompiler_47.dll</c>.
/// </summary>
public sealed unsafe class ShaderTests
{
    // D3D_SHADER_VARIABLE_TYPE.
    private const uint Int = 2;
    private const uint Float = 3;
    private const uint UInt = 19;

    [Fact]
    public void Both_entry_points_compile_with_warnings_as_errors()
    {
        var started = Stopwatch.GetTimestamp();
        var vertex = D3DCompiler.Compile(Shaders.Source, Shaders.VertexEntry, Shaders.VertexProfile);
        var vertexTime = Stopwatch.GetElapsedTime(started);
        started = Stopwatch.GetTimestamp();
        var pixel = D3DCompiler.Compile(Shaders.Source, Shaders.PixelEntry, Shaders.PixelProfile);
        var pixelTime = Stopwatch.GetElapsedTime(started);
        // Counted in the first frame's budget (roadmap 2.1): told, to decide whether compiled code is kept on disk.
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Compiling took {vertexTime.TotalMilliseconds:F1} ms ({Shaders.VertexProfile}) and {pixelTime.TotalMilliseconds:F1} ms ({Shaders.PixelProfile}); " +
            $"{vertex->GetBufferSize()} and {pixel->GetBufferSize()} bytes of code.");
        try
        {
            Assert.True(vertex->GetBufferSize() > 0);
            Assert.True(pixel->GetBufferSize() > 0);
        }
        finally
        {
            Com.Release(ref vertex);
            Com.Release(ref pixel);
        }
    }

    [Theory]
    [InlineData(D3DCompiler.SkipOptimization)]
    [InlineData(D3DCompiler.OptimizationLevel0)]
    [InlineData(D3DCompiler.OptimizationLevel1)]
    [InlineData(D3DCompiler.OptimizationLevel3)]
    public void The_pixel_shader_compiles_at_every_optimization_level(uint optimization)
    {
        // What each level costs is told, as the first frame waits for it (roadmap 2.1).
        var started = Stopwatch.GetTimestamp();
        var pixel = D3DCompiler.Compile(Shaders.Source, Shaders.PixelEntry, Shaders.PixelProfile,
            D3DCompiler.EnableStrictness | D3DCompiler.WarningsAreErrors | optimization);
        var time = Stopwatch.GetElapsedTime(started);
        try
        {
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Flags 0x{optimization:X}: {time.TotalMilliseconds:F1} ms, {pixel->GetBufferSize()} bytes of code.");
            Assert.True(pixel->GetBufferSize() > 0);
        }
        finally
        {
            Com.Release(ref pixel);
        }
    }

    [Fact]
    public void Instance_mirrors_the_shader_struct_member_for_member()
    {
        var expected = new Member[]
        {
            new("bounds", Offset<GpuInstance>(nameof(GpuInstance.Bounds)), Int, 4),
            new("inv", Offset<GpuInstance>(nameof(GpuInstance.Inverse)), Float, 4),
            new("invT", Offset<GpuInstance>(nameof(GpuInstance.InverseTranslation)), Float, 2),
            new("kind", Offset<GpuInstance>(nameof(GpuInstance.Kind)), UInt, 1),
            new("clip", Offset<GpuInstance>(nameof(GpuInstance.Clip)), Int, 1),
            new("color0", Offset<GpuInstance>(nameof(GpuInstance.Color0)), Float, 4),
            new("color1", Offset<GpuInstance>(nameof(GpuInstance.Color1)), Float, 4),
            new("shape0", Offset<GpuInstance>(nameof(GpuInstance.Shape0)), Float, 4),
            new("shape1", Offset<GpuInstance>(nameof(GpuInstance.Shape1)), Float, 4),
            new("shape2", Offset<GpuInstance>(nameof(GpuInstance.Shape2)), Float, 4),
            new("shape3", Offset<GpuInstance>(nameof(GpuInstance.Shape3)), Float, 4),
            new("paint0", Offset<GpuInstance>(nameof(GpuInstance.Paint0)), Float, 4),
            new("paint1", Offset<GpuInstance>(nameof(GpuInstance.Paint1)), Float, 4),
            new("tex", Offset<GpuInstance>(nameof(GpuInstance.Tex)), Int, 4),
            new("opacity", Offset<GpuInstance>(nameof(GpuInstance.Opacity)), Float, 1),
            new("pad", Offset<GpuInstance>(nameof(GpuInstance.Opacity)) + 4, UInt, 1),
            new("offset", Offset<GpuInstance>(nameof(GpuInstance.Offset)), Int, 2),
        };
        var (size, members) = ReadStructuredBuffer(Shaders.PixelEntry, Shaders.PixelProfile, "instances");
        Assert.Equal(GpuInstance.Size, size);
        Assert.Equal(expected, members);
    }

    [Fact]
    public void Clip_node_mirrors_the_shader_struct_member_for_member()
    {
        var expected = new Member[]
        {
            new("inv", Offset<GpuClip>(nameof(GpuClip.Inverse)), Float, 4),
            new("invT", Offset<GpuClip>(nameof(GpuClip.InverseTranslation)), Float, 2),
            new("parent", Offset<GpuClip>(nameof(GpuClip.Parent)), Int, 1),
            new("pad", Offset<GpuClip>(nameof(GpuClip.Parent)) + 4, Int, 1),
            new("rect", Offset<GpuClip>(nameof(GpuClip.Rect)), Float, 4),
            new("radii", Offset<GpuClip>(nameof(GpuClip.Radii)), Float, 4),
        };
        var (size, members) = ReadStructuredBuffer(Shaders.PixelEntry, Shaders.PixelProfile, "clips");
        Assert.Equal(GpuClip.Size, size);
        Assert.Equal(expected, members);
    }

    [Fact]
    public void Constants_mirror_the_frame_constant_buffer()
    {
        var code = D3DCompiler.Compile(Shaders.Source, Shaders.VertexEntry, Shaders.VertexProfile);
        var reflection = D3DCompiler.Reflect(code);
        try
        {
            var buffer = reflection->GetConstantBufferByName("Frame");
            D3D11ShaderBufferDesc desc;
            Com.ThrowIfFailed(buffer->GetDesc(&desc), "GetDesc of the constant buffer Frame");
            Assert.Equal(Shaders.Constants.Size, (int)desc.Size);
            Assert.Equal(Shaders.Constants.Size, sizeof(Shaders.Constants));
            var variables = new List<(string, int, int)>();
            for (uint v = 0; v < desc.Variables; v++)
            {
                D3D11ShaderVariableDesc variable;
                Com.ThrowIfFailed(buffer->GetVariableByIndex(v)->GetDesc(&variable), "GetDesc of a variable of Frame");
                variables.Add((Marshal.PtrToStringUTF8((nint)variable.Name)!, (int)variable.StartOffset, (int)variable.Size));
            }
            Assert.Equal(
                [
                    ("targetSize", Offset<Shaders.Constants>(nameof(Shaders.Constants.TargetWidth)), 8),
                    ("baseInstance", Offset<Shaders.Constants>(nameof(Shaders.Constants.BaseInstance)), 4),
                    ("framePad", Offset<Shaders.Constants>(nameof(Shaders.Constants.Padding)), 4),
                ],
                variables);
        }
        finally
        {
            Com.Release(ref reflection);
            Com.Release(ref code);
        }
    }

    [Theory]
    [InlineData(Shaders.VertexEntry, Shaders.VertexProfile, "instances", (uint)D3DShaderInputType.Structured, 0u)]
    [InlineData(Shaders.VertexEntry, Shaders.VertexProfile, "Frame", (uint)D3DShaderInputType.ConstantBuffer, 0u)]
    [InlineData(Shaders.PixelEntry, Shaders.PixelProfile, "instances", (uint)D3DShaderInputType.Structured, 0u)]
    [InlineData(Shaders.PixelEntry, Shaders.PixelProfile, "clips", (uint)D3DShaderInputType.Structured, 1u)]
    [InlineData(Shaders.PixelEntry, Shaders.PixelProfile, "tex", (uint)D3DShaderInputType.Texture, 2u)]
    public void Resources_are_bound_where_the_renderer_binds_them(string entry, string profile, string name, uint type, uint register)
    {
        var code = D3DCompiler.Compile(Shaders.Source, entry, profile);
        var reflection = D3DCompiler.Reflect(code);
        try
        {
            D3D11ShaderInputBindDesc desc;
            Com.ThrowIfFailed(reflection->GetResourceBindingDescByName(name, &desc), $"GetResourceBindingDescByName({name}) of {entry}");
            Assert.Equal(type, (uint)desc.Type);
            Assert.Equal(register, desc.BindPoint);
            Assert.Equal(1u, desc.BindCount);
        }
        finally
        {
            Com.Release(ref reflection);
            Com.Release(ref code);
        }
    }

    /// <summary>A struct member as the compiler laid it out: name, offset, scalar type and number of components.</summary>
    private readonly record struct Member(string Name, int Offset, uint Type, uint Columns);

    private static int Offset<T>(string field) => (int)Marshal.OffsetOf<T>(field);

    /// <summary>The element size of a structured buffer and its struct's members, in declaration order.</summary>
    private static (int Size, Member[] Members) ReadStructuredBuffer(string entry, string profile, string resource)
    {
        var code = D3DCompiler.Compile(Shaders.Source, entry, profile);
        var reflection = D3DCompiler.Reflect(code);
        try
        {
            // A structured buffer reflects as a buffer named after the resource, holding one variable: its element.
            var buffer = reflection->GetConstantBufferByName(resource);
            D3D11ShaderBufferDesc bufferDesc;
            Com.ThrowIfFailed(buffer->GetDesc(&bufferDesc), $"GetDesc of the buffer {resource}");
            Assert.Equal(1u, bufferDesc.Variables);
            var element = buffer->GetVariableByIndex(0)->GetVariableType();
            D3D11ShaderTypeDesc elementDesc;
            Com.ThrowIfFailed(element->GetDesc(&elementDesc), $"GetDesc of the element of {resource}");
            var members = new Member[elementDesc.Members];
            for (uint m = 0; m < elementDesc.Members; m++)
            {
                D3D11ShaderTypeDesc member;
                Com.ThrowIfFailed(element->GetMemberTypeByIndex(m)->GetDesc(&member), $"GetDesc of member {m} of {resource}");
                members[m] = new Member(element->GetMemberTypeName(m)!, (int)member.Offset, member.Type, member.Columns);
            }
            return ((int)bufferDesc.Size, members);
        }
        finally
        {
            Com.Release(ref reflection);
            Com.Release(ref code);
        }
    }
}
