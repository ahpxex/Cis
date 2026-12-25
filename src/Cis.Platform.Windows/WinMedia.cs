using Cis.Graphics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// The media (<see cref="IMedia"/>) through Media Foundation: the media engine plays (<see cref="WinMediaPlayer"/>), a
/// source reader shows a camera (<see cref="WinCameraSession"/>), a source reader into a sink writer records the
/// microphone (<see cref="WinAudioRecorder"/>), a sink writer alone writes videos (<see cref="WinVideoWriter"/>); streams
/// of samples are WASAPI's (<see cref="WinAudioOutput"/>) and a source reader's (<see cref="WinAudioInput"/>).
/// </summary>
/// <remarks>
/// <para>
/// The camera's and microphone's permissions are read from Settings' switches (<see cref="WinPermissions.Read"/>)
/// before anything opens the device: one the user turned off throws, as opening it would fail with nothing said.
/// </para>
/// <para>
/// The players share one Direct3D 11 device with video support (<see cref="VideoDevice"/>), on which the engine decodes
/// on the GPU and converts its pictures to BGRA; it is made off the UI thread as the first player opens something, and
/// let go of as the platform's run ends, once no player uses it. Where none can be made (WARP, the only device of a
/// machine without a GPU, has no video support), the engines decode in software and transfer into a WIC bitmap.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinMedia(WinPlatform platform) : IMedia
{
    private Task<VideoDevice?>? _device;
    private readonly WinAudioDevices _devices = new(() => platform.Dispatcher);
    private IMFMediaEngineClassFactory* _factory;

    /// <summary>
    /// Reads whether the user allowed the app a device; Settings' switches unless a test sets another, so that it can
    /// check what happens when not allowed without turning the user's switches off (or the device on).
    /// </summary>
    internal Func<PermissionKind, PermissionStatus> ReadPermission { get; set; } = WinPermissions.Read;

    /// <summary>
    /// Whether players decode on a Direct3D device with video support; a test turns it off to check the software path
    /// (a WIC bitmap) that a machine without a GPU takes.
    /// </summary>
    internal bool UsesVideoDevice { get; set; } = true;

    /// <summary>
    /// Makes the source reader (an <c>IMFSourceReader*</c>, with the attributes given) a camera session reads from, for
    /// the camera given; the device's unless a test sets another (a file's), as a machine without a camera can't check
    /// the session otherwise.
    /// </summary>
    internal Func<CameraDevice, nint, nint>? OpenCameraReader { get; set; }

    /// <summary>
    /// Makes the source reader (an <c>IMFSourceReader*</c>, with the attributes given) a recorder reads from: the default
    /// microphone's unless a test sets another (a file's), as a machine without a microphone can't check a recording
    /// otherwise.
    /// </summary>
    internal Func<nint, nint>? OpenMicrophoneReader { get; set; }

    /// <inheritdoc/>
    public IMediaPlayer CreatePlayer()
    {
        platform.Dispatcher.VerifyAccess();
        return new WinMediaPlayer(platform, this);
    }

    /// <inheritdoc/>
    public IReadOnlyList<CameraDevice> Cameras => WinCameras.Discover();

    /// <inheritdoc/>
    public ICameraSession StartCamera(VideoSurface target, CameraDevice? camera = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        platform.Dispatcher.VerifyAccess();
        // Before the camera is touched: a device source made while the switch is off fails without saying why.
        Authorize(ReadPermission(PermissionKind.Camera), PermissionKind.Camera);
        if (camera is null)
        {
            var cameras = Cameras;
            camera = cameras.Count > 0 ? cameras[0] : throw new InvalidOperationException("There is no camera.");
        }
        return WinCameraSession.Start(platform, target, camera, OpenCameraReader);
    }

    /// <inheritdoc/>
    public IAudioRecorder CreateAudioRecorder()
    {
        platform.Dispatcher.VerifyAccess();
        return new WinAudioRecorder(platform, permission => ReadPermission(permission), attributes => OpenMicrophoneReader is { } open ? open(attributes) : 0);
    }

    /// <inheritdoc/>
    public IReadOnlyList<AudioOutputDevice> AudioOutputs => WinAudioDevices.Outputs;

    /// <inheritdoc/>
    public event Action? AudioOutputsChanged
    {
        add => _devices.Changed += value;
        remove => _devices.Changed -= value;
    }

    /// <inheritdoc/>
    public IAudioOutput OpenAudioOutput(AudioFormat format, AudioFill fill, AudioOutputDevice? device = null)
    {
        ArgumentNullException.ThrowIfNull(fill);
        platform.Dispatcher.VerifyAccess();
        return new WinAudioOutput(platform.Dispatcher, format, fill, device);
    }

    /// <inheritdoc/>
    public IAudioInput OpenMicrophone(AudioFormat format, AudioHeard heard)
    {
        ArgumentNullException.ThrowIfNull(heard);
        platform.Dispatcher.VerifyAccess();
        // Before the microphone is touched: a device source made while the switch is off fails without saying why.
        Authorize(ReadPermission(PermissionKind.Microphone), PermissionKind.Microphone);
        return new WinAudioInput(platform.Dispatcher, format, heard, attributes => OpenMicrophoneReader is { } open ? open(attributes) : 0);
    }

    /// <inheritdoc/>
    public IVideoWriter CreateVideoWriter(string path, VideoWriterOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A video goes to a full path.", nameof(path));
        options.Validate();
        return new WinVideoWriter(path, options);
    }

    /// <summary>Throws unless <paramref name="status"/> is granted: the camera or microphone may be used only then.</summary>
    /// <exception cref="UnauthorizedAccessException">The user hasn't allowed it, turned it off, or a policy keeps the app from it.</exception>
    internal static void Authorize(PermissionStatus status, PermissionKind permission)
    {
        var what = permission == PermissionKind.Camera ? "camera" : "microphone";
        switch (status)
        {
            case PermissionStatus.Granted:
                return;
            case PermissionStatus.NotDetermined:
                throw new UnauthorizedAccessException(
                    $"The user hasn't allowed the app the {what}: ask first (IPermissions.RequestAsync), which nothing here does.");
            case PermissionStatus.Denied:
                throw new UnauthorizedAccessException($"The {what} is turned off for the app; only the user can turn it on, in Settings' Privacy & security.");
            default:
                throw new UnauthorizedAccessException($"A policy on this PC keeps the app from the {what}.");
        }
    }

    /// <summary>The factory engines are made with, made the first time on the UI thread.</summary>
    internal IMFMediaEngineClassFactory* EngineFactory
    {
        get
        {
            platform.Dispatcher.VerifyAccess();
            if (_factory is null)
            {
                var clsid = IMFMediaEngine.ClassFactoryCLSID;
                var iid = IMFMediaEngineClassFactory.IID;
                IMFMediaEngineClassFactory* factory = null;
                Com.ThrowIfFailed(Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&factory), "CoCreateInstance(MFMediaEngineClassFactory)");
                _factory = factory;
            }
            return _factory;
        }
    }

    /// <summary>
    /// The platform's run ended: it lets go of its hold on the shared device (players still using it keep it until they
    /// close) and of the engine factory, which the next run makes again, and hears of no more audio devices.
    /// </summary>
    internal void EndWithRun()
    {
        _devices.Stop();
        Com.Release(ref _factory);
        var device = _device;
        _device = null;
        if (device is null) return;
        if (device.IsCompleted)
        {
            if (device.IsCompletedSuccessfully) device.Result?.Release();
            return;
        }
        // Still being made: let go of it once made.
        _ = device.ContinueWith(static made =>
        {
            if (made.IsCompletedSuccessfully) made.Result?.Release();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

// The part awaiting, which an unsafe context can't.
internal sealed partial class WinMedia
{
    /// <summary>
    /// The shared video device with a use for the caller, made off the UI thread the first time; null where none can be
    /// made (or players don't use one). Completes on the UI thread.
    /// </summary>
    internal Task<VideoDevice?> RentVideoDeviceAsync()
    {
        platform.Dispatcher.VerifyAccess();
        if (!UsesVideoDevice) return Task.FromResult<VideoDevice?>(null);
        if (_device is { IsCompletedSuccessfully: true } made && made.Result is { IsLost: true } lost)
        {
            lost.Release();
            _device = null;
        }
        _device ??= platform.Dispatcher.Complete(Task.Run(VideoDevice.TryCreate));
        return Use(_device);

        async Task<VideoDevice?> Use(Task<VideoDevice?> device)
        {
            var made = await device;
            if (made is null || made.TryAddUse()) return made;
            // Let go of as the run ended while it was being made: the next run's is made.
            return await RentVideoDeviceAsync();
        }
    }
}

/// <summary>
/// A Direct3D 11 device with video support on the GPU, and the DXGI device manager handing it to Media Foundation:
/// shared by the players, counted by use.
/// </summary>
internal sealed unsafe class VideoDevice
{
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private IMFDXGIDeviceManager* _manager;
    // One for the platform's holding it as the shared device, one for each player using it.
    private int _uses = 1;
    private volatile bool _lost;

    private VideoDevice(ID3D11Device* device, ID3D11DeviceContext* context, IMFDXGIDeviceManager* manager)
    {
        _device = device;
        _context = context;
        _manager = manager;
    }

    public ID3D11Device* Device => _device;

    public ID3D11DeviceContext* Context => _context;

    public IMFDXGIDeviceManager* Manager => _manager;

    /// <summary>Whether the device was lost (removed, reset): players on it fail, and the next opens on another.</summary>
    public bool IsLost => _lost;

    /// <summary>
    /// A device on the GPU with video support, its context protected for Media Foundation's threads, in a DXGI device
    /// manager; null where there is none (WARP has no video support). Any thread.
    /// </summary>
    public static VideoDevice? TryCreate()
    {
        var levels = stackalloc D3DFeatureLevel[] { D3DFeatureLevel.Level11_1, D3DFeatureLevel.Level11_0, D3DFeatureLevel.Level10_1, D3DFeatureLevel.Level10_0 };
        ID3D11Device* device = null;
        var flags = D3D11CreateDeviceFlags.BgraSupport | D3D11CreateDeviceFlags.VideoSupport;
        var hr = D3D11.D3D11CreateDevice(null, D3DDriverType.Hardware, 0, flags, levels, 4, D3D11.SdkVersion, &device, null, null);
        // A runtime older than 11.1 refuses the list naming it: asked again without.
        if (hr == unchecked((int)0x80070057)) hr = D3D11.D3D11CreateDevice(null, D3DDriverType.Hardware, 0, flags, levels + 1, 3, D3D11.SdkVersion, &device, null, null);
        if (hr < 0) return null;
        ID3D10Multithread* multithread = null;
        IMFDXGIDeviceManager* manager = null;
        try
        {
            // Media Foundation uses the device from its own threads, the player from the UI thread.
            multithread = Com.Query<ID3D11Device, ID3D10Multithread>(device, ID3D10Multithread.IID);
            if (multithread is null) return null;
            _ = multithread->SetMultithreadProtected(1);
            uint token;
            if (MediaFoundation.MFCreateDXGIDeviceManager(&token, &manager) < 0 || manager->ResetDevice(device, token) < 0) return null;
            ID3D11DeviceContext* context = null;
            device->GetImmediateContext(&context);
            var made = new VideoDevice(device, context, manager);
            device = null;
            manager = null;
            return made;
        }
        finally
        {
            Com.Release(ref multithread);
            Com.Release(ref manager);
            Com.Release(ref device);
        }
    }

    /// <summary>Adds a use, unless the last was ended already and the device let go of.</summary>
    public bool TryAddUse()
    {
        var uses = Volatile.Read(ref _uses);
        while (uses > 0)
        {
            var seen = Interlocked.CompareExchange(ref _uses, uses + 1, uses);
            if (seen == uses) return true;
            uses = seen;
        }
        return false;
    }

    /// <summary>Marks it lost: a call on it failed because the device was removed.</summary>
    public void Lose() => _lost = true;

    /// <summary>Ends a use; the last lets go of the device.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _uses) != 0) return;
        Com.Release(ref _manager);
        Com.Release(ref _context);
        Com.Release(ref _device);
    }
}

/// <summary>A use of Media Foundation, started as it is made and shut down once disposed (the two are counted).</summary>
internal sealed class MediaFoundationUse : IDisposable
{
    private bool _disposed;

    public MediaFoundationUse() =>
        Com.ThrowIfFailed(MediaFoundation.MFStartup(MediaFoundation.Version, MediaFoundation.StartupFull), "MFStartup");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ = MediaFoundation.MFShutdown();
    }
}
