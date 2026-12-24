using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>CoreAudio's description of a stream of sound (CoreAudioBaseTypes.h: <c>AudioStreamBasicDescription</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioStreamBasicDescription
{
    /// <summary>kAudioFormatLinearPCM: 'lpcm'.</summary>
    public const uint LinearPcm = 0x6C70636D;

    /// <summary>kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked.</summary>
    public const uint PackedFloat = 1 | 8;

    public double SampleRate;
    public uint FormatId;
    public uint FormatFlags;
    public uint BytesPerPacket;
    public uint FramesPerPacket;
    public uint BytesPerFrame;
    public uint ChannelsPerFrame;
    public uint BitsPerChannel;
    public uint Reserved;

    /// <summary>Interleaved 32-bit float samples.</summary>
    public static AudioStreamBasicDescription Float(int sampleRate, int channels) => new()
    {
        SampleRate = sampleRate,
        FormatId = LinearPcm,
        FormatFlags = PackedFloat,
        BytesPerPacket = (uint)(channels * sizeof(float)),
        FramesPerPacket = 1,
        BytesPerFrame = (uint)(channels * sizeof(float)),
        ChannelsPerFrame = (uint)channels,
        BitsPerChannel = 32,
    };
}

/// <summary>Bindings to CoreAudio's hardware objects: the audio devices, what they are called, and which is the default.</summary>
internal static unsafe partial class CoreAudio
{
    /// <summary>kAudioObjectSystemObject.</summary>
    public const uint SystemObject = 1;

    public const uint ScopeGlobal = 0x676C6F62; // 'glob'
    public const uint ScopeOutput = 0x6F757470; // 'outp'

    public const uint Devices = 0x64657623; // 'dev#'
    public const uint DefaultOutputDevice = 0x644F7574; // 'dOut'
    public const uint DefaultInputDevice = 0x64496E20; // 'dIn '
    public const uint DeviceUid = 0x75696420; // 'uid '
    public const uint ObjectName = 0x6C6E616D; // 'lnam'
    public const uint DeviceStreams = 0x73746D23; // 'stm#'
    public const uint DeviceIsHidden = 0x6869646E; // 'hidn'

    /// <summary>AudioObjectPropertyAddress; the element is the main one (0).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyAddress(uint selector, uint scope = ScopeGlobal)
    {
        public uint Selector = selector;
        public uint Scope = scope;
        public uint Element;
    }

    [LibraryImport(Frameworks.CoreAudio)]
    public static partial int AudioObjectGetPropertyDataSize(uint obj, PropertyAddress* address, uint qualifierSize, void* qualifier, uint* size);

    [LibraryImport(Frameworks.CoreAudio)]
    public static partial int AudioObjectGetPropertyData(uint obj, PropertyAddress* address, uint qualifierSize, void* qualifier, uint* size, void* data);

    [LibraryImport(Frameworks.CoreAudio)]
    public static partial int AudioObjectAddPropertyListener(uint obj, PropertyAddress* address,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> listener, nint data);

    [LibraryImport(Frameworks.CoreAudio)]
    public static partial int AudioObjectRemovePropertyListener(uint obj, PropertyAddress* address,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> listener, nint data);

    /// <summary>A property that is a 32-bit number; 0 when the object hasn't it.</summary>
    public static uint GetUInt32(uint obj, uint selector, uint scope = ScopeGlobal)
    {
        var address = new PropertyAddress(selector, scope);
        uint value = 0;
        var size = (uint)sizeof(uint);
        return AudioObjectGetPropertyData(obj, &address, 0, null, &size, &value) == 0 ? value : 0;
    }

    /// <summary>A property that is a list of 32-bit numbers (devices, streams); empty when the object hasn't it.</summary>
    public static uint[] GetUInt32Array(uint obj, uint selector, uint scope = ScopeGlobal)
    {
        var address = new PropertyAddress(selector, scope);
        uint size = 0;
        if (AudioObjectGetPropertyDataSize(obj, &address, 0, null, &size) != 0 || size < sizeof(uint)) return [];
        var values = new uint[size / sizeof(uint)];
        fixed (uint* data = values)
        {
            if (AudioObjectGetPropertyData(obj, &address, 0, null, &size, data) != 0) return [];
        }
        // One may have gone between the two calls.
        return values[..(int)Math.Min((uint)values.Length, size / sizeof(uint))];
    }

    /// <summary>A property that is a string; null when the object hasn't it.</summary>
    public static string? GetString(uint obj, uint selector)
    {
        var address = new PropertyAddress(selector);
        nint value = 0;
        var size = (uint)sizeof(nint);
        if (AudioObjectGetPropertyData(obj, &address, 0, null, &size, &value) != 0 || value == 0) return null;
        try
        {
            return CoreFoundation.ToManagedString(value);
        }
        finally
        {
            CoreFoundation.CFRelease(value);
        }
    }
}

/// <summary>Bindings to AudioToolbox's audio queues, which play and record buffers of samples in the app's format.</summary>
internal static unsafe partial class AudioQueue
{
    /// <summary>kAudioQueueProperty_CurrentDevice: 'aqcd', the device's UID (a CFStringRef).</summary>
    public const uint CurrentDevice = 0x61716364;

    /// <summary>The start of AudioQueueBuffer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Buffer
    {
        public uint Capacity;
        public nint Data;
        public uint ByteSize;
        public nint UserData;
        public uint PacketDescriptionCapacity;
        public nint PacketDescriptions;
        public uint PacketDescriptionCount;
    }

    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueNewOutput(AudioStreamBasicDescription* format, delegate* unmanaged<nint, nint, Buffer*, void> callback, nint data,
        nint runLoop, nint runLoopMode, uint flags, nint* queue);

    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueNewInput(AudioStreamBasicDescription* format, delegate* unmanaged<nint, nint, Buffer*, nint, uint, nint, void> callback, nint data,
        nint runLoop, nint runLoopMode, uint flags, nint* queue);

    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueAllocateBuffer(nint queue, uint size, Buffer** buffer);

    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueEnqueueBuffer(nint queue, Buffer* buffer, uint packets, nint descriptions);

    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueStart(nint queue, nint startTime);

    /// <summary>Stops; immediately, it has given every buffer back and calls nothing more once it returns.</summary>
    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueStop(nint queue, byte immediate);

    /// <summary>Frees the queue and its buffers.</summary>
    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueDispose(nint queue, byte immediate);

    [LibraryImport(Frameworks.AudioToolbox)]
    public static partial int AudioQueueSetProperty(nint queue, uint property, void* data, uint size);
}
