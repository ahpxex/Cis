using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Graphics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>The cameras Media Foundation finds (<see cref="IMedia.Cameras"/>).</summary>
internal static unsafe class WinCameras
{
    /// <summary>
    /// The cameras connected now, built in first: Media Foundation's video capture devices, each named by its device
    /// interface's path (which <see cref="WinCameraSession"/> opens it by). A camera is built in where the firmware says
    /// where on the PC it sits (<see cref="IsBuiltIn"/>), as Windows decides a camera's panel. Asks nothing; any thread.
    /// </summary>
    public static IReadOnlyList<CameraDevice> Discover()
    {
        using var foundation = new MediaFoundationUse();
        IMFAttributes* attributes = null;
        IMFActivate** devices = null;
        uint count = 0;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 1), "MFCreateAttributes");
            attributes->Set(MediaFoundation.DevSourceType, MediaFoundation.DevSourceVideoCapture);
            Com.ThrowIfFailed(MediaFoundation.MFEnumDeviceSources(attributes, &devices, &count), "MFEnumDeviceSources");
            var cameras = new List<CameraDevice>((int)count);
            for (var i = 0; i < count; i++)
            {
                var device = devices[i]->Attributes;
                var link = device->ReadString(MediaFoundation.DevSourceVideoSymbolicLink);
                if (string.IsNullOrEmpty(link) || cameras.Exists(camera => string.Equals(camera.Id, link, StringComparison.OrdinalIgnoreCase))) continue;
                var name = device->ReadString(MediaFoundation.DevSourceFriendlyName);
                cameras.Add(new CameraDevice(link, string.IsNullOrWhiteSpace(name) ? "Camera" : name, IsExternal: !HasPanel(link)));
            }
            return BuiltInFirst(cameras);
        }
        finally
        {
            if (devices is not null)
            {
                for (var i = 0; i < count; i++) _ = ((IUnknown*)devices[i])->Release();
                Ole32.CoTaskMemFree(devices);
            }
            Com.Release(ref attributes);
        }
    }

    /// <summary>The cameras in the order the system gave them, but the built-in ones first.</summary>
    internal static IReadOnlyList<CameraDevice> BuiltInFirst(IEnumerable<CameraDevice> cameras) =>
        [.. cameras.Where(camera => !camera.IsExternal), .. cameras.Where(camera => camera.IsExternal)];

    // Whether the device behind the interface has a physical location with a panel: the instance id the interface
    // belongs to, its device node, and the node's location.
    private static bool HasPanel(string deviceInterface)
    {
        var buffer = stackalloc byte[512];
        uint type;
        var size = 512u;
        var key = CfgMgr32.InstanceId;
        if (CfgMgr32.CM_Get_Device_Interface_PropertyW(deviceInterface, &key, &type, buffer, &size, 0) != CfgMgr32.Success || size < 2) return false;
        var instanceId = new string((char*)buffer, 0, (int)(size / 2) - 1);
        uint node;
        if (CfgMgr32.CM_Locate_DevNodeW(&node, instanceId, 0) != CfgMgr32.Success) return false;
        size = 512;
        key = CfgMgr32.PhysicalDeviceLocation;
        return CfgMgr32.CM_Get_DevNode_PropertyW(node, &key, &type, buffer, &size, 0) == CfgMgr32.Success && IsBuiltIn(new ReadOnlySpan<byte>(buffer, (int)size));
    }

    /// <summary>
    /// Whether a device whose physical location is <paramref name="location"/> (an ACPI <c>_PLD</c> buffer) is built in:
    /// one whose panel (bits 67 to 69: top, bottom, left, right, front, back) is known, as Windows reads a camera's
    /// enclosure. A plugged-in camera has no such buffer, or an unknown panel (6).
    /// </summary>
    internal static bool IsBuiltIn(ReadOnlySpan<byte> location)
    {
        if (location.Length < 12) return false;
        var panel = (BitConverter.ToUInt32(location[8..12]) >> 3) & 0x7;
        return panel < 6;
    }
}

/// <summary>
/// A camera showing in a <see cref="VideoSurface"/> (<see cref="ICameraSession"/>): Media Foundation's source of the
/// camera, read by a source reader that converts its pictures to RGB32 and answers each read on a thread of its own,
/// where the picture is copied into the surface and the next read asked for.
/// </summary>
/// <remarks>
/// <para>
/// The source and reader are made on the UI thread, where a camera that can't be opened throws. A read that fails, or
/// the stream's end (the camera unplugged, or taken by another app with priority), stops the session: the reader is let
/// go of and the app told, in posted work.
/// </para>
/// <para>
/// Disposing it stops the writes at once (each read writes under a lock, checking first whether the session still
/// writes) and lets the reader go, which shuts the camera's source down: no picture is written into the surface once
/// <see cref="Dispose"/> returns.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinCameraSession : ICameraSession
{
    private readonly WinPlatform _platform;
    private readonly Lock _gate = new();
    private readonly MediaFoundationUse _foundation = new();
    private IMFSourceReader* _reader;
    private int _width;
    private int _height;
    private int _stride;
    private bool _stopped;
    private bool _disposed;

    private WinCameraSession(WinPlatform platform, VideoSurface target, CameraDevice camera)
    {
        _platform = platform;
        Camera = camera;
        Target = target;
    }

    /// <inheritdoc/>
    public CameraDevice Camera { get; }

    /// <inheritdoc/>
    public VideoSurface Target { get; }

    /// <inheritdoc/>
    public bool IsRunning
    {
        get
        {
            lock (_gate) return !_stopped;
        }
    }

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <summary>
    /// Opens <paramref name="camera"/> and starts it showing in <paramref name="target"/>; the reader is the camera's
    /// unless <paramref name="openReader"/> makes another (a test's, of a file) with the attributes given. The app's
    /// permission is checked before (<see cref="WinMedia.StartCamera"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The camera isn't connected, or can't be opened (another app holds it).</exception>
    internal static WinCameraSession Start(WinPlatform platform, VideoSurface target, CameraDevice camera, Func<CameraDevice, nint, nint>? openReader)
    {
        var session = new WinCameraSession(platform, target, camera);
        try
        {
            session.Open(openReader);
        }
        catch
        {
            session.Release();
            session._foundation.Dispose();
            throw;
        }
        return session;
    }

    private void Open(Func<CameraDevice, nint, nint>? openReader)
    {
        IMFAttributes* attributes = null;
        void* callback = null;
        IMFMediaType* type = null;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 2), "MFCreateAttributes");
            callback = ComObjects.InterfaceOf<ISourceReaderCallback>(new ReaderCallback(this));
            attributes->SetObject(MediaFoundation.SourceReaderAsyncCallback, callback);
            attributes->Set(MediaFoundation.SourceReaderAdvancedVideoProcessing, 1u);
            _reader = openReader is null ? OpenDevice(Camera, attributes) : (IMFSourceReader*)openReader(Camera, (nint)attributes);

            _ = _reader->SetStreamSelection(MediaFoundation.AllStreams, 0);
            Com.ThrowIfFailed(_reader->SetStreamSelection(MediaFoundation.FirstVideoStream, 1), "IMFSourceReader::SetStreamSelection");
            Com.ThrowIfFailed(MediaFoundation.MFCreateMediaType(&type), "MFCreateMediaType");
            type->Attributes->Set(MediaFoundation.MajorType, MediaFoundation.MediaTypeVideo);
            type->Attributes->Set(MediaFoundation.Subtype, MediaFoundation.VideoFormatRgb32);
            var hr = _reader->SetCurrentMediaType(MediaFoundation.FirstVideoStream, null, type);
            if (hr < 0) throw new InvalidOperationException($"The camera's pictures can't be converted for showing (0x{hr:X8}).");
            ReadFormat();
            hr = _reader->ReadSample(MediaFoundation.FirstVideoStream, 0, null, null, null, null);
            if (hr < 0) throw new InvalidOperationException($"The camera can't be started (0x{hr:X8}).");
        }
        finally
        {
            Com.Release(ref type);
            if (callback is not null) _ = ((IUnknown*)callback)->Release();
            Com.Release(ref attributes);
        }
    }

    // The camera's source, by its device interface's path, read by a reader with the attributes given.
    private static IMFSourceReader* OpenDevice(CameraDevice camera, IMFAttributes* readerAttributes)
    {
        IMFAttributes* attributes = null;
        IMFMediaSource* source = null;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 2), "MFCreateAttributes");
            attributes->Set(MediaFoundation.DevSourceType, MediaFoundation.DevSourceVideoCapture);
            attributes->Set(MediaFoundation.DevSourceVideoSymbolicLink, camera.Id);
            var hr = MediaFoundation.MFCreateDeviceSource(attributes, &source);
            if (hr < 0) throw new InvalidOperationException($"The camera \"{camera.Name}\" can't be opened: it isn't connected, or another app holds it (0x{hr:X8}).");
            IMFSourceReader* reader = null;
            // The reader shuts the source down as it is let go of.
            hr = MediaFoundation.MFCreateSourceReaderFromMediaSource(source, readerAttributes, &reader);
            if (hr < 0)
            {
                _ = source->Shutdown();
                throw new InvalidOperationException($"The camera \"{camera.Name}\" can't be read (0x{hr:X8}).");
            }
            return reader;
        }
        finally
        {
            Com.Release(ref source);
            Com.Release(ref attributes);
        }
    }

    // The size and row pitch of the pictures the reader gives now. Under the gate, or before the first read.
    private void ReadFormat()
    {
        IMFMediaType* type = null;
        Com.ThrowIfFailed(_reader->GetCurrentMediaType(MediaFoundation.FirstVideoStream, &type), "IMFSourceReader::GetCurrentMediaType");
        try
        {
            if (type->Attributes->ReadPair(MediaFoundation.FrameSize) is not ({ } width, { } height) || width == 0 || height == 0)
                throw new InvalidOperationException("The camera gives pictures of no size.");
            _width = (int)width;
            _height = (int)height;
            // RGB32 is stored bottom-up unless the type says otherwise, as Media Foundation's default stride for it is.
            _stride = type->Attributes->ReadUInt32(MediaFoundation.DefaultStride) is { } stride ? (int)stride : -_width * 4;
        }
        finally
        {
            Com.Release(ref type);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        _disposed = true;
        Release();
        _foundation.Dispose();
    }

    // Stops the writes and lets the reader go, which shuts the camera's source down.
    private void Release()
    {
        IMFSourceReader* reader;
        lock (_gate)
        {
            _stopped = true;
            reader = _reader;
            _reader = null;
        }
        Com.Release(ref reader);
    }

    // A read was answered (on Media Foundation's thread): the picture copied into the surface, the next asked for.
    private void ReadDone(int hr, uint flags, long timestamp, IMFSample* sample)
    {
        string? failure = null;
        lock (_gate)
        {
            if (_stopped) return;
            if (hr < 0 || (flags & MediaFoundation.ReaderFlagError) != 0)
            {
                failure = $"The camera stopped: it was unplugged, or another app took it (0x{hr:X8}).";
            }
            else if ((flags & MediaFoundation.ReaderFlagEndOfStream) != 0)
            {
                failure = "The camera stopped: it was unplugged, or another app took it.";
            }
            else
            {
                try
                {
                    if ((flags & MediaFoundation.ReaderFlagCurrentMediaTypeChanged) != 0) ReadFormat();
                    if (sample is not null) Write(sample, timestamp);
                    Com.ThrowIfFailed(_reader->ReadSample(MediaFoundation.FirstVideoStream, 0, null, null, null, null), "IMFSourceReader::ReadSample");
                }
                catch (Exception e) when (e is WindowsException or InvalidOperationException)
                {
                    failure = $"The camera stopped: its pictures couldn't be read ({e.Message})";
                }
            }
            if (failure is not null) _stopped = true;
        }
        if (failure is not null) _platform.Dispatcher.Post(() => StoppedOnItsOwn(failure));
    }

    // Under the gate: the sample's picture into the surface, through its 2D buffer's own pitch where it has one.
    private void Write(IMFSample* sample, long timestamp)
    {
        IMFMediaBuffer* buffer = null;
        IMF2DBuffer* picture = null;
        try
        {
            Com.ThrowIfFailed(sample->GetBufferByIndex(0, &buffer), "IMFSample::GetBufferByIndex");
            var time = timestamp > 0 ? TimeSpan.FromTicks(timestamp) : TimeSpan.Zero;
            picture = Com.Query<IMFMediaBuffer, IMF2DBuffer>(buffer, IMF2DBuffer.IID);
            if (picture is not null)
            {
                byte* firstRow;
                int pitch;
                Com.ThrowIfFailed(picture->Lock2D(&firstRow, &pitch), "IMF2DBuffer::Lock2D");
                try
                {
                    WinVideo.Write(Target, firstRow, pitch, _width, _height, time);
                }
                finally
                {
                    _ = picture->Unlock2D();
                }
                return;
            }
            byte* data;
            uint length;
            Com.ThrowIfFailed(buffer->Lock(&data, null, &length), "IMFMediaBuffer::Lock");
            try
            {
                var rowBytes = Math.Abs(_stride);
                if (length < (long)rowBytes * _height) return;
                // A bottom-up picture's first row is the last in memory.
                var first = _stride < 0 ? data + ((long)rowBytes * (_height - 1)) : data;
                WinVideo.Write(Target, first, _stride, _width, _height, time);
            }
            finally
            {
                _ = buffer->Unlock();
            }
        }
        finally
        {
            Com.Release(ref picture);
            Com.Release(ref buffer);
        }
    }

    private void StoppedOnItsOwn(string reason)
    {
        if (_disposed) return;
        Error = reason;
        Release();
        Stopped?.Invoke();
    }

    /// <summary>The reader's callback: each read's answer, on a thread of Media Foundation's.</summary>
    [GeneratedComClass]
    private sealed partial class ReaderCallback(WinCameraSession session) : ISourceReaderCallback, IAgileObject
    {
        public int OnReadSample(int status, uint streamIndex, uint flags, long timestamp, void* sample)
        {
            if (!session._platform.Failed) session.ReadDone(status, flags, timestamp, (IMFSample*)sample);
            return Ole32.NOERROR;
        }

        public int OnFlush(uint streamIndex) => Ole32.NOERROR;

        public int OnEvent(uint streamIndex, void* mediaEvent) => Ole32.NOERROR;
    }
}

/// <summary>A source reader's callback (<c>IMFSourceReaderCallback</c>): each read's answer, on a thread of Media Foundation's.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("deec8d99-fa1d-4d82-84c2-2c8969944867")]
internal unsafe partial interface ISourceReaderCallback
{
    [PreserveSig]
    int OnReadSample(int status, uint streamIndex, uint flags, long timestamp, void* sample);

    [PreserveSig]
    int OnFlush(uint streamIndex);

    [PreserveSig]
    int OnEvent(uint streamIndex, void* mediaEvent);
}
