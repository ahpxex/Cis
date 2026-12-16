namespace Cis.Rendering.Metal.Tests;

/// <summary>
/// The checks every renderer test runs the core's calls through (<see cref="ValidatingGpuBackend"/>) catch the
/// mistakes they are there for; a backend that does nothing stands in for the GPU.
/// </summary>
public class ValidationTests
{
    [Fact]
    public void A_pass_that_draws_before_binding_a_texture_is_caught()
    {
        var backend = Begun(out var target);
        backend.BeginPass(target, 4, 4, clear: true);
        backend.SetPipeline(replace: false);
        Assert.Contains("before it bound a texture", Assert.Throws<InvalidOperationException>(() => backend.Draw(0, 1)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pass_that_draws_before_setting_a_pipeline_is_caught()
    {
        var backend = Begun(out var target);
        backend.BeginPass(target, 4, 4, clear: true);
        backend.SetTexture(backend.EmptyTexture);
        Assert.Contains("before it set a pipeline", Assert.Throws<InvalidOperationException>(() => backend.Draw(0, 1)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pass_that_reads_its_own_target_is_caught()
    {
        var backend = Begun(out var target);
        backend.BeginPass(target, 4, 4, clear: true);
        Assert.Contains("which it draws into", Assert.Throws<InvalidOperationException>(() => backend.SetTexture(target)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_texture_used_after_its_release_is_caught()
    {
        var backend = Begun(out var target);
        var page = backend.CreateTexture(GpuFormat.Bgra8, 4, 4, renderTarget: true);
        backend.ReleaseTexture(page);
        backend.BeginPass(target, 4, 4, clear: true);
        Assert.Contains("isn't live", Assert.Throws<InvalidOperationException>(() => backend.SetTexture(page)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_draw_past_the_flushs_instances_is_caught()
    {
        var backend = Begun(out var target);
        backend.BeginPass(target, 4, 4, clear: true);
        backend.SetPipeline(replace: false);
        backend.SetTexture(backend.EmptyTexture);
        backend.Draw(0, 2);
        Assert.Contains("outside the flush's 2", Assert.Throws<InvalidOperationException>(() => backend.Draw(1, 2)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_contract_kept_passes()
    {
        var backend = Begun(out var target);
        var mask = backend.CreateTexture(GpuFormat.R8, 2, 2, renderTarget: false);
        backend.Submit(present: false);
        Assert.True(backend.BeginFrame(1));
        backend.Upload(new byte[4], [new GpuUpload(mask, new Graphics.Rasterization.PixelRect(0, 0, 2, 2), 0, 2, 0)]);
        backend.SetDrawData(new GpuInstance[2], new GpuClip[1]);
        backend.BeginPass(target, 4, 4, clear: true);
        backend.SetPipeline(replace: false);
        backend.SetTexture(mask);
        backend.Draw(0, 2);
        backend.EndPass();
        backend.Submit(present: false);
        Assert.True(backend.TryReadPixels(target, 4, 4, new byte[64]));
        backend.ReleaseTexture(mask);
        backend.ReleaseTexture(target);
    }

    /// <summary>
    /// A validated backend with a frame begun, draw data for two instances set, and a 4 x 4 target made. Not disposed:
    /// a test that throws mid-frame leaves the frame open, and the validator rightly objects to disposing then.
    /// </summary>
    private static ValidatingGpuBackend Begun(out nint target)
    {
        var backend = new ValidatingGpuBackend(new NullBackend());
        target = backend.CreateTexture(GpuFormat.Bgra8, 4, 4, renderTarget: true);
        Assert.True(backend.BeginFrame(0));
        backend.SetDrawData(new GpuInstance[2], new GpuClip[1]);
        return backend;
    }

    /// <summary>A backend that makes handles and does nothing else.</summary>
    private sealed class NullBackend : IGpuBackend
    {
        private nint _next = 16;

        public int FramesInFlight => 2;
        public bool IsLost => false;
        public void MarkLost() { }
        public long AllocatedBytes => 0;

        public long UploadBufferCapacity => 0;

        public bool CountsUploadBuffers => false;
        public nint EmptyTexture { get; } = 8;
        public bool Presents => false;
        public GpuTime GpuTimeSpent => default;
        public nint CreateTexture(GpuFormat format, int width, int height, bool renderTarget) => _next += 8;
        public void ReleaseTexture(nint texture) { }
        public nint CreateUploadBuffer(long size) => _next += 8;
        public Span<byte> UploadBufferContents(nint buffer) => default;
        public void ReleaseUploadBuffer(nint buffer) { }
        public bool BeginFrame(int slot) => true;
        public bool TryAcquireDrawable(int width, int height, out nint texture)
        {
            texture = 0;
            return false;
        }
        public void Upload(ReadOnlySpan<byte> staging, ReadOnlySpan<GpuUpload> uploads) { }
        public void SetDrawData(ReadOnlySpan<GpuInstance> instances, ReadOnlySpan<GpuClip> clips) { }
        public void BeginPass(nint target, int width, int height, bool clear) { }
        public void SetPipeline(bool replace) { }
        public void SetTexture(nint texture) { }
        public void Draw(int start, int count) { }
        public void EndPass() { }
        public void Submit(bool present) { }
        public bool FinishFrames() => true;
        public bool TryReadPixels(nint texture, int width, int height, Span<byte> destination) => true;
        public void Dispose() { }
    }
}
