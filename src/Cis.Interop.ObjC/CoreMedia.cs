using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// CoreMedia's <c>CMTime</c> (CMTime.h, packed to 4 bytes): a rational time, <see cref="Value"/> / <see cref="Timescale"/>
/// seconds, valid only with <see cref="FlagValid"/>. AVFoundation passes and returns it by value: it is 24 bytes, so on
/// x86-64 a method returning it goes through <c>objc_msgSend_stret</c> (<see cref="Msg.SendTime(nint, nint)"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly struct CMTime(long value, int timescale, uint flags = CMTime.FlagValid, long epoch = 0)
{
    public const uint FlagValid = 1;
    public const uint FlagHasBeenRounded = 1 << 1;
    public const uint FlagPositiveInfinity = 1 << 2;
    public const uint FlagNegativeInfinity = 1 << 3;
    public const uint FlagIndefinite = 1 << 4;
    private const uint ImpliedValueFlags = FlagPositiveInfinity | FlagNegativeInfinity | FlagIndefinite;

    /// <summary>The timescale times are given in: nanoseconds, finer than any frame and than <see cref="TimeSpan"/>'s ticks need.</summary>
    public const int NanosecondTimescale = 1_000_000_000;

    public readonly long Value = value;
    public readonly int Timescale = timescale;
    public readonly uint Flags = flags;
    public readonly long Epoch = epoch;

    /// <summary>kCMTimeZero.</summary>
    public static CMTime Zero => new(0, 1);

    /// <summary>kCMTimeInvalid: all zeros.</summary>
    public static CMTime Invalid => new(0, 0, 0);

    /// <summary>A finite time: valid, not an infinity nor indefinite (CMTIME_IS_NUMERIC).</summary>
    public bool IsNumeric => (Flags & (FlagValid | ImpliedValueFlags)) == FlagValid && Timescale > 0;

    /// <summary>Whether the time is unknown, as a live stream's duration is (CMTIME_IS_INDEFINITE).</summary>
    public bool IsIndefinite => (Flags & FlagValid) != 0 && (Flags & FlagIndefinite) != 0;

    /// <summary><paramref name="time"/> in nanoseconds (whole ticks of 100 ns).</summary>
    public static CMTime From(TimeSpan time) => new(time.Ticks * 100, NanosecondTimescale);

    /// <summary>The time as a <see cref="TimeSpan"/>, or null unless it is numeric.</summary>
    public TimeSpan? ToTimeSpan()
    {
        if (!IsNumeric) return null;
        // Whole seconds and the rest apart, so a large value at a fine timescale doesn't overflow.
        var seconds = Math.DivRem(Value, Timescale, out var rest);
        return TimeSpan.FromSeconds(seconds) + TimeSpan.FromTicks(rest * TimeSpan.TicksPerSecond / Timescale);
    }

    public override string ToString() => IsNumeric ? $"{Value}/{Timescale}" : $"(flags {Flags})";
}

/// <summary>Bindings to the parts of CoreMedia and CoreVideo the media backend and screen capture use: sample buffers and pixel buffers.</summary>
internal static unsafe partial class CoreMedia
{
    /// <summary>kCVPixelFormatType_32BGRA: 8-bit B, G, R, A, one plane.</summary>
    public const uint PixelFormat32Bgra = 0x42475241;

    /// <summary>kCVPixelBufferLock_ReadOnly.</summary>
    public const ulong LockReadOnly = 1;

    private static readonly Lazy<nint> s_coreVideo = new(() => NativeLibrary.Load(Frameworks.CoreVideo));

    /// <summary>A CoreVideo constant (a <c>CFStringRef</c> key) by its symbol, such as <c>kCVPixelBufferPixelFormatTypeKey</c>.</summary>
    public static nint CoreVideoConstant(string symbol) => Frameworks.ReadPointerConstant(s_coreVideo.Value, symbol);

    /// <summary>A new pixel buffer (+1) of one format, as tests and producers of pictures make them; 0 (kCVReturnSuccess) on success.</summary>
    [LibraryImport(Frameworks.CoreVideo)]
    public static partial int CVPixelBufferCreate(nint allocator, nuint width, nuint height, uint pixelFormat, nint attributes, nint* buffer);

    /// <summary>Attaches a value to the buffer by key (kCVAttachmentMode_ShouldPropagate is 1).</summary>
    [LibraryImport(Frameworks.CoreVideo)]
    public static partial void CVBufferSetAttachment(nint buffer, nint key, nint value, uint attachmentMode);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial int CVPixelBufferLockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial int CVPixelBufferUnlockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial nint CVPixelBufferGetBaseAddress(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial nuint CVPixelBufferGetBytesPerRow(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial nuint CVPixelBufferGetWidth(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial nuint CVPixelBufferGetHeight(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial uint CVPixelBufferGetPixelFormatType(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial byte CVPixelBufferIsPlanar(nint buffer);

    /// <summary>A retained attachment of the buffer by key, or 0 (macOS 12 and later).</summary>
    [LibraryImport(Frameworks.CoreVideo)]
    public static partial nint CVBufferCopyAttachment(nint buffer, nint key, uint* attachmentMode);

    [LibraryImport(Frameworks.CoreVideo)]
    public static partial void CVBufferRelease(nint buffer);

    /// <summary>Whether the sample buffer's data is ready and valid.</summary>
    [LibraryImport(Frameworks.CoreMedia)]
    public static partial byte CMSampleBufferIsValid(nint sampleBuffer);

    /// <summary>The sample buffer's per-sample attachments (a CFArray of CFDictionary, not retained), or 0.</summary>
    [LibraryImport(Frameworks.CoreMedia)]
    public static partial nint CMSampleBufferGetSampleAttachmentsArray(nint sampleBuffer, byte createIfNecessary);

    /// <summary>The image of a video sample buffer (not retained), or 0 for one without (a dropped frame's marker).</summary>
    [LibraryImport(Frameworks.CoreMedia)]
    public static partial nint CMSampleBufferGetImageBuffer(nint sampleBuffer);

    [LibraryImport(Frameworks.CoreMedia)]
    public static partial CMTime CMSampleBufferGetPresentationTimeStamp(nint sampleBuffer);

    /// <summary>A new pixel buffer (+1) from a pool; 0 (kCVReturnSuccess) on success.</summary>
    [LibraryImport(Frameworks.CoreVideo)]
    public static partial int CVPixelBufferPoolCreatePixelBuffer(nint allocator, nint pool, nint* buffer);

    /// <summary>A new description (+1) of sound's format, without a channel layout, cookie or extensions.</summary>
    [LibraryImport(Frameworks.CoreMedia)]
    public static partial int CMAudioFormatDescriptionCreate(nint allocator, AudioStreamBasicDescription* format, nuint layoutSize, nint layout,
        nuint cookieSize, nint cookie, nint extensions, nint* description);

    /// <summary>A new block buffer (+1); without a memory block it makes its own of <paramref name="blockLength"/> bytes, at once with <see cref="BlockBufferAssureMemoryNow"/>.</summary>
    [LibraryImport(Frameworks.CoreMedia)]
    public static partial int CMBlockBufferCreateWithMemoryBlock(nint structureAllocator, nint memoryBlock, nuint blockLength, nint blockAllocator,
        nint customBlockSource, nuint offsetToData, nuint dataLength, uint flags, nint* buffer);

    /// <summary>kCMBlockBufferAssureMemoryNowFlag.</summary>
    public const uint BlockBufferAssureMemoryNow = 1;

    [LibraryImport(Frameworks.CoreMedia)]
    public static partial int CMBlockBufferReplaceDataBytes(void* source, nint destination, nuint offset, nuint length);

    /// <summary>A new sample buffer (+1) of <paramref name="samples"/> frames of sound with a constant frame size.</summary>
    [LibraryImport(Frameworks.CoreMedia)]
    public static partial int CMAudioSampleBufferCreateReadyWithPacketDescriptions(nint allocator, nint data, nint format, nint samples, CMTime time,
        nint packetDescriptions, nint* sampleBuffer);
}
