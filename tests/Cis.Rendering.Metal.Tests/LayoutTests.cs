using System.Runtime.CompilerServices;
using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal.Tests;

/// <summary>The C# mirrors of the shader's structs must match the compiler's layout byte for byte.</summary>
public class LayoutTests
{
    [Fact]
    public void Mirrors_have_the_sizes_the_encoder_assumes()
    {
        Assert.Equal(GpuInstance.Size, Unsafe.SizeOf<GpuInstance>());
        Assert.Equal(GpuClip.Size, Unsafe.SizeOf<GpuClip>());
    }

    [Fact]
    public unsafe void Mirrors_match_the_shader_layout()
    {
        Gpu.Require();
        uint[] expected =
        [
            GpuInstance.Size,
            Offset(nameof(GpuInstance.Inverse)), Offset(nameof(GpuInstance.InverseTranslation)), Offset(nameof(GpuInstance.Kind)),
            Offset(nameof(GpuInstance.Clip)), Offset(nameof(GpuInstance.Color0)), Offset(nameof(GpuInstance.Shape0)),
            Offset(nameof(GpuInstance.Paint0)), Offset(nameof(GpuInstance.Tex)), Offset(nameof(GpuInstance.Opacity)),
            GpuClip.Size, 24, 32, 48,
            0, Offset(nameof(GpuInstance.Offset)),
        ];
        using var pool = AutoreleasePool.Push();
        Frameworks.EnsureMetalLoaded();
        var device = MetalMsg.MTLCreateSystemDefaultDevice();
        var library = MetalContext.Compile(device);
        var function = Msg.Send(library, Sel.Get("newFunctionWithName:"), NSString.Create(Shaders.LayoutKernel));
        nint error = 0;
        var pipeline = Msg.Send(device, Sel.Get("newComputePipelineStateWithFunction:error:"), function, &error);
        Assert.NotEqual(0, pipeline);
        var buffer = Msg.Send(device, Sel.Get("newBufferWithLength:options:"), expected.Length * 4, MTL.ResourceStorageModeShared);
        var probe = Msg.Send(device, Sel.Get("newBufferWithLength:options:"), GpuInstance.Size, MTL.ResourceStorageModeShared);
        var queue = Msg.Send(device, Sel.Get("newCommandQueue"));
        var commands = Msg.Send(queue, Sel.Get("commandBuffer"));
        var encoder = Msg.Send(commands, Sel.Get("computeCommandEncoder"));
        Msg.SendVoid(encoder, Sel.Get("setComputePipelineState:"), pipeline);
        MetalMsg.SetBuffer(encoder, "setBuffer:offset:atIndex:", buffer, 0, 0);
        MetalMsg.SetBuffer(encoder, "setBuffer:offset:atIndex:", probe, 0, 1);
        MetalMsg.SetBuffer(encoder, "setBuffer:offset:atIndex:", probe, 0, 2);
        MetalMsg.DispatchThreadgroups(encoder, new MTLSize(1, 1, 1), new MTLSize(1, 1, 1));
        Msg.SendVoid(encoder, Sel.Get("endEncoding"));
        Msg.SendVoid(commands, Sel.Get("commit"));
        Msg.SendVoid(commands, Sel.Get("waitUntilCompleted"));
        var actual = new ReadOnlySpan<uint>((void*)Msg.Send(buffer, Sel.Get("contents")), expected.Length).ToArray();
        foreach (var handle in (ReadOnlySpan<nint>)[queue, probe, buffer, pipeline, function, library, device]) ObjCRuntime.objc_release(handle);
        Assert.Equal(expected, actual);

        static uint Offset(string field) => (uint)System.Runtime.InteropServices.Marshal.OffsetOf<GpuInstance>(field);
    }
}
