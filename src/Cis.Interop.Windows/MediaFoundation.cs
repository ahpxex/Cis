using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Media Foundation (mfapi.h, mfidl.h, mfreadwrite.h, mfmediaengine.h): the media engine that plays, the device sources
/// of the cameras and microphones, the source reader that reads their samples and the sink writer that encodes a file.
/// </summary>
/// <remarks>
/// Every user of Media Foundation starts it (<see cref="MFStartup"/>) and shuts it down (<see cref="MFShutdown"/>) once
/// done: the two are counted, so each player, camera and recorder pairs its own.
/// </remarks>
internal static unsafe partial class MediaFoundation
{
    private const string Plat = "mfplat.dll";
    private const string Mf = "mf.dll";
    private const string ReadWrite = "mfreadwrite.dll";

    /// <summary>The version an app starts Media Foundation with (MF_VERSION: MF_SDK_VERSION 2, MF_API_VERSION 0x70).</summary>
    public const uint Version = 0x0002_0070;

    /// <summary>Starts all of it, sockets included, for HTTPS sources (MFSTARTUP_FULL).</summary>
    public const uint StartupFull = 0;

    // MF_SOURCE_READER_CONSTANTS: the streams a source reader is asked about.
    public const uint FirstVideoStream = 0xFFFF_FFFC;
    public const uint FirstAudioStream = 0xFFFF_FFFD;
    public const uint AllStreams = 0xFFFF_FFFE;

    // MF_SOURCE_READER_FLAG: what a read says besides its sample.
    public const uint ReaderFlagError = 0x1;
    public const uint ReaderFlagEndOfStream = 0x2;
    public const uint ReaderFlagCurrentMediaTypeChanged = 0x20;

    /// <summary>Audio's role a default device is found for (ERole's eConsole).</summary>
    public const uint RoleConsole = 0;

    /// <summary>MF_E_SHUTDOWN: the object was shut down.</summary>
    public const int MF_E_SHUTDOWN = unchecked((int)0xC00D3E85);

    [LibraryImport(Plat)]
    public static partial int MFStartup(uint version, uint flags);

    [LibraryImport(Plat)]
    public static partial int MFShutdown();

    /// <summary>An attribute store with room for <paramref name="initialSize"/> items, which the caller owns.</summary>
    [LibraryImport(Plat)]
    public static partial int MFCreateAttributes(IMFAttributes** attributes, uint initialSize);

    [LibraryImport(Plat)]
    public static partial int MFCreateMediaType(IMFMediaType** type);

    [LibraryImport(Plat)]
    public static partial int MFCreateSample(IMFSample** sample);

    /// <summary>A buffer in system memory of <paramref name="maxLength"/> bytes, which the caller owns.</summary>
    [LibraryImport(Plat)]
    public static partial int MFCreateMemoryBuffer(uint maxLength, IMFMediaBuffer** buffer);

    /// <summary>A manager handing a Direct3D 11 device to Media Foundation, and the token its device is reset with.</summary>
    [LibraryImport(Plat)]
    public static partial int MFCreateDXGIDeviceManager(uint* resetToken, IMFDXGIDeviceManager** manager);

    /// <summary>
    /// The capture devices of the kind <paramref name="attributes"/> say (<see cref="DevSourceType"/>): an array of
    /// <paramref name="count"/> activation objects, each the caller's to release, the array freed with
    /// <c>CoTaskMemFree</c>.
    /// </summary>
    [LibraryImport(Mf)]
    public static partial int MFEnumDeviceSources(IMFAttributes* attributes, IMFActivate*** activates, uint* count);

    /// <summary>The source of the capture device <paramref name="attributes"/> name, or the default one of a role for audio.</summary>
    [LibraryImport(Mf)]
    public static partial int MFCreateDeviceSource(IMFAttributes* attributes, IMFMediaSource** source);

    [LibraryImport(ReadWrite)]
    public static partial int MFCreateSourceReaderFromMediaSource(IMFMediaSource* source, IMFAttributes* attributes, IMFSourceReader** reader);

    [LibraryImport(ReadWrite, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MFCreateSourceReaderFromURL(string url, IMFAttributes* attributes, IMFSourceReader** reader);

    [LibraryImport(ReadWrite, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MFCreateSinkWriterFromURL(string url, void* byteStream, IMFAttributes* attributes, IMFSinkWriter** writer);

    // ---- attributes' keys and values ---------------------------------------------------------------------------

    /// <summary>MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE: which kind of capture device.</summary>
    public static readonly Guid DevSourceType = new(0xc60ac5fe, 0x252a, 0x478f, 0xa0, 0xef, 0xbc, 0x8f, 0xa5, 0xf7, 0xca, 0xd3);

    /// <summary>MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID: cameras.</summary>
    public static readonly Guid DevSourceVideoCapture = new(0x8ac3587a, 0x4ae7, 0x42d8, 0x99, 0xe0, 0x0a, 0x60, 0x13, 0xee, 0xf9, 0x0f);

    /// <summary>MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_AUDCAP_GUID: microphones.</summary>
    public static readonly Guid DevSourceAudioCapture = new(0x14dd9a1c, 0x7cff, 0x41be, 0xb1, 0xb9, 0xba, 0x1a, 0xc6, 0xec, 0xb5, 0x71);

    /// <summary>MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME: a device's name as the system shows it.</summary>
    public static readonly Guid DevSourceFriendlyName = new(0x60d0e559, 0x52f8, 0x4fa2, 0xbb, 0xce, 0xac, 0xdb, 0x34, 0xa8, 0xec, 0x01);

    /// <summary>MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK: a camera's device interface path, which names it.</summary>
    public static readonly Guid DevSourceVideoSymbolicLink = new(0x58f0aad8, 0x22bf, 0x4f8a, 0xbb, 0x3d, 0xd2, 0xc4, 0x97, 0x8c, 0x6e, 0x2f);

    /// <summary>MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_AUDCAP_ROLE: the role whose default microphone a source is made of.</summary>
    public static readonly Guid DevSourceAudioRole = new(0xbc9d118e, 0x8c67, 0x4a18, 0x85, 0xd4, 0x12, 0xd3, 0x00, 0x40, 0x05, 0x52);

    /// <summary>MF_SOURCE_READER_ASYNC_CALLBACK: the reader's samples go to this <c>IMFSourceReaderCallback</c>.</summary>
    public static readonly Guid SourceReaderAsyncCallback = new(0x1e3dbeac, 0xbb43, 0x4c35, 0xb5, 0x07, 0xcd, 0x64, 0x44, 0x64, 0xc9, 0x65);

    /// <summary>MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING: the reader converts video to the format asked (RGB32).</summary>
    public static readonly Guid SourceReaderAdvancedVideoProcessing = new(0x0f81da2c, 0xb537, 0x4672, 0xa8, 0xb2, 0xa6, 0x81, 0xb1, 0x73, 0x07, 0xa3);

    /// <summary>MF_TRANSCODE_CONTAINERTYPE: the container a sink writer writes, whatever the file's extension.</summary>
    public static readonly Guid TranscodeContainerType = new(0x150ff23f, 0x4abc, 0x478b, 0xac, 0x4f, 0xe1, 0x91, 0x6f, 0xba, 0x1c, 0xca);

    /// <summary>MF_SINK_WRITER_DISABLE_THROTTLING: writing doesn't wait for a stream ahead of what is encoded.</summary>
    public static readonly Guid SinkWriterDisableThrottling = new(0x08b845d8, 0x2b74, 0x4afe, 0x9d, 0x53, 0xbe, 0x16, 0xd2, 0xd5, 0xae, 0x4f);

    /// <summary>MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS: the GPU's encoders are used where they can be.</summary>
    public static readonly Guid EnableHardwareTransforms = new(0xa634a91c, 0x822b, 0x41b9, 0xa4, 0x94, 0x4d, 0xe4, 0x64, 0x36, 0x12, 0xb0);

    /// <summary>MF_LOW_LATENCY: an encoder gives each picture as it can, holding none back for later ones.</summary>
    public static readonly Guid LowLatency = new(0x9c27891a, 0xed7a, 0x40e1, 0x88, 0xe8, 0xb2, 0x27, 0x27, 0xa0, 0x24, 0xee);

    /// <summary>MFTranscodeContainerType_MPEG4.</summary>
    public static readonly Guid ContainerMpeg4 = new(0xdc6cd05d, 0xb9d0, 0x40ef, 0xbd, 0x35, 0xfa, 0x62, 0x2c, 0x1a, 0xb2, 0x8a);

    // Media types' attributes (mfapi.h).
    public static readonly Guid MajorType = new(0x48eba18e, 0xf8c9, 0x4687, 0xbf, 0x11, 0x0a, 0x74, 0xc9, 0xf9, 0x6a, 0x8f);
    public static readonly Guid Subtype = new(0xf7e34c9a, 0x42e8, 0x4714, 0xb7, 0x4b, 0xcb, 0x29, 0xd7, 0x2c, 0x35, 0xe5);
    public static readonly Guid FrameSize = new(0x1652c33d, 0xd6b2, 0x4012, 0xb8, 0x34, 0x72, 0x03, 0x08, 0x49, 0xa3, 0x7d);
    public static readonly Guid DefaultStride = new(0x644b4e48, 0x1e02, 0x4516, 0xb0, 0xeb, 0xc0, 0x1c, 0xa9, 0xd4, 0x9a, 0xc6);
    public static readonly Guid FrameRate = new(0xc459a2e8, 0x3d2c, 0x4e44, 0xb1, 0x32, 0xfe, 0xe5, 0x15, 0x6c, 0x7b, 0xb0);
    public static readonly Guid PixelAspectRatio = new(0xc6376a1e, 0x8d0a, 0x4027, 0xbe, 0x45, 0x6d, 0x9a, 0x0a, 0xd3, 0x9b, 0xb6);
    public static readonly Guid AverageBitRate = new(0x20332624, 0xfb0d, 0x4d9e, 0xbd, 0x0d, 0xcb, 0xf6, 0x78, 0x6c, 0x10, 0x2e);

    /// <summary>MF_MT_INTERLACE_MODE: 2 for whole pictures (MFVideoInterlace_Progressive).</summary>
    public static readonly Guid InterlaceMode = new(0xe2724bb8, 0xe676, 0x4806, 0xb4, 0xb2, 0xa8, 0xd6, 0xef, 0xb4, 0x4c, 0xcd);

    // How the colors are written: BT.709's are MFVideoTransFunc_709 (5), MFVideoPrimaries_BT709 (2) and MFVideoTransferMatrix_BT709 (1).
    public static readonly Guid TransferFunction = new(0x5fb0fce9, 0xbe5c, 0x4935, 0xa8, 0x11, 0xec, 0x83, 0x8f, 0x8e, 0xed, 0x93);
    public static readonly Guid VideoPrimaries = new(0xdbfbe4d7, 0x0740, 0x4ee0, 0x81, 0x92, 0x85, 0x0a, 0xb0, 0xe2, 0x19, 0x35);
    public static readonly Guid YuvMatrix = new(0x3e23d450, 0x2c75, 0x4d25, 0xa0, 0x0e, 0xb9, 0x16, 0x70, 0xd1, 0x23, 0x27);

    /// <summary>MF_MT_VIDEO_NOMINAL_RANGE: 1 for 0 to 255, 2 for 16 to 235.</summary>
    public static readonly Guid NominalRange = new(0xc21b8ee5, 0xb956, 0x4071, 0x8d, 0xaf, 0x32, 0x5e, 0xdf, 0x5c, 0xab, 0x11);

    public static readonly Guid AudioSamplesPerSecond = new(0x5faeeae7, 0x0290, 0x4c31, 0x9e, 0x8a, 0xc5, 0x34, 0xf6, 0x8d, 0x9d, 0xba);
    public static readonly Guid AudioChannels = new(0x37e48bf5, 0x645e, 0x4c5b, 0x89, 0xde, 0xad, 0xa9, 0xe2, 0x9b, 0x69, 0x6a);
    public static readonly Guid AudioBitsPerSample = new(0xf2deb57f, 0x40fa, 0x4764, 0xaa, 0x33, 0xed, 0x4f, 0x2d, 0x1f, 0xf6, 0x69);
    public static readonly Guid AudioBlockAlignment = new(0x322de230, 0x9eeb, 0x43bd, 0xab, 0x7a, 0xff, 0x41, 0x22, 0x51, 0x54, 0x1d);
    public static readonly Guid AudioAverageBytesPerSecond = new(0x1aab75c8, 0xcfef, 0x451c, 0xab, 0x95, 0xac, 0x03, 0x4b, 0x8e, 0x17, 0x31);
    public static readonly Guid AllSamplesIndependent = new(0xc9173739, 0x5e56, 0x461c, 0xb7, 0x13, 0x46, 0xfb, 0x99, 0x5c, 0xb9, 0x5f);

    // Major types and formats: a FourCC or Direct3D format in the base GUID {xxxxxxxx-0000-0010-8000-00AA00389B71}.
    public static readonly Guid MediaTypeAudio = FormatGuid(0x73647561);
    public static readonly Guid MediaTypeVideo = FormatGuid(0x73646976);

    /// <summary>MFVideoFormat_RGB32: 32-bit BGRX (D3DFMT_X8R8G8B8), the fourth byte unset.</summary>
    public static readonly Guid VideoFormatRgb32 = FormatGuid(22);

    /// <summary>MFVideoFormat_H264.</summary>
    public static readonly Guid VideoFormatH264 = FormatGuid(0x34363248);

    /// <summary>MFAudioFormat_Float: 32-bit samples from -1 to 1 (WAVE_FORMAT_IEEE_FLOAT).</summary>
    public static readonly Guid AudioFormatFloat = FormatGuid(3);

    /// <summary>MFAudioFormat_PCM: integer samples (WAVE_FORMAT_PCM).</summary>
    public static readonly Guid AudioFormatPcm = FormatGuid(1);

    /// <summary>MFAudioFormat_AAC (WAVE_FORMAT_MPEG_HEAAC).</summary>
    public static readonly Guid AudioFormatAac = FormatGuid(0x1610);

    private static Guid FormatGuid(uint format) => new(format, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
}

/// <summary>A store of attributes keyed by GUID (<c>IMFAttributes</c>), which media types, samples and activation objects are too.</summary>
internal unsafe struct IMFAttributes
{
    public int GetUINT32(Guid* key, uint* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, uint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), key, value);

    public int GetUINT64(Guid* key, ulong* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, ulong*, int>)Com.Slot(ref this, 8))(Com.This(ref this), key, value);

    public int GetGUID(Guid* key, Guid* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, Guid*, int>)Com.Slot(ref this, 10))(Com.This(ref this), key, value);

    /// <summary>A string value, in memory the caller frees with <c>CoTaskMemFree</c>.</summary>
    public int GetAllocatedString(Guid* key, char** value, uint* length) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, char**, uint*, int>)Com.Slot(ref this, 13))(Com.This(ref this), key, value, length);

    public int SetUINT32(Guid* key, uint value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, uint, int>)Com.Slot(ref this, 21))(Com.This(ref this), key, value);

    public int SetUINT64(Guid* key, ulong value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, ulong, int>)Com.Slot(ref this, 22))(Com.This(ref this), key, value);

    public int SetGUID(Guid* key, Guid* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, Guid*, int>)Com.Slot(ref this, 24))(Com.This(ref this), key, value);

    public int SetString(Guid* key, char* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, char*, int>)Com.Slot(ref this, 25))(Com.This(ref this), key, value);

    /// <summary>Stores an object, which the store keeps a reference to.</summary>
    public int SetUnknown(Guid* key, void* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFAttributes*, Guid*, void*, int>)Com.Slot(ref this, 27))(Com.This(ref this), key, value);

    /// <summary>The string under <paramref name="key"/>, or null where it has none.</summary>
    public string? ReadString(Guid key)
    {
        char* value = null;
        uint length;
        if (GetAllocatedString(&key, &value, &length) < 0) return null;
        try
        {
            return new string(value, 0, (int)length);
        }
        finally
        {
            Ole32.CoTaskMemFree(value);
        }
    }

    public void Set(Guid key, uint value) => Com.ThrowIfFailed(SetUINT32(&key, value), "IMFAttributes::SetUINT32");

    public void Set(Guid key, Guid value) => Com.ThrowIfFailed(SetGUID(&key, &value), "IMFAttributes::SetGUID");

    /// <summary>Stores two 32-bit values in one 64-bit one, the first in the high half (as <c>MFSetAttributeSize</c> does).</summary>
    public void SetPair(Guid key, uint high, uint low) => Com.ThrowIfFailed(SetUINT64(&key, ((ulong)high << 32) | low), "IMFAttributes::SetUINT64");

    public void Set(Guid key, string value)
    {
        fixed (char* chars = value) Com.ThrowIfFailed(SetString(&key, chars), "IMFAttributes::SetString");
    }

    /// <summary>The two 32-bit values stored in one 64-bit one (as <c>MFGetAttributeSize</c> reads them), or null where it has none.</summary>
    public (uint High, uint Low)? ReadPair(Guid key)
    {
        ulong value;
        return GetUINT64(&key, &value) >= 0 ? ((uint)(value >> 32), (uint)value) : null;
    }

    /// <summary>The 32-bit value under <paramref name="key"/>, or null where it has none.</summary>
    public uint? ReadUInt32(Guid key)
    {
        uint value;
        return GetUINT32(&key, &value) >= 0 ? value : null;
    }

    public void SetObject(Guid key, void* value) => Com.ThrowIfFailed(SetUnknown(&key, value), "IMFAttributes::SetUnknown");
}

/// <summary>An object that makes another when asked (<c>IMFActivate</c>): here a capture device, whose attributes name it.</summary>
internal unsafe struct IMFActivate
{
    public static readonly Guid IID = new(0x7FEE9E9A, 0x4A89, 0x47a6, 0x89, 0x9C, 0xB6, 0xA5, 0x3A, 0x70, 0xFB, 0x67);

    public IMFAttributes* Attributes => (IMFAttributes*)Com.This(ref this);

    /// <summary>The object, as <paramref name="iid"/>, which the caller owns.</summary>
    public int ActivateObject(Guid* iid, void** obj) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFActivate*, Guid*, void**, int>)Com.Slot(ref this, 33))(Com.This(ref this), iid, obj);

    /// <summary>Shuts down the object made, letting go of the device.</summary>
    public int ShutdownObject() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFActivate*, int>)Com.Slot(ref this, 34))(Com.This(ref this));
}

/// <summary>A media type (<c>IMFMediaType</c>): its attributes, which <see cref="Attributes"/> reads and writes.</summary>
internal unsafe struct IMFMediaType
{
    public IMFAttributes* Attributes => (IMFAttributes*)Com.This(ref this);
}

/// <summary>A sample (<c>IMFSample</c>): a time, a duration and the buffers holding its data.</summary>
internal unsafe struct IMFSample
{
    public int GetSampleTime(long* time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSample*, long*, int>)Com.Slot(ref this, 35))(Com.This(ref this), time);

    /// <summary>Sets its time, in 100-nanosecond units.</summary>
    public int SetSampleTime(long time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSample*, long, int>)Com.Slot(ref this, 36))(Com.This(ref this), time);

    public int SetSampleDuration(long duration) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSample*, long, int>)Com.Slot(ref this, 38))(Com.This(ref this), duration);

    public int GetBufferCount(uint* count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSample*, uint*, int>)Com.Slot(ref this, 39))(Com.This(ref this), count);

    /// <summary>Its buffer at <paramref name="index"/>, which the caller owns.</summary>
    public int GetBufferByIndex(uint index, IMFMediaBuffer** buffer) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSample*, uint, IMFMediaBuffer**, int>)Com.Slot(ref this, 40))(Com.This(ref this), index, buffer);

    /// <summary>Its data in one buffer (the one it has, when it has one), which the caller owns.</summary>
    public int ConvertToContiguousBuffer(IMFMediaBuffer** buffer) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSample*, IMFMediaBuffer**, int>)Com.Slot(ref this, 41))(Com.This(ref this), buffer);

    /// <summary>Adds a buffer, which the sample keeps a reference to.</summary>
    public int AddBuffer(IMFMediaBuffer* buffer) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSample*, IMFMediaBuffer*, int>)Com.Slot(ref this, 42))(Com.This(ref this), buffer);
}

/// <summary>A buffer of media data (<c>IMFMediaBuffer</c>).</summary>
internal unsafe struct IMFMediaBuffer
{
    /// <summary>Its memory, until <see cref="Unlock"/>: how many bytes it may hold and how many it does.</summary>
    public int Lock(byte** data, uint* maxLength, uint* currentLength) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaBuffer*, byte**, uint*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), data, maxLength, currentLength);

    public int Unlock() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaBuffer*, int>)Com.Slot(ref this, 4))(Com.This(ref this));

    public int SetCurrentLength(uint length) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaBuffer*, uint, int>)Com.Slot(ref this, 6))(Com.This(ref this), length);
}

/// <summary>A buffer holding a picture (<c>IMF2DBuffer</c>): its first row and the bytes from one row to the next, negative bottom-up.</summary>
internal unsafe struct IMF2DBuffer
{
    public static readonly Guid IID = new(0x7DC9D5F9, 0x9ED9, 0x44ec, 0x9B, 0xBF, 0x06, 0x00, 0xBB, 0x58, 0x9F, 0xBB);

    /// <summary>Its first row and pitch, until <see cref="Unlock2D"/>.</summary>
    public int Lock2D(byte** scanline0, int* pitch) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMF2DBuffer*, byte**, int*, int>)Com.Slot(ref this, 3))(Com.This(ref this), scanline0, pitch);

    public int Unlock2D() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMF2DBuffer*, int>)Com.Slot(ref this, 4))(Com.This(ref this));
}

/// <summary>An event a source or reader tells (<c>IMFMediaEvent</c>): its type and the status it carries.</summary>
internal unsafe struct IMFMediaEvent
{
    /// <summary>Its type (MediaEventType: MEError, MEVideoCaptureDeviceRemoved, …).</summary>
    public int GetEventType(uint* type) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEvent*, uint*, int>)Com.Slot(ref this, 33))(Com.This(ref this), type);

    /// <summary>The status it tells: a failure when it says something failed.</summary>
    public int GetStatus(int* status) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEvent*, int*, int>)Com.Slot(ref this, 35))(Com.This(ref this), status);
}

/// <summary>A source of media (<c>IMFMediaSource</c>): here a capture device's.</summary>
internal unsafe struct IMFMediaSource
{
    public static readonly Guid IID = new(0x279a808d, 0xaec7, 0x40c8, 0x9c, 0x6b, 0xa6, 0xb4, 0x92, 0xc7, 0x8a, 0x66);

    /// <summary>Shuts it down, letting go of its device; it can't be used after.</summary>
    public int Shutdown() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaSource*, int>)Com.Slot(ref this, 12))(Com.This(ref this));
}

/// <summary>
/// Reads a source's samples, decoded and converted to the type asked (<c>IMFSourceReader</c>); with an async callback
/// (<see cref="MediaFoundation.SourceReaderAsyncCallback"/>) each read is answered there, on a thread of Media
/// Foundation's.
/// </summary>
internal unsafe struct IMFSourceReader
{
    public int SetStreamSelection(uint stream, int selected) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSourceReader*, uint, int, int>)Com.Slot(ref this, 4))(Com.This(ref this), stream, selected);

    /// <summary>The type the reader gives the stream's samples in now, which the caller owns.</summary>
    public int GetCurrentMediaType(uint stream, IMFMediaType** type) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSourceReader*, uint, IMFMediaType**, int>)Com.Slot(ref this, 6))(Com.This(ref this), stream, type);

    /// <summary>Asks the reader to give the stream's samples in <paramref name="type"/>, converting what it can.</summary>
    public int SetCurrentMediaType(uint stream, uint* reserved, IMFMediaType* type) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSourceReader*, uint, uint*, IMFMediaType*, int>)Com.Slot(ref this, 7))(Com.This(ref this), stream, reserved, type);

    /// <summary>Asks for the stream's next sample: in async mode every out pointer is null, and the callback answers.</summary>
    public int ReadSample(uint stream, uint control, uint* actualStream, uint* flags, long* timestamp, IMFSample** sample) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSourceReader*, uint, uint, uint*, uint*, long*, IMFSample**, int>)Com.Slot(ref this, 9))(Com.This(ref this), stream, control, actualStream, flags, timestamp, sample);
}

/// <summary>Encodes samples into a file (<c>IMFSinkWriter</c>): streams added, then written, then finalized.</summary>
internal unsafe struct IMFSinkWriter
{
    /// <summary>Adds a stream written as <paramref name="type"/> (the encoded type), giving its index.</summary>
    public int AddStream(IMFMediaType* type, uint* index) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSinkWriter*, IMFMediaType*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), type, index);

    /// <summary>The type samples come to the stream in; the writer adds the encoder in between.</summary>
    public int SetInputMediaType(uint stream, IMFMediaType* type, IMFAttributes* encodingParameters) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSinkWriter*, uint, IMFMediaType*, IMFAttributes*, int>)Com.Slot(ref this, 4))(Com.This(ref this), stream, type, encodingParameters);

    public int BeginWriting() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSinkWriter*, int>)Com.Slot(ref this, 5))(Com.This(ref this));

    public int WriteSample(uint stream, IMFSample* sample) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSinkWriter*, uint, IMFSample*, int>)Com.Slot(ref this, 6))(Com.This(ref this), stream, sample);

    /// <summary>Encodes what is left and finishes the file; it is complete when this returns.</summary>
    public int FinalizeWriting() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSinkWriter*, int>)Com.Slot(ref this, 11))(Com.This(ref this));

    /// <summary>How far the stream is; <c>cb</c> of <paramref name="statistics"/> is its size.</summary>
    public int GetStatistics(uint stream, MF_SINK_WRITER_STATISTICS* statistics) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFSinkWriter*, uint, MF_SINK_WRITER_STATISTICS*, int>)Com.Slot(ref this, 13))(Com.This(ref this), stream, statistics);
}

/// <summary>What a sink writer took, encoded and wrote of a stream.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MF_SINK_WRITER_STATISTICS
{
    public uint cb;
    public long llLastTimestampReceived;
    public long llLastTimestampEncoded;
    public long llLastTimestampProcessed;
    public long llLastStreamTickReceived;
    public long llLastSinkSampleRequest;
    public ulong qwNumSamplesReceived;
    public ulong qwNumSamplesEncoded;
    public ulong qwNumSamplesProcessed;
    public ulong qwNumStreamTicksReceived;

    /// <summary>The bytes of the samples waiting to be encoded.</summary>
    public uint dwByteCountQueued;
    public ulong qwByteCountProcessed;
    public uint dwNumOutstandingSinkSampleRequests;
    public uint dwAverageSampleRateReceived;
    public uint dwAverageSampleRateEncoded;
    public uint dwAverageSampleRateProcessed;
}

/// <summary>Hands a Direct3D 11 device to Media Foundation (<c>IMFDXGIDeviceManager</c>).</summary>
internal unsafe struct IMFDXGIDeviceManager
{
    /// <summary>Sets the device, which the device must be multithread protected for, with the token it was made with.</summary>
    public int ResetDevice(void* device, uint resetToken) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFDXGIDeviceManager*, void*, uint, int>)Com.Slot(ref this, 7))(Com.This(ref this), device, resetToken);
}

/// <summary>
/// The media engine (<c>IMFMediaEngine</c>, mfmediaengine.h): an HTML media element's model, in frame-server mode when
/// made without a window, so the app takes each picture (<see cref="OnVideoStreamTick"/>, <see cref="TransferVideoFrame"/>).
/// Its events go to the <c>IMFMediaEngineNotify</c> it was made with, on a thread of its own.
/// </summary>
internal unsafe struct IMFMediaEngine
{
    // MF_MEDIA_ENGINE_EVENT.
    public const uint EventLoadStart = 1;
    public const uint EventError = 5;
    public const uint EventPlay = 8;
    public const uint EventPause = 9;
    public const uint EventLoadedMetadata = 10;
    public const uint EventLoadedData = 11;
    public const uint EventPlaying = 13;
    public const uint EventCanPlay = 14;
    public const uint EventSeeking = 16;
    public const uint EventSeeked = 17;
    public const uint EventEnded = 19;
    public const uint EventDurationChange = 21;
    public const uint EventFormatChange = 1000;
    public const uint EventFirstFrameReady = 1009;

    // MF_MEDIA_ENGINE_ERR.
    public const ushort ErrorAborted = 1;
    public const ushort ErrorNetwork = 2;
    public const ushort ErrorDecode = 3;
    public const ushort ErrorSourceNotSupported = 4;
    public const ushort ErrorEncrypted = 5;

    // MF_MEDIA_ENGINE_PRELOAD.
    public const int PreloadAutomatic = 4;

    // MF_MEDIA_ENGINE_CREATEFLAGS.
    public const uint CreateAudioOnly = 0x1;

    /// <summary>CLSID_MFMediaEngineClassFactory.</summary>
    public static readonly Guid ClassFactoryCLSID = new(0xb44392da, 0x499b, 0x446b, 0xa4, 0xcb, 0x00, 0x5f, 0xea, 0xd0, 0xe6, 0xd5);

    /// <summary>MF_MEDIA_ENGINE_CALLBACK: the engine's <c>IMFMediaEngineNotify</c>.</summary>
    public static readonly Guid CallbackAttribute = new(0xc60381b8, 0x83a4, 0x41f8, 0xa3, 0xd0, 0xde, 0x05, 0x07, 0x68, 0x49, 0xa9);

    /// <summary>MF_MEDIA_ENGINE_DXGI_MANAGER: the device it decodes and converts pictures on.</summary>
    public static readonly Guid DxgiManagerAttribute = new(0x065702da, 0x1094, 0x486d, 0x86, 0x17, 0xee, 0x7c, 0xc4, 0xee, 0x46, 0x48);

    /// <summary>MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT: the DXGI format of the pictures it transfers.</summary>
    public static readonly Guid VideoOutputFormatAttribute = new(0x5066893c, 0x8cf9, 0x42bc, 0x8b, 0x8a, 0x47, 0x22, 0x12, 0xe5, 0x27, 0x26);

    /// <summary>The engine's error now (<c>IMFMediaError</c>, the caller's), or null without one.</summary>
    public int GetError(IMFMediaError** error) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, IMFMediaError**, int>)Com.Slot(ref this, 3))(Com.This(ref this), error);

    /// <summary>Sets the source's URL (a <c>BSTR</c>) and starts loading it.</summary>
    public int SetSource(char* url) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, char*, int>)Com.Slot(ref this, 6))(Com.This(ref this), url);

    public int SetPreload(int preload) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int, int>)Com.Slot(ref this, 10))(Com.This(ref this), preload);

    /// <summary>Where it plays now, in seconds.</summary>
    public double GetCurrentTime() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, double>)Com.Slot(ref this, 16))(Com.This(ref this));

    /// <summary>Seeks to <paramref name="seconds"/>; <see cref="EventSeeked"/> tells when it is there.</summary>
    public int SetCurrentTime(double seconds) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, double, int>)Com.Slot(ref this, 17))(Com.This(ref this), seconds);

    /// <summary>The duration in seconds: NaN until known, infinite for a live stream.</summary>
    public double GetDuration() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, double>)Com.Slot(ref this, 19))(Com.This(ref this));

    public int SetDefaultPlaybackRate(double rate) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, double, int>)Com.Slot(ref this, 22))(Com.This(ref this), rate);

    public int SetPlaybackRate(double rate) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, double, int>)Com.Slot(ref this, 24))(Com.This(ref this), rate);

    public int SetAutoPlay(int autoPlay) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int, int>)Com.Slot(ref this, 29))(Com.This(ref this), autoPlay);

    public int SetLoop(int loop) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int, int>)Com.Slot(ref this, 31))(Com.This(ref this), loop);

    public int Play() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int>)Com.Slot(ref this, 32))(Com.This(ref this));

    public int Pause() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int>)Com.Slot(ref this, 33))(Com.This(ref this));

    public int SetMuted(int muted) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int, int>)Com.Slot(ref this, 35))(Com.This(ref this), muted);

    public int SetVolume(double volume) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, double, int>)Com.Slot(ref this, 37))(Com.This(ref this), volume);

    /// <summary>Whether the source has video (nonzero).</summary>
    public int HasVideo() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int>)Com.Slot(ref this, 38))(Com.This(ref this));

    /// <summary>The video's size in pixels as it shows, its aspect ratio applied (720 × 480 at 4:3 is 640 × 480).</summary>
    public int GetNativeVideoSize(uint* width, uint* height) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, uint*, uint*, int>)Com.Slot(ref this, 40))(Com.This(ref this), width, height);

    /// <summary>Stops it and lets go of what it holds: it tells nothing more, and can't be used after.</summary>
    public int Shutdown() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, int>)Com.Slot(ref this, 42))(Com.This(ref this));

    /// <summary>
    /// Copies the picture due now into <paramref name="destination"/> (a Direct3D 11 texture, or a WIC bitmap when the
    /// engine has no device), scaled into <paramref name="destinationRect"/>.
    /// </summary>
    public int TransferVideoFrame(void* destination, MFVideoNormalizedRect* source, User32.RECT* destinationRect, MFARGB* border) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, void*, MFVideoNormalizedRect*, User32.RECT*, MFARGB*, int>)Com.Slot(ref this, 43))(Com.This(ref this), destination, source, destinationRect, border);

    /// <summary>
    /// <see cref="Ole32.NOERROR"/> when a picture is due that wasn't transferred yet, giving its presentation time in
    /// 100-nanosecond units; <see cref="Ole32.FALSE_RESULT"/> when there is none.
    /// </summary>
    public int OnVideoStreamTick(long* presentationTime) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngine*, long*, int>)Com.Slot(ref this, 44))(Com.This(ref this), presentationTime);
}

/// <summary>Where a media engine's sound goes (<c>IMFMediaEngineAudioEndpointId</c>, Windows 10 1709 on).</summary>
internal unsafe struct IMFMediaEngineAudioEndpointId
{
    public static readonly Guid IID = new(0x7a3bac98, 0x0e76, 0x49fb, 0x8c, 0x20, 0x8a, 0x86, 0xfd, 0x98, 0xea, 0xf2);

    /// <summary>The audio device by its id; null for the default.</summary>
    public int SetAudioEndpointId(char* id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngineAudioEndpointId*, char*, int>)Com.Slot(ref this, 3))(Com.This(ref this), id);
}

/// <summary>Makes media engines (<c>IMFMediaEngineClassFactory</c>).</summary>
internal unsafe struct IMFMediaEngineClassFactory
{
    public static readonly Guid IID = new(0x4D645ACE, 0x26AA, 0x4688, 0x9B, 0xE1, 0xDF, 0x35, 0x16, 0x99, 0x0B, 0x93);

    /// <summary>An engine with <paramref name="attributes"/> (its callback, device, format), which the caller owns.</summary>
    public int CreateInstance(uint flags, IMFAttributes* attributes, IMFMediaEngine** engine) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaEngineClassFactory*, uint, IMFAttributes*, IMFMediaEngine**, int>)Com.Slot(ref this, 3))(Com.This(ref this), flags, attributes, engine);
}

/// <summary>What went wrong in a media engine (<c>IMFMediaError</c>).</summary>
internal unsafe struct IMFMediaError
{
    /// <summary>The kind (MF_MEDIA_ENGINE_ERR).</summary>
    public ushort GetErrorCode() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaError*, ushort>)Com.Slot(ref this, 3))(Com.This(ref this));

    /// <summary>The HRESULT underneath it.</summary>
    public int GetExtendedErrorCode() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMFMediaError*, int>)Com.Slot(ref this, 4))(Com.This(ref this));
}

/// <summary>A part of a picture, from 0 to 1 across and down (<c>MFVideoNormalizedRect</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MFVideoNormalizedRect
{
    public float Left;
    public float Top;
    public float Right;
    public float Bottom;
}

/// <summary>A color as Media Foundation gives a border's (<c>MFARGB</c>): blue, green, red, alpha.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MFARGB
{
    public byte Blue;
    public byte Green;
    public byte Red;
    public byte Alpha;
}

/// <summary>
/// The Windows Imaging Component's bitmaps (wincodec.h): what a media engine without a Direct3D device transfers its
/// pictures into.
/// </summary>
internal static class WindowsImaging
{
    /// <summary>CLSID_WICImagingFactory.</summary>
    public static readonly Guid FactoryCLSID = new(0xcacaf262, 0x9370, 0x4615, 0xa1, 0x3b, 0x9f, 0x55, 0x39, 0xda, 0x4c, 0x0a);

    /// <summary>GUID_WICPixelFormat32bppBGRA.</summary>
    public static readonly Guid PixelFormat32bppBgra = new(0x6fddc324, 0x4e03, 0x4bfe, 0xb1, 0x85, 0x3d, 0x77, 0x76, 0x8d, 0xc9, 0x0f);

    /// <summary>WICBitmapCacheOnLoad: the bitmap's memory is its own, made at once.</summary>
    public const int CacheOnLoad = 2;
}

/// <summary>Makes WIC bitmaps (<c>IWICImagingFactory</c>).</summary>
internal unsafe struct IWICImagingFactory
{
    public static readonly Guid IID = new(0xec5ec8a9, 0xc395, 0x4314, 0x9c, 0x77, 0x54, 0xd7, 0xa9, 0x35, 0xff, 0x70);

    /// <summary>A bitmap of <paramref name="width"/> by <paramref name="height"/> pixels of <paramref name="format"/>, which the caller owns.</summary>
    public int CreateBitmap(uint width, uint height, Guid* format, int cacheOption, IWICBitmap** bitmap) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IWICImagingFactory*, uint, uint, Guid*, int, IWICBitmap**, int>)Com.Slot(ref this, 17))(Com.This(ref this), width, height, format, cacheOption, bitmap);
}

/// <summary>A bitmap in memory (<c>IWICBitmap</c>), read by copying its pixels out.</summary>
internal unsafe struct IWICBitmap
{
    /// <summary>Copies its pixels (all of them when <paramref name="rect"/> is null) into <paramref name="buffer"/>, rows <paramref name="stride"/> bytes apart.</summary>
    public int CopyPixels(void* rect, uint stride, uint bufferSize, byte* buffer) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IWICBitmap*, void*, uint, uint, byte*, int>)Com.Slot(ref this, 7))(Com.This(ref this), rect, stride, bufferSize, buffer);
}
