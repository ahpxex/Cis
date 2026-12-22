using System.Diagnostics;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// Both programs of the GLSL compile and link on the driver without a word from the compiler, and the C# mirrors of its
/// structs, and the locations the backend binds by number, match what the linker chose, read back through the programs'
/// interface queries (<c>glGetProgramResourceiv</c>).
/// </summary>
public sealed unsafe class ShaderTests
{
    [Theory]
    [InlineData(Shaders.FragmentStage)]
    [InlineData(Shaders.ReplacingStage)]
    public void Each_program_compiles_and_links_without_a_word_from_the_compiler(string fragmentStage)
    {
        UsingProgram(fragmentStage, (program, log, time) =>
        {
            // Counted in the first frame's budget (roadmap 2.1): told, to decide whether linked programs are kept.
            TestContext.Current.TestOutputHelper?.WriteLine($"Compiling and linking took {time.TotalMilliseconds:F1} ms.");
            Assert.NotEqual(0u, program);
            Assert.Equal("", log);
        });
    }

    [Fact]
    public void Instance_mirrors_the_storage_block_member_for_member()
    {
        GpuInstance i = default;
        var expected = new Member[]
        {
            new("bounds", At(&i.Bounds, &i), GL.GL_INT_VEC4),
            new("inv", At(&i.Inverse, &i), GL.GL_FLOAT_VEC4),
            new("invT", At(&i.InverseTranslation, &i), GL.GL_FLOAT_VEC2),
            new("kind", At(&i.Kind, &i), GL.GL_UNSIGNED_INT),
            new("clip", At(&i.Clip, &i), GL.GL_INT),
            new("color0", At(&i.Color0, &i), GL.GL_FLOAT_VEC4),
            new("color1", At(&i.Color1, &i), GL.GL_FLOAT_VEC4),
            new("shape0", At(&i.Shape0, &i), GL.GL_FLOAT_VEC4),
            new("shape1", At(&i.Shape1, &i), GL.GL_FLOAT_VEC4),
            new("shape2", At(&i.Shape2, &i), GL.GL_FLOAT_VEC4),
            new("shape3", At(&i.Shape3, &i), GL.GL_FLOAT_VEC4),
            new("paint0", At(&i.Paint0, &i), GL.GL_FLOAT_VEC4),
            new("paint1", At(&i.Paint1, &i), GL.GL_FLOAT_VEC4),
            new("tex", At(&i.Tex, &i), GL.GL_INT_VEC4),
            new("opacity", At(&i.Opacity, &i), GL.GL_FLOAT),
            new("pad", At(&i.Opacity, &i) + 4, GL.GL_UNSIGNED_INT),
            new("offset", At(&i.Offset, &i), GL.GL_INT_VEC2),
        };
        UsingProgram(Shaders.FragmentStage, (program, _, _) =>
        {
            Assert.Equal(expected, expected.Select(m => Read(program, "instances[0]." + m.Name, out _) with { Name = m.Name }).ToArray());
            Assert.Equal(GpuInstance.Size, Stride(program, "instances[0].bounds"));
        });
    }

    [Fact]
    public void Clip_node_mirrors_the_storage_block_member_for_member()
    {
        GpuClip c = default;
        var expected = new Member[]
        {
            new("inv", At(&c.Inverse, &c), GL.GL_FLOAT_VEC4),
            new("invT", At(&c.InverseTranslation, &c), GL.GL_FLOAT_VEC2),
            new("parent", At(&c.Parent, &c), GL.GL_INT),
            new("pad", At(&c.Parent, &c) + 4, GL.GL_INT),
            new("rect", At(&c.Rect, &c), GL.GL_FLOAT_VEC4),
            new("radii", At(&c.Radii, &c), GL.GL_FLOAT_VEC4),
        };
        UsingProgram(Shaders.FragmentStage, (program, _, _) =>
        {
            Assert.Equal(expected, expected.Select(m => Read(program, "clips[0]." + m.Name, out _) with { Name = m.Name }).ToArray());
            Assert.Equal(GpuClip.Size, Stride(program, "clips[0].inv"));
        });
    }

    [Theory]
    [InlineData(Shaders.FragmentStage)]
    [InlineData(Shaders.ReplacingStage)]
    public void The_storage_blocks_uniforms_and_attributes_are_where_the_backend_binds_them(string fragmentStage)
    {
        var replacing = fragmentStage == Shaders.ReplacingStage;
        UsingProgram(fragmentStage, (program, _, _) =>
        {
            Assert.Equal((int)Shaders.InstanceBinding, Property(program, GL.GL_SHADER_STORAGE_BLOCK, "Instances", GL.GL_BUFFER_BINDING));
            // The replacing program reads no clip node and no mask: they aren't in it.
            if (!replacing) Assert.Equal((int)Shaders.ClipBinding, Property(program, GL.GL_SHADER_STORAGE_BLOCK, "Clips", GL.GL_BUFFER_BINDING));
            Assert.Equal(Shaders.TargetSizeUniform, Location(program, GL.GL_UNIFORM, "targetSize"));
            Assert.Equal(Shaders.BaseInstanceUniform, Location(program, GL.GL_UNIFORM, "baseInstance"));
            Assert.Equal(Shaders.FlipRowsUniform, Location(program, GL.GL_UNIFORM, "flipRows"));
            Assert.Equal((int)Shaders.BoundsAttribute, Location(program, GL.GL_PROGRAM_INPUT, "bounds"));
            Assert.Equal((int)Shaders.OffsetAttribute, Location(program, GL.GL_PROGRAM_INPUT, "offset"));
            Assert.Equal(GL.GL_INT_VEC4, (uint)Property(program, GL.GL_PROGRAM_INPUT, "bounds", GL.GL_TYPE));
            Assert.Equal(GL.GL_INT_VEC2, (uint)Property(program, GL.GL_PROGRAM_INPUT, "offset", GL.GL_TYPE));
            if (!replacing) Assert.Equal(GL.GL_SAMPLER_2D, (uint)Property(program, GL.GL_UNIFORM, "masks", GL.GL_TYPE));
            Assert.Equal(GL.GL_SAMPLER_2D, (uint)Property(program, GL.GL_UNIFORM, "images", GL.GL_TYPE));
        });
    }

    private readonly record struct Member(string Name, int Offset, uint Type);

    /// <summary>Where <paramref name="field"/> is in the struct at <paramref name="start"/>.</summary>
    private static int At(void* field, void* start) => (int)((byte*)field - (byte*)start);

    /// <summary>
    /// Compiles and links the program with <paramref name="fragmentStage"/> on a context of its own and hands it, its
    /// logs and the time it took to <paramref name="test"/>.
    /// </summary>
    private static void UsingProgram(string fragmentStage, Action<uint, string, TimeSpan> test)
    {
        Gpu.Require();
        using var device = GLDevice.TryCreate(null, debug: true) ?? throw new InvalidOperationException("EGL made no context this time.");
        using var current = device.Use();
        var started = Stopwatch.GetTimestamp();
        var program = GLContext.BuildProgram(fragmentStage, out var log);
        var time = Stopwatch.GetElapsedTime(started);
        try
        {
            test(program, log, time);
        }
        finally
        {
            GL.glDeleteProgram(program);
        }
        device.ThrowIfDebugOutputComplained("the program was queried");
    }

    private static Member Read(uint program, string name, out int stride)
    {
        var index = Index(program, GL.GL_BUFFER_VARIABLE, name);
        var properties = stackalloc uint[] { GL.GL_OFFSET, GL.GL_TYPE, GL.GL_TOP_LEVEL_ARRAY_STRIDE };
        var values = stackalloc int[3];
        GL.glGetProgramResourceiv(program, GL.GL_BUFFER_VARIABLE, index, 3, properties, 3, null, values);
        stride = values[2];
        return new Member(name, values[0], (uint)values[1]);
    }

    private static int Stride(uint program, string name)
    {
        _ = Read(program, name, out var stride);
        return stride;
    }

    private static int Property(uint program, uint resourceInterface, string name, uint property)
    {
        var index = Index(program, resourceInterface, name);
        int value;
        GL.glGetProgramResourceiv(program, resourceInterface, index, 1, &property, 1, null, &value);
        return value;
    }

    private static uint Index(uint program, uint resourceInterface, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            var index = GL.glGetProgramResourceIndex(program, resourceInterface, text);
            Assert.True(index != GL.GL_INVALID_INDEX, $"The program has no active {name}.");
            return index;
        }
    }

    private static int Location(uint program, uint resourceInterface, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* text = bytes) return GL.glGetProgramResourceLocation(program, resourceInterface, text);
    }
}
