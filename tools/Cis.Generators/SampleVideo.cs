using System.Numerics;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Rendering.Software;

namespace Cis.Generators;

/// <summary>
/// Writes <c>samples/Cis.Gallery/Assets/sample.mp4</c>, the clip the gallery's media page plays and the macOS window
/// tests open: three seconds of 320×180 H.264 at 30 frames a second, drawn with the framework and encoded by the
/// system's AVAssetWriter. It has no audio track, so nothing that plays it can make a sound.
/// </summary>
/// <remarks>
/// Only on macOS (AVFoundation encodes it). The encoder's output isn't the same byte for byte from one system version
/// to the next, so the file is checked in as an input, like the fonts the subsetter wrote, and nothing compares it with
/// a new run.
/// </remarks>
internal static unsafe partial class SampleVideo
{
    public const int Width = 320;
    public const int Height = 180;
    public const int FramesPerSecond = 30;
    public const int Frames = 3 * FramesPerSecond;

    private const string Objc = "/usr/lib/libobjc.A.dylib";
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    private const string AVFoundation = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";

    // CVPixelBuffer.h: kCVPixelFormatType_32BGRA; kCVPixelBufferLock_ReadOnly is not wanted here (the frame is written).
    private const uint PixelFormatBgra = 0x42475241;

    // AVAssetWriter.h: AVAssetWriterStatus.
    private const nint StatusCompleted = 2;

    private static readonly nint s_send = NativeLibrary.GetExport(NativeLibrary.Load(Objc), "objc_msgSend");

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        if (!OperatingSystem.IsMacOS()) throw new GeneratorException("sample-video needs macOS: AVFoundation encodes the clip");
        var path = Sources.InRepository("samples/Cis.Gallery/Assets/sample.mp4");
        if (File.Exists(path)) File.Delete(path);
        Encode(path);
        return $"wrote {path} ({new FileInfo(path).Length} bytes, {Frames} frames of {Width}×{Height})";
    }

    /// <summary>Frame <paramref name="index"/>'s picture: premultiplied (opaque) BGRA, <see cref="Width"/> × 4 bytes a row.</summary>
    public static void Draw(SoftwareRenderer renderer, int index, Span<byte> bgra)
    {
        var t = index / (float)Frames;
        var context = new DrawingContext();
        var bounds = new Rect(0, 0, Width, Height);
        context.FillRectangle(bounds, Brush.LinearGradient(new Point(0, 0), new Point(Width, Height),
            Mix(Color.FromRgb(0x2C, 0x30, 0x40), Color.FromRgb(0x1F, 0x3A, 0x4F), t), Color.FromRgb(0x14, 0x16, 0x1F)));
        // A rounded square crossing from left to right and turning a quarter turn as it goes.
        var x = 30 + ((Width - 120) * t);
        var square = new Rect(x, 50, 60, 60);
        using (context.PushTransform(Matrix3x2.CreateRotation(MathF.PI / 2 * t, square.Center)))
        {
            context.FillRectangle(square, Brush.LinearGradient(square.TopLeft, square.BottomRight,
                Color.FromRgb(0xF4, 0x5C, 0xA6), Color.FromRgb(0xD9, 0x30, 0x7F)), new CornerRadius(14));
        }
        // A circle going round once.
        var angle = 2 * MathF.PI * t;
        var center = new Point(Width / 2f + (70 * MathF.Cos(angle)), 80 + (40 * MathF.Sin(angle)));
        using (context.PushOpacity(0.9f))
        {
            context.FillCircle(center, 26, Brush.RadialGradient(new Point(center.X - 8, center.Y - 8), 40,
                Color.FromRgb(0x8A, 0x97, 0xFF), Color.FromRgb(0x4F, 0x5B, 0xE8)));
        }
        // How far it has played, along the bottom.
        context.FillRectangle(new Rect(16, Height - 20, Width - 32, 6), Color.FromRgba(255, 255, 255, 50), new CornerRadius(3));
        context.FillRectangle(new Rect(16, Height - 20, (Width - 32) * ((index + 1) / (float)Frames), 6), Colors.White, new CornerRadius(3));
        var scene = new Scene();
        context.FinishScene(scene, Colors.Black);
        var result = renderer.Render(scene, new Size(Width, Height), 1, damage: null);
        if (result != RenderResult.Presented) throw new GeneratorException($"rendering frame {index} gave {result}");
        renderer.Pixels.CopyTo(bgra);
    }

    private static Color Mix(Color a, Color b, float t) => Color.FromRgb(
        (byte)(a.R + ((b.R - a.R) * t)), (byte)(a.G + ((b.G - a.G) * t)), (byte)(a.B + ((b.B - a.B) * t)));

    private static void Encode(string path)
    {
        var avFoundation = NativeLibrary.Load(AVFoundation);
        var coreVideo = NativeLibrary.Load(CoreVideo);
        var pool = Send(Class("NSAutoreleasePool"), Sel("new"));
        try
        {
            var url = Send(Class("NSURL"), Sel("fileURLWithPath:"), String(path));
            nint error = 0;
            var writer = Send(Class("AVAssetWriter"), Sel("assetWriterWithURL:fileType:error:"), url, Constant(avFoundation, "AVFileTypeMPEG4"), (nint)(&error));
            if (writer == 0) throw new GeneratorException($"AVAssetWriter: {Describe(error)}");

            var compression = Dictionary(
                (Constant(avFoundation, "AVVideoAverageBitRateKey"), Number(200_000)),
                (Constant(avFoundation, "AVVideoMaxKeyFrameIntervalKey"), Number(FramesPerSecond)));
            var settings = Dictionary(
                (Constant(avFoundation, "AVVideoCodecKey"), Constant(avFoundation, "AVVideoCodecTypeH264")),
                (Constant(avFoundation, "AVVideoWidthKey"), Number(Width)),
                (Constant(avFoundation, "AVVideoHeightKey"), Number(Height)),
                (Constant(avFoundation, "AVVideoCompressionPropertiesKey"), compression));
            var input = Send(Class("AVAssetWriterInput"), Sel("assetWriterInputWithMediaType:outputSettings:"), Constant(avFoundation, "AVMediaTypeVideo"), settings);
            var attributes = Dictionary(
                (Constant(coreVideo, "kCVPixelBufferPixelFormatTypeKey"), Number(PixelFormatBgra)),
                (Constant(coreVideo, "kCVPixelBufferWidthKey"), Number(Width)),
                (Constant(coreVideo, "kCVPixelBufferHeightKey"), Number(Height)));
            var adaptor = Send(Class("AVAssetWriterInputPixelBufferAdaptor"),
                Sel("assetWriterInputPixelBufferAdaptorWithAssetWriterInput:sourcePixelBufferAttributes:"), input, attributes);
            if (((delegate* unmanaged<nint, nint, nint, byte>)s_send)(writer, Sel("canAddInput:"), input) == 0)
                throw new GeneratorException("AVAssetWriter can't take an H.264 input");
            Send(writer, Sel("addInput:"), input);
            if (((delegate* unmanaged<nint, nint, byte>)s_send)(writer, Sel("startWriting")) == 0)
                throw new GeneratorException($"AVAssetWriter didn't start: {Describe(Send(writer, Sel("error")))}");
            ((delegate* unmanaged<nint, nint, CMTime, void>)s_send)(writer, Sel("startSessionAtSourceTime:"), new CMTime(0, FramesPerSecond));

            using var renderer = new SoftwareRenderer();
            var pixels = new byte[Width * Height * 4];
            for (var i = 0; i < Frames; i++)
            {
                Draw(renderer, i, pixels);
                while (((delegate* unmanaged<nint, nint, byte>)s_send)(input, Sel("isReadyForMoreMediaData")) == 0) Thread.Sleep(1);
                nint buffer = 0;
                if (CVPixelBufferCreate(0, Width, Height, PixelFormatBgra, 0, &buffer) != 0) throw new GeneratorException("CVPixelBufferCreate failed");
                try
                {
                    if (CVPixelBufferLockBaseAddress(buffer, 0) != 0) throw new GeneratorException("CVPixelBufferLockBaseAddress failed");
                    var stride = (int)CVPixelBufferGetBytesPerRow(buffer);
                    var base_ = (byte*)CVPixelBufferGetBaseAddress(buffer);
                    for (var y = 0; y < Height; y++)
                        pixels.AsSpan(y * Width * 4, Width * 4).CopyTo(new Span<byte>(base_ + (y * stride), Width * 4));
                    _ = CVPixelBufferUnlockBaseAddress(buffer, 0);
                    var appended = ((delegate* unmanaged<nint, nint, nint, CMTime, byte>)s_send)(
                        adaptor, Sel("appendPixelBuffer:withPresentationTime:"), buffer, new CMTime(i, FramesPerSecond));
                    if (appended == 0) throw new GeneratorException($"frame {i} wasn't taken: {Describe(Send(writer, Sel("error")))}");
                }
                finally
                {
                    CVBufferRelease(buffer);
                }
            }
            Send(input, Sel("markAsFinished"));
            Finish(writer);
            if (Send(writer, Sel("status")) != StatusCompleted) throw new GeneratorException($"AVAssetWriter didn't finish: {Describe(Send(writer, Sel("error")))}");
        }
        finally
        {
            Send(pool, Sel("drain"));
        }
    }

    // finishWritingWithCompletionHandler: with a global block (the runtime neither copies nor frees one) whose
    // completion sets an event the main thread waits on.
    private static void Finish(nint writer)
    {
        using var finished = new ManualResetEventSlim();
        var handle = GCHandle.Alloc(finished);
        var block = (BlockLiteral*)NativeMemory.AllocZeroed((nuint)(sizeof(BlockLiteral) + sizeof(BlockDescriptor)));
        try
        {
            var descriptor = (BlockDescriptor*)(block + 1);
            descriptor->Size = (nuint)sizeof(BlockLiteral);
            block->Isa = NativeLibrary.GetExport(NativeLibrary.Load(LibSystem), "_NSConcreteGlobalBlock");
            block->Flags = 1 << 28;
            block->Invoke = (nint)(delegate* unmanaged<BlockLiteral*, void>)&Finished;
            block->Descriptor = descriptor;
            block->Context = GCHandle.ToIntPtr(handle);
            Send(writer, Sel("finishWritingWithCompletionHandler:"), (nint)block);
            if (!finished.Wait(TimeSpan.FromMinutes(1))) throw new GeneratorException("AVAssetWriter didn't finish within a minute");
        }
        finally
        {
            handle.Free();
            NativeMemory.Free(block);
        }
    }

    [UnmanagedCallersOnly]
    private static void Finished(BlockLiteral* block)
    {
        try
        {
            ((ManualResetEventSlim)GCHandle.FromIntPtr(block->Context).Target!).Set();
        }
        catch (Exception e)
        {
            Environment.FailFast("The clip's writer finished with a block it wasn't given.", e);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockDescriptor
    {
        public nuint Reserved;
        public nuint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockLiteral
    {
        public nint Isa;
        public int Flags;
        public int Reserved;
        public nint Invoke;
        public BlockDescriptor* Descriptor;
        public nint Context;
    }

    // CMTime.h (packed to 4 bytes): value, timescale, flags (kCMTimeFlags_Valid), epoch.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct CMTime(long value, int timescale)
    {
        public readonly long Value = value;
        public readonly int Timescale = timescale;
        public readonly uint Flags = 1;
        public readonly long Epoch;
    }

    private static string Describe(nint error) =>
        error == 0 ? "no reason given" : ToManaged(Send(error, Sel("localizedDescription")));

    private static nint Class(string name) => objc_getClass(name) is var c and not 0 ? c : throw new GeneratorException($"no class {name}");

    private static nint Sel(string name) => sel_registerName(name);

    private static nint Constant(nint library, string symbol) => *(nint*)NativeLibrary.GetExport(library, symbol);

    private static nint Number(long value) => Send(Class("NSNumber"), Sel("numberWithLongLong:"), (nint)value);

    private static nint String(string value)
    {
        fixed (char* chars = value)
            return ((delegate* unmanaged<nint, nint, char*, nint, nint>)s_send)(Class("NSString"), Sel("stringWithCharacters:length:"), chars, value.Length);
    }

    private static string ToManaged(nint value) => Marshal.PtrToStringUTF8(Send(value, Sel("UTF8String"))) ?? "";

    private static nint Dictionary(params (nint Key, nint Value)[] entries)
    {
        var dictionary = Send(Class("NSMutableDictionary"), Sel("dictionary"));
        foreach (var (key, value) in entries) Send(dictionary, Sel("setObject:forKey:"), value, key);
        return dictionary;
    }

    private static nint Send(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, nint>)s_send)(obj, sel);
    private static nint Send(nint obj, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, nint>)s_send)(obj, sel, a);
    private static nint Send(nint obj, nint sel, nint a, nint b) => ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_send)(obj, sel, a, b);
    private static nint Send(nint obj, nint sel, nint a, nint b, nint c) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)s_send)(obj, sel, a, b, c);

    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(CoreVideo)]
    private static partial int CVPixelBufferCreate(nint allocator, nuint width, nuint height, uint format, nint attributes, nint* buffer);

    [LibraryImport(CoreVideo)]
    private static partial int CVPixelBufferLockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(CoreVideo)]
    private static partial int CVPixelBufferUnlockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(CoreVideo)]
    private static partial nint CVPixelBufferGetBaseAddress(nint buffer);

    [LibraryImport(CoreVideo)]
    private static partial nuint CVPixelBufferGetBytesPerRow(nint buffer);

    [LibraryImport(CoreVideo)]
    private static partial void CVBufferRelease(nint buffer);
}
