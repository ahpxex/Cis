using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The devices sound is played on and the streams played on them (mmdeviceapi.h, audioclient.h): the device enumerator,
/// and WASAPI's audio client in shared mode. Slots follow the headers' order after <c>IUnknown</c>'s three.
/// </summary>
internal static unsafe partial class CoreAudio
{
    /// <summary>CLSID_MMDeviceEnumerator.</summary>
    public static readonly Guid EnumeratorCLSID = new(0xBCDE0395, 0xE52F, 0x467C, 0x8E, 0x3D, 0xC4, 0x57, 0x92, 0x91, 0x69, 0x2E);

    /// <summary>
    /// The class of devices that play (<c>DEVINTERFACE_AUDIO_RENDER</c>) as the text
    /// <see cref="ActivateAudioInterfaceAsync"/> takes: a client made of it plays on the default device, and moves with it
    /// as the user chooses another.
    /// </summary>
    public const string DefaultRender = "{E6327CAD-DCEC-4949-AE8A-991E976A79D2}";

    // EDataFlow and ERole.
    public const int FlowRender = 0;
    public const int FlowCapture = 1;
    public const int RoleConsole = 0;

    // DEVICE_STATE_ACTIVE and STGM_READ.
    public const uint StateActive = 0x1;
    public const uint StorageRead = 0;

    // AUDCLNT_SHAREMODE_SHARED, and the streams' flags.
    public const int ShareModeShared = 0;
    public const uint StreamEventCallback = 0x0004_0000;
    public const uint StreamDefaultQualityConversion = 0x0800_0000;
    public const uint StreamAutoConvertPcm = 0x8000_0000;

    /// <summary>WAVE_FORMAT_IEEE_FLOAT.</summary>
    public const ushort FormatIeeeFloat = 3;

    /// <summary>AUDCLNT_E_DEVICE_INVALIDATED: the device was unplugged, turned off or set up anew.</summary>
    public const int DeviceInvalidated = unchecked((int)0x88890004);

    /// <summary>A device's name as the system shows it, with its adapter's (<c>PKEY_Device_FriendlyName</c>).</summary>
    public static readonly Taskbar.PROPERTYKEY FriendlyName = new() { fmtid = new(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0), pid = 14 };

    /// <summary>
    /// Makes an interface of the device (or class of devices) <paramref name="path"/> names, telling
    /// <paramref name="completed"/> (an agile <c>IActivateAudioInterfaceCompletionHandler</c>) on a thread of the system's.
    /// </summary>
    [LibraryImport("mmdevapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int ActivateAudioInterfaceAsync(string path, Guid* iid, void* parameters, void* completed, IActivateAudioInterfaceAsyncOperation** operation);

    /// <summary>Has the multimedia scheduler run this thread as the tasks named so ("Pro Audio"); 0 when it can't.</summary>
    [LibraryImport("avrt.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint AvSetMmThreadCharacteristicsW(string task, uint* index);

    [LibraryImport("avrt.dll")]
    public static partial int AvRevertMmThreadCharacteristics(nint handle);

    /// <summary>A layout of samples (<c>WAVEFORMATEX</c>).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }
}

/// <summary>The audio devices (<c>IMMDeviceEnumerator</c>).</summary>
internal unsafe struct IMMDeviceEnumerator
{
    public static readonly Guid IID = new(0xA95664D2, 0x9614, 0x4F35, 0xA7, 0x46, 0xDE, 0x8D, 0xB6, 0x36, 0x17, 0xE6);

    /// <summary>The devices of <paramref name="flow"/> in <paramref name="states"/>, which the caller owns.</summary>
    public int EnumAudioEndpoints(int flow, uint states, IMMDeviceCollection** devices) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDeviceEnumerator*, int, uint, IMMDeviceCollection**, int>)Com.Slot(ref this, 3))(Com.This(ref this), flow, states, devices);

    /// <summary>The default device of <paramref name="flow"/> for <paramref name="role"/>, which the caller owns; fails without any.</summary>
    public int GetDefaultAudioEndpoint(int flow, int role, IMMDevice** device) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDeviceEnumerator*, int, int, IMMDevice**, int>)Com.Slot(ref this, 4))(Com.This(ref this), flow, role, device);

    /// <summary>The device whose id is <paramref name="id"/>, which the caller owns.</summary>
    public int GetDevice(char* id, IMMDevice** device) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDeviceEnumerator*, char*, IMMDevice**, int>)Com.Slot(ref this, 5))(Com.This(ref this), id, device);

    /// <summary>Tells <paramref name="client"/> (an <c>IMMNotificationClient</c>, which it holds no reference to) as devices come, go and change.</summary>
    public int RegisterEndpointNotificationCallback(void* client) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDeviceEnumerator*, void*, int>)Com.Slot(ref this, 6))(Com.This(ref this), client);

    public int UnregisterEndpointNotificationCallback(void* client) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDeviceEnumerator*, void*, int>)Com.Slot(ref this, 7))(Com.This(ref this), client);
}

/// <summary>A list of audio devices (<c>IMMDeviceCollection</c>).</summary>
internal unsafe struct IMMDeviceCollection
{
    public int GetCount(uint* count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDeviceCollection*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), count);

    /// <summary>The device at <paramref name="index"/>, which the caller owns.</summary>
    public int Item(uint index, IMMDevice** device) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDeviceCollection*, uint, IMMDevice**, int>)Com.Slot(ref this, 4))(Com.This(ref this), index, device);
}

/// <summary>An audio device (<c>IMMDevice</c>).</summary>
internal unsafe struct IMMDevice
{
    /// <summary>Its interface <paramref name="iid"/> (an <see cref="IAudioClient"/>), which the caller owns.</summary>
    public int Activate(Guid* iid, uint context, void* parameters, void** made) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDevice*, Guid*, uint, void*, void**, int>)Com.Slot(ref this, 3))(Com.This(ref this), iid, context, parameters, made);

    /// <summary>Its properties, which the caller owns.</summary>
    public int OpenPropertyStore(uint access, IPropertyStore** properties) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDevice*, uint, IPropertyStore**, int>)Com.Slot(ref this, 4))(Com.This(ref this), access, properties);

    /// <summary>Its id, in memory the caller frees with <c>CoTaskMemFree</c>.</summary>
    public int GetId(char** id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMMDevice*, char**, int>)Com.Slot(ref this, 5))(Com.This(ref this), id);
}

/// <summary>What <see cref="CoreAudio.ActivateAudioInterfaceAsync"/> does (<c>IActivateAudioInterfaceAsyncOperation</c>).</summary>
internal unsafe struct IActivateAudioInterfaceAsyncOperation
{
    /// <summary>How it went, and the interface made, which the caller owns.</summary>
    public int GetActivateResult(int* result, void** made) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IActivateAudioInterfaceAsyncOperation*, int*, void**, int>)Com.Slot(ref this, 3))(Com.This(ref this), result, made);
}

/// <summary>A stream on an audio device (<c>IAudioClient</c>).</summary>
internal unsafe struct IAudioClient
{
    public static readonly Guid IID = new(0x1CB9AD4C, 0xDBFA, 0x4c32, 0xB1, 0x78, 0xC2, 0xF5, 0x68, 0xA7, 0x03, 0xB2);

    /// <summary>Sets the stream up, with a buffer of at least <paramref name="duration"/> (100-nanosecond units).</summary>
    public int Initialize(int shareMode, uint flags, long duration, long period, CoreAudio.WAVEFORMATEX* format, Guid* session) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioClient*, int, uint, long, long, CoreAudio.WAVEFORMATEX*, Guid*, int>)Com.Slot(ref this, 3))(Com.This(ref this), shareMode, flags, duration, period, format, session);

    /// <summary>The buffer's size in frames.</summary>
    public int GetBufferSize(uint* frames) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioClient*, uint*, int>)Com.Slot(ref this, 4))(Com.This(ref this), frames);

    /// <summary>The frames in the buffer still to be played.</summary>
    public int GetCurrentPadding(uint* frames) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioClient*, uint*, int>)Com.Slot(ref this, 6))(Com.This(ref this), frames);

    public int Start() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioClient*, int>)Com.Slot(ref this, 10))(Com.This(ref this));

    /// <summary>Stops it where it is: what the buffer holds plays as it starts again.</summary>
    public int Stop() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioClient*, int>)Com.Slot(ref this, 11))(Com.This(ref this));

    /// <summary>The event signaled each time the device wants more.</summary>
    public int SetEventHandle(nint handle) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioClient*, nint, int>)Com.Slot(ref this, 13))(Com.This(ref this), handle);

    /// <summary>Its service <paramref name="iid"/> (an <see cref="IAudioRenderClient"/>), which the caller owns.</summary>
    public int GetService(Guid* iid, void** service) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioClient*, Guid*, void**, int>)Com.Slot(ref this, 14))(Com.This(ref this), iid, service);
}

/// <summary>Fills an audio client's buffer (<c>IAudioRenderClient</c>).</summary>
internal unsafe struct IAudioRenderClient
{
    public static readonly Guid IID = new(0xF294ACFC, 0x3146, 0x4483, 0xA7, 0xBF, 0xAD, 0xDC, 0xA7, 0xC2, 0x60, 0xE2);

    /// <summary>Memory for the next <paramref name="frames"/> frames, given back with <see cref="ReleaseBuffer"/>.</summary>
    public int GetBuffer(uint frames, byte** data) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioRenderClient*, uint, byte**, int>)Com.Slot(ref this, 3))(Com.This(ref this), frames, data);

    public int ReleaseBuffer(uint frames, uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAudioRenderClient*, uint, uint, int>)Com.Slot(ref this, 4))(Com.This(ref this), frames, flags);
}
