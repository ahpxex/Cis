using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// A media player (<see cref="IMediaPlayer"/>) on Media Foundation's media engine in frame-server mode: each source an
/// engine of its own, which decodes on the shared video device (<see cref="VideoDevice"/>) and transfers the picture due
/// into a BGRA texture of the video's size, read back into <see cref="Video"/> as the frame drawing it asks
/// (<see cref="UpdateVideo"/>) or, while it doesn't play, as soon as the picture where it stands is decoded. Without a
/// video device, the engine decodes in software and transfers into a WIC bitmap.
/// </summary>
/// <remarks>
/// <para>
/// The engine tells its events on a thread of its own; those the player follows (metadata loaded, the first picture,
/// a seek done, the end, an error, the duration or the format changed) are posted to the UI thread, each checked against
/// the engine open now, since one may come for an engine just closed. What changed is told in posted work, as the app's
/// own calls tell theirs.
/// </para>
/// <para>
/// Where the system has nothing to play sound through (no audio output at all, as on a virtual machine without one), the
/// engine fails to load anything with sound, even made muted for good; the player fails saying so.
/// </para>
/// <para>
/// <see cref="UpdateVideo"/> allocates nothing: it asks the engine whether a picture is due that it didn't transfer yet
/// (<c>OnVideoStreamTick</c>), and copies one only then.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinMediaPlayer : IMediaPlayer
{
    // MF_E_NO_AUDIO_PLAYBACK_DEVICE: the system has no audio output to play through.
    private const int NoAudioPlaybackDevice = unchecked((int)0xC00D36FA);

    // How long, and how often, a picture is looked for after the engine said it had one but didn't yet.
    private const int MaxPictureTries = 30;
    private static readonly TimeSpan s_pictureRetry = TimeSpan.FromMilliseconds(16);

    private readonly WinPlatform _platform;
    private readonly WinMedia _media;
    private readonly MediaFoundationUse _foundation = new();
    private readonly DispatcherTimer _pictureTimer;
    private IMFMediaEngine* _engine;
    private VideoDevice? _device;
    private ID3D11Texture2D* _target;
    private ID3D11Texture2D* _staging;
    private IWICBitmap* _bitmap;
    private (int Width, int Height) _pictureSize;
    private int _generation;
    private MediaState _state;
    private bool _playWhenReady;
    private bool _hasVideo;
    private float _rate = 1;
    private float _volume = 1;
    private bool _muted;
    private bool _looping;
    private int _pictureTries;
    private bool _disposed;
    // Where the player stopped as it was paused, until it plays or seeks again: the engine's clock goes on a few
    // microseconds past the pause, and paused, it stays where it was.
    private TimeSpan? _pausedAt;

    public WinMediaPlayer(WinPlatform platform, WinMedia media)
    {
        _platform = platform;
        _media = media;
        _pictureTimer = platform.Dispatcher.CreateTimer(LookForPicture);
    }

    /// <inheritdoc/>
    public VideoSurface Video { get; } = new();

    /// <inheritdoc/>
    public Uri? Source { get; private set; }

    /// <inheritdoc/>
    public MediaState State => _state;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public TimeSpan? Duration { get; private set; }

    /// <inheritdoc/>
    public (int Width, int Height)? VideoSize { get; private set; }

    /// <inheritdoc/>
    public TimeSpan Position
    {
        get
        {
            if (_disposed || _engine is null) return TimeSpan.Zero;
            if (_pausedAt is { } pausedAt) return pausedAt;
            var seconds = _engine->GetCurrentTime();
            if (!double.IsFinite(seconds) || seconds < 0) return TimeSpan.Zero;
            var position = TimeSpan.FromSeconds(seconds);
            return Duration is { } duration && position > duration ? duration : position;
        }
    }

    /// <inheritdoc/>
    public float Rate
    {
        get => _rate;
        set
        {
            if (!(value is >= 0.25f and <= 4)) throw new ArgumentOutOfRangeException(nameof(value), value, "A rate is from 0.25 to 4.");
            CheckUsable();
            _rate = value;
            // An engine's rate doesn't start it, as an HTML media element's doesn't; the default one is what a load resets it to.
            if (_engine is null) return;
            _ = _engine->SetDefaultPlaybackRate(value);
            _ = _engine->SetPlaybackRate(value);
        }
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), value, "A volume is from 0 to 1.");
            CheckUsable();
            _volume = value;
            if (_engine is not null) _ = _engine->SetVolume(value);
        }
    }

    /// <inheritdoc/>
    public bool IsMuted
    {
        get => _muted;
        set
        {
            CheckUsable();
            _muted = value;
            if (_engine is not null) _ = _engine->SetMuted(value ? 1 : 0);
        }
    }

    /// <inheritdoc/>
    public AudioOutputDevice? AudioOutput
    {
        get;
        set
        {
            CheckUsable();
            field = value;
            if (_engine is not null) SetAudioOutput(_engine);
        }
    }

    // An engine plays on the default until told, and on it again told of none. Before Windows 10 1709 it can't be.
    private void SetAudioOutput(IMFMediaEngine* engine)
    {
        var endpoint = Com.Query<IMFMediaEngine, IMFMediaEngineAudioEndpointId>(engine, IMFMediaEngineAudioEndpointId.IID);
        if (endpoint is null) return;
        fixed (char* id = AudioOutput?.Id) _ = endpoint->SetAudioEndpointId(id);
        Com.Release(ref endpoint);
    }

    /// <inheritdoc/>
    /// <remarks>The engine loops by itself then, telling no end.</remarks>
    public bool IsLooping
    {
        get => _looping;
        set
        {
            CheckUsable();
            _looping = value;
            if (_engine is not null) _ = _engine->SetLoop(value ? 1 : 0);
        }
    }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Open(Uri source)
    {
        ArgumentNullException.ThrowIfNull(source);
        CheckUsable();
        if (!source.IsAbsoluteUri || (!source.IsFile && source.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"A player opens files and HTTPS URLs, not '{source}'.", nameof(source));
        Release();
        Source = source;
        _state = MediaState.Loading;
        var generation = _generation;
        _ = _platform.Dispatcher.Observe(OpenAsync(source, generation));
        Raise();
    }

    // Once the device is there, if this source is still the one opened: the engine made, and the source set on it.
    private void DeviceRented(VideoDevice? device, Uri source, int generation)
    {
        if (_disposed || generation != _generation)
        {
            device?.Release();
            return;
        }
        _device = device;
        try
        {
            _engine = CreateEngine(device, generation);
        }
        catch (WindowsException e)
        {
            Fail($"Windows couldn't make a media player: {e.Message}");
            return;
        }
        // The engine loads it as it is set: a file by its path, an HTTPS source by its URL.
        var url = OleAut32.AllocString(source.IsFile ? source.LocalPath : source.AbsoluteUri);
        if (url is null) throw Com.Failure(unchecked((int)0x8007000E), "SysAllocStringLen");
        try
        {
            var hr = _engine->SetSource(url);
            if (hr < 0) Fail(Describe(IMFMediaEngine.ErrorSourceNotSupported, hr));
        }
        finally
        {
            OleAut32.SysFreeString(url);
        }
    }

    private IMFMediaEngine* CreateEngine(VideoDevice? device, int generation)
    {
        IMFAttributes* attributes = null;
        void* notify = null;
        IMFMediaEngine* engine = null;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 3), "MFCreateAttributes");
            notify = ComObjects.InterfaceOf<IMediaEngineNotify>(new EngineNotify(this, generation));
            attributes->SetObject(IMFMediaEngine.CallbackAttribute, notify);
            if (device is not null) attributes->SetObject(IMFMediaEngine.DxgiManagerAttribute, device.Manager);
            // Frame-server mode: no window, pictures transferred in this format.
            attributes->Set(IMFMediaEngine.VideoOutputFormatAttribute, (uint)DxgiFormat.B8G8R8A8Unorm);
            Com.ThrowIfFailed(_media.EngineFactory->CreateInstance(0, attributes, &engine), "IMFMediaEngineClassFactory::CreateInstance");
            _ = engine->SetAutoPlay(0);
            _ = engine->SetPreload(IMFMediaEngine.PreloadAutomatic);
            _ = engine->SetDefaultPlaybackRate(_rate);
            _ = engine->SetPlaybackRate(_rate);
            _ = engine->SetVolume(_volume);
            _ = engine->SetMuted(_muted ? 1 : 0);
            _ = engine->SetLoop(_looping ? 1 : 0);
            if (AudioOutput is not null) SetAudioOutput(engine);
            var made = engine;
            engine = null;
            return made;
        }
        finally
        {
            if (engine is not null)
            {
                _ = engine->Shutdown();
                Com.Release(ref engine);
            }
            if (notify is not null) _ = ((IUnknown*)notify)->Release();
            Com.Release(ref attributes);
        }
    }

    /// <inheritdoc/>
    public void Close()
    {
        CheckUsable();
        Release();
        Raise();
    }

    /// <inheritdoc/>
    public void Play()
    {
        CheckUsable();
        switch (_state)
        {
            case MediaState.Loading:
                _playWhenReady = true;
                return;
            case MediaState.Ready or MediaState.Paused or MediaState.Ended:
                // From the end, the engine starts again at the beginning, as an HTML media element does.
                break;
            default:
                return;
        }
        _pictureTimer.Stop();
        _pausedAt = null;
        _ = _engine->Play();
        _state = MediaState.Playing;
        Raise();
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (_state == MediaState.Loading) _playWhenReady = false;
        if (_state != MediaState.Playing) return;
        _ = _engine->Pause();
        _pausedAt = Position;
        _state = MediaState.Paused;
        // The picture where it stopped may be one the view hadn't pulled yet.
        AwaitPicture();
        Raise();
    }

    /// <inheritdoc/>
    public void Seek(TimeSpan position)
    {
        CheckUsable();
        if (_state is MediaState.Idle or MediaState.Loading or MediaState.Failed) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (Duration is { } duration && position > duration) position = duration;
        if (_state == MediaState.Ended) _state = MediaState.Paused;
        _pausedAt = null;
        _ = _engine->SetCurrentTime(position.TotalSeconds);
    }

    /// <inheritdoc/>
    public bool UpdateVideo()
    {
        if (_disposed || _engine is null || !_hasVideo || _pictureSize.Width <= 0 || _pictureSize.Height <= 0) return false;
        long time;
        if (_engine->OnVideoStreamTick(&time) != Ole32.NOERROR) return false;
        var timestamp = time >= 0 ? TimeSpan.FromTicks(time) : TimeSpan.Zero;
        return _device is { } device ? TransferToTexture(device, timestamp) : TransferToBitmap(timestamp);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        Release();
        _disposed = true;
        _pictureTimer.Dispose();
        _foundation.Dispose();
    }

    // The engine's picture, scaled to the video's size, into the texture it renders to; copied to one the CPU reads.
    private bool TransferToTexture(VideoDevice device, TimeSpan timestamp)
    {
        var (width, height) = _pictureSize;
        try
        {
            if (_target is null)
            {
                _target = CreateTexture(device, width, height, D3D11Usage.Default, D3D11Bind.RenderTarget, D3D11CpuAccess.None);
                _staging = CreateTexture(device, width, height, D3D11Usage.Staging, D3D11Bind.None, D3D11CpuAccess.Read);
            }
            var rect = new User32.RECT { Right = width, Bottom = height };
            var border = new MFARGB { Alpha = 255 };
            var hr = _engine->TransferVideoFrame(_target, null, &rect, &border);
            if (hr < 0)
            {
                if (device.Device->GetDeviceRemovedReason() < 0) throw Com.Failure(hr, "IMFMediaEngine::TransferVideoFrame");
                return false;
            }
            var context = device.Context;
            context->CopyResource((ID3D11Resource*)_staging, (ID3D11Resource*)_target);
            D3D11MappedSubresource mapped;
            Com.ThrowIfFailed(context->Map((ID3D11Resource*)_staging, 0, D3D11Map.Read, 0, &mapped), "ID3D11DeviceContext::Map");
            try
            {
                WinVideo.Write(Video, (byte*)mapped.Data, (int)mapped.RowPitch, width, height, timestamp);
            }
            finally
            {
                context->Unmap((ID3D11Resource*)_staging, 0);
            }
            return true;
        }
        catch (WindowsException e) when (device.Device->GetDeviceRemovedReason() < 0)
        {
            // The device went (a driver update, a GPU reset): this source fails, and the next opens on another.
            device.Lose();
            Fail($"The graphics device the video played on was lost: {e.Message}");
            return false;
        }
    }

    private static ID3D11Texture2D* CreateTexture(VideoDevice device, int width, int height, D3D11Usage usage, D3D11Bind bind, D3D11CpuAccess access)
    {
        var desc = new D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1 },
            Usage = usage,
            BindFlags = bind,
            CpuAccessFlags = access,
        };
        ID3D11Texture2D* texture = null;
        Com.ThrowIfFailed(device.Device->CreateTexture2D(&desc, null, &texture), "ID3D11Device::CreateTexture2D");
        return texture;
    }

    // The engine's picture, decoded in software, into a WIC bitmap of the video's size, whose pixels are copied out.
    private bool TransferToBitmap(TimeSpan timestamp)
    {
        var (width, height) = _pictureSize;
        if (_bitmap is null)
        {
            var clsid = WindowsImaging.FactoryCLSID;
            var iid = IWICImagingFactory.IID;
            IWICImagingFactory* factory = null;
            Com.ThrowIfFailed(Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&factory), "CoCreateInstance(WICImagingFactory)");
            try
            {
                var format = WindowsImaging.PixelFormat32bppBgra;
                IWICBitmap* bitmap = null;
                Com.ThrowIfFailed(factory->CreateBitmap((uint)width, (uint)height, &format, WindowsImaging.CacheOnLoad, &bitmap), "IWICImagingFactory::CreateBitmap");
                _bitmap = bitmap;
            }
            finally
            {
                Com.Release(ref factory);
            }
        }
        var rect = new User32.RECT { Right = width, Bottom = height };
        var border = new MFARGB { Alpha = 255 };
        if (_engine->TransferVideoFrame(_bitmap, null, &rect, &border) < 0) return false;
        Video.Write(width, height, (Bitmap: (nint)_bitmap, Stride: width * 4), static (pixels, source) =>
        {
            fixed (byte* destination = pixels)
            {
                Com.ThrowIfFailed(((IWICBitmap*)source.Bitmap)->CopyPixels(null, (uint)source.Stride, (uint)pixels.Length, destination), "IWICBitmap::CopyPixels");
            }
            WinVideo.MakeOpaque(pixels);
        }, timestamp);
        return true;
    }

    // Lets the engine go: shut down first, so nothing more is told of it.
    private void Release()
    {
        _generation++;
        _pictureTimer.Stop();
        if (_engine is not null)
        {
            _ = _engine->Shutdown();
            Com.Release(ref _engine);
        }
        Com.Release(ref _target);
        Com.Release(ref _staging);
        Com.Release(ref _bitmap);
        _device?.Release();
        _device = null;
        Source = null;
        Error = null;
        Duration = null;
        VideoSize = null;
        _pictureSize = default;
        _hasVideo = false;
        _state = MediaState.Idle;
        _playWhenReady = false;
        _pausedAt = null;
        Video.Clear();
    }

    // What the engine told (on the UI thread), for the engine open now.
    private void EngineEvent(int generation, uint kind)
    {
        if (_disposed || generation != _generation || _engine is null || _state == MediaState.Failed) return;
        switch (kind)
        {
            case IMFMediaEngine.EventLoadedMetadata:
                ReadMetadata();
                if (_state == MediaState.Loading)
                {
                    if (_playWhenReady)
                    {
                        _ = _engine->Play();
                        _state = MediaState.Playing;
                    }
                    else
                    {
                        _state = MediaState.Ready;
                    }
                }
                Raise();
                break;
            case IMFMediaEngine.EventDurationChange or IMFMediaEngine.EventFormatChange:
                ReadMetadata();
                Raise();
                break;
            case IMFMediaEngine.EventFirstFrameReady or IMFMediaEngine.EventLoadedData:
                if (_state != MediaState.Playing) AwaitPicture();
                break;
            case IMFMediaEngine.EventSeeked:
                if (_state != MediaState.Playing) AwaitPicture();
                RaiseNow();
                break;
            case IMFMediaEngine.EventEnded:
                if (_state != MediaState.Playing || _looping) return;
                _state = MediaState.Ended;
                Raise();
                break;
            case IMFMediaEngine.EventError:
                var error = (IMFMediaError*)null;
                var code = IMFMediaEngine.ErrorSourceNotSupported;
                var extended = 0;
                if (_engine->GetError(&error) >= 0 && error is not null)
                {
                    code = error->GetErrorCode();
                    extended = error->GetExtendedErrorCode();
                    Com.Release(ref error);
                }
                Fail(Describe(code, extended));
                break;
        }
    }

    // The duration and the video's size as the engine has them now: the size the picture shows at (the engine applies
    // its aspect ratio, 720 × 480 at 4:3 reading 640 × 480), which the pictures are transferred at.
    private void ReadMetadata()
    {
        var seconds = _engine->GetDuration();
        Duration = double.IsFinite(seconds) && seconds >= 0 ? TimeSpan.FromSeconds(seconds) : null;
        _hasVideo = _engine->HasVideo() != 0;
        uint width = 0, height = 0;
        if (!_hasVideo || _engine->GetNativeVideoSize(&width, &height) < 0 || width == 0 || height == 0)
        {
            VideoSize = null;
            return;
        }
        var size = ((int)width, (int)height);
        VideoSize = size;
        if (size != _pictureSize)
        {
            // A new size: the textures (or bitmap) are made again at it.
            _pictureSize = size;
            Com.Release(ref _target);
            Com.Release(ref _staging);
            Com.Release(ref _bitmap);
        }
    }

    /// <summary>What the app is told went wrong, for an engine's error of <paramref name="code"/> (MF_MEDIA_ENGINE_ERR) with <paramref name="extended"/> underneath.</summary>
    internal static string Describe(ushort code, int extended)
    {
        if (extended == NoAudioPlaybackDevice) return "There's nothing to play the sound through: the system has no audio output.";
        var what = code switch
        {
            IMFMediaEngine.ErrorAborted => "Loading the media was stopped",
            IMFMediaEngine.ErrorNetwork => "The media couldn't be downloaded",
            IMFMediaEngine.ErrorDecode => "The media couldn't be decoded",
            IMFMediaEngine.ErrorEncrypted => "The media is protected, which the player can't play",
            _ => "Windows can't play this media: the format isn't supported, or the file is damaged",
        };
        return extended < 0 ? $"{what} (0x{extended:X8})." : $"{what}.";
    }

    private void Fail(string reason)
    {
        if (_engine is not null) _ = _engine->Pause();
        _pictureTimer.Stop();
        _state = MediaState.Failed;
        _playWhenReady = false;
        // The engine tells a file that isn't there as a source it doesn't support; looked at as it fails, the missing
        // file is the reason.
        Error = Source is { IsFile: true } source && !File.Exists(source.LocalPath) ? $"There's no file at {source.LocalPath}." : reason;
        Raise();
    }

    // While nothing plays, the picture where the player stands is brought in as soon as the engine has it: now, or
    // looked for again a few times, as the engine may tell before the picture is there.
    private void AwaitPicture()
    {
        _pictureTries = 0;
        _pictureTimer.Stop();
        LookForPicture();
    }

    private void LookForPicture()
    {
        if (_disposed || _engine is null || _state == MediaState.Playing || !_hasVideo) return;
        if (UpdateVideo())
        {
            Raise();
            return;
        }
        if (_pictureTries++ < MaxPictureTries) _pictureTimer.Start(s_pictureRetry);
    }

    // Told in posted work, as what the system tells comes.
    private void Raise()
    {
        var generation = _generation;
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed && generation == _generation) RaiseNow();
        });
    }

    private void RaiseNow() => Changed?.Invoke();

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }

    /// <summary>Whether the player follows an engine's event of <paramref name="kind"/>: the rest (progress, time updates) aren't posted.</summary>
    internal static bool Follows(uint kind) => kind is IMFMediaEngine.EventLoadedMetadata or IMFMediaEngine.EventDurationChange
        or IMFMediaEngine.EventFormatChange or IMFMediaEngine.EventFirstFrameReady or IMFMediaEngine.EventLoadedData
        or IMFMediaEngine.EventSeeked or IMFMediaEngine.EventEnded or IMFMediaEngine.EventError;

    /// <summary>The engine's callback: its events, on its thread, the ones followed posted to the UI thread for the engine it was made for.</summary>
    [GeneratedComClass]
    private sealed partial class EngineNotify(WinMediaPlayer player, int generation) : IMediaEngineNotify, IAgileObject
    {
        public int EventNotify(uint kind, nuint param1, uint param2)
        {
            if (!Follows(kind) || player._platform.Failed) return Ole32.NOERROR;
            player._platform.Dispatcher.Post(() => player.EngineEvent(generation, kind));
            return Ole32.NOERROR;
        }
    }
}

// The part awaiting, which an unsafe context can't.
internal sealed partial class WinMediaPlayer
{
    // The engine is made once the shared video device is (off the UI thread, the first time).
    private async Task OpenAsync(Uri source, int generation) => DeviceRented(await _media.RentVideoDeviceAsync(), source, generation);
}

/// <summary>A media engine's callback (<c>IMFMediaEngineNotify</c>): its events, on a thread of its own.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5")]
internal partial interface IMediaEngineNotify
{
    [PreserveSig]
    int EventNotify(uint kind, nuint param1, uint param2);
}
