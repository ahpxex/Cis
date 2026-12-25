using System.Diagnostics.CodeAnalysis;

namespace Cis.Graphics;

/// <summary>
/// An animated picture (GIF, APNG, animated WebP): how large it is, how long each of its frames shows and how often it
/// plays, with its frames kept as the file has them and decoded as they are asked for.
/// </summary>
/// <remarks>
/// <para>
/// A frame of these formats is a change to the one before it, so frames are read in order: <see cref="CreateReader"/>
/// gives a reader with its own canvas, which decodes the next frame onto it without allocating. Decoded frames are not
/// kept: a long animation costs its file and one canvas per reader, not a bitmap per frame.
/// </para>
/// <para>
/// Data is untrusted, as in the still decoders: opening one checks the file's structure, every frame's place and size,
/// and decodes the first frame, failing with <see cref="InvalidDataException"/>. The compressed pixels of the frames
/// after it are only read by a reader, which throws the same for a frame that is damaged.
/// </para>
/// <para>
/// A frame said to last 10 ms or less lasts 100 ms, as in every browser: old files say zero and count on it. What
/// surrounds the first frame is transparent, whatever background color the file names (browsers do that too).
/// </para>
/// <para>
/// An APNG with an Exif orientation has all its frames turned as it says, like a still one (<see cref="PngDecoder"/>); an
/// animated WebP isn't, like a still one (<see cref="WebPDecoder"/>).
/// </para>
/// </remarks>
public sealed class AnimatedBitmap : DrawableImage
{
    /// <summary>The most frames a file may have: more is taken for damage (an hour at 18 frames a second is this many).</summary>
    internal const int MaxFrames = 65536;

    private readonly AnimationData _data;
    private readonly AnimationFrame[] _frames;

    private AnimatedBitmap(AnimationData data)
    {
        _data = data;
        _frames = data.Frames;
        var total = 0L;
        foreach (var frame in _frames) total += frame.Milliseconds;
        Duration = TimeSpan.FromMilliseconds(total);
        var reader = new AnimatedBitmapReader(this, data);
        reader.MoveNext();
        (Width, Height) = ExifOrientation.Turn(data.Width, data.Height, data.Orientation);
        FirstFrame = new Bitmap(Width, Height, reader.Pixels);
    }

    /// <summary>The canvas's width in pixels; every frame's, once drawn onto it.</summary>
    public int Width { get; }

    /// <summary>The canvas's height in pixels.</summary>
    public int Height { get; }

    public override Size NaturalSize => new(Width, Height);

    /// <summary>How many frames there are; at least two (a file with one is a <see cref="Bitmap"/>).</summary>
    public int FrameCount => _frames.Length;

    /// <summary>How many times the file says to play it through; 0 for ever.</summary>
    public int PlayCount => _data.PlayCount;

    /// <summary>How long playing it through once takes.</summary>
    public TimeSpan Duration { get; }

    /// <summary>The first frame: what to show where nothing moves.</summary>
    public Bitmap FirstFrame { get; }

    /// <summary>How long frame <paramref name="index"/> shows before the next.</summary>
    public TimeSpan GetFrameDuration(int index) => TimeSpan.FromMilliseconds(_frames[index].Milliseconds);

    /// <summary>A reader of the frames, before the first; it is for one thread at a time, and each has its own canvas.</summary>
    public AnimatedBitmapReader CreateReader() => new(this, _data);

    /// <summary>
    /// Frame <paramref name="index"/> as a bitmap, decoding every frame up to it: for a single picture, or a test. To
    /// go through them, use <see cref="CreateReader"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">A frame up to it is damaged.</exception>
    public Bitmap DecodeFrame(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, FrameCount);
        if (index == 0) return FirstFrame;
        var reader = CreateReader();
        while (reader.Index < index) reader.MoveNext();
        return new Bitmap(Width, Height, reader.Pixels);
    }

    /// <summary>
    /// Decodes an animation from <paramref name="data"/> (copied), throwing <see cref="InvalidDataException"/> if it is
    /// malformed, larger than <paramref name="maxPixels"/>, or a picture that doesn't move (see
    /// <see cref="ImageDecoder.DecodeImage"/> for data that may be either).
    /// </summary>
    /// <param name="applyOrientation">Whether to turn the picture as its Exif orientation says; false for the pixels as they are stored.</param>
    public static AnimatedBitmap Decode(ReadOnlySpan<byte> data, int maxPixels = ImageDecoder.DefaultMaxPixels, bool applyOrientation = true) =>
        Open(data, maxPixels, applyOrientation) ?? throw new InvalidDataException("The image has a single frame: it is not an animation.");

    /// <summary>The animation in <paramref name="data"/>; null if its format has none or it has one frame.</summary>
    internal static AnimatedBitmap? Open(ReadOnlySpan<byte> data, int maxPixels, bool applyOrientation)
    {
        var animation = ImageDecoder.Detect(data) switch
        {
            ImageFormat.Gif => GifDecoder.ReadAnimation(data, maxPixels),
            ImageFormat.Png => PngDecoder.ReadAnimation(data, maxPixels),
            ImageFormat.WebP => WebPDecoder.ReadAnimation(data, maxPixels),
            _ => null,
        };
        if (animation is not { Frames.Length: > 1 }) return null;
        if (!applyOrientation) animation.Orientation = ExifOrientation.Stored;
        return new AnimatedBitmap(animation);
    }
}

/// <summary>
/// Goes through an <see cref="AnimatedBitmap"/>'s frames in order, over and over, drawing each onto a canvas of its own.
/// </summary>
/// <remarks>
/// The first frame allocates the canvas and the decoder's buffers; after that <see cref="MoveNext"/> allocates nothing,
/// however often it is called (a frame larger than any before it, or with more compressed data, grows a buffer once).
/// For one thread at a time.
/// </remarks>
public sealed class AnimatedBitmapReader
{
    private readonly AnimationData _data;
    private readonly byte[] _canvas;
    private readonly byte[]? _saved;

    /// <summary>The canvas turned as the file says to; null when it says nothing. Frames are drawn on the canvas as stored.</summary>
    private readonly byte[]? _turned;
    private readonly AnimationFrameDecoder _decoder;
    private byte[] _frame = [];

    internal AnimatedBitmapReader(AnimatedBitmap bitmap, AnimationData data)
    {
        Bitmap = bitmap;
        _data = data;
        _canvas = new byte[data.Width * data.Height * 4];
        foreach (var frame in data.Frames)
        {
            if (frame.Disposal != FrameDisposal.Previous) continue;
            _saved = new byte[_canvas.Length];
            break;
        }
        if (data.Orientation != ExifOrientation.Stored) _turned = new byte[_canvas.Length];
        _decoder = data.CreateDecoder();
    }

    /// <summary>The animation it reads.</summary>
    public AnimatedBitmap Bitmap { get; }

    /// <summary>The frame on the canvas; -1 before the first <see cref="MoveNext"/>.</summary>
    public int Index { get; private set; } = -1;

    /// <summary>The frame's premultiplied RGBA8 pixels, rows of <c>Width * 4</c> bytes; overwritten by <see cref="MoveNext"/>.</summary>
    public ReadOnlySpan<byte> Pixels => _turned ?? _canvas;

    /// <summary>
    /// Writes the frame on the canvas into <paramref name="surface"/> as its newest picture, for
    /// <see cref="DrawingContext.DrawVideoFrame"/>: how something that plays the animation draws it, its frames in a few
    /// buffers used over and over.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no frame yet (<see cref="Index"/> is -1).</exception>
    public void WriteTo(VideoSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (Index < 0) throw new InvalidOperationException("The reader is before the first frame.");
        surface.Write(Bitmap.Width, Bitmap.Height, _turned ?? _canvas, static (pixels, canvas) => BgraPixels.SwapRedBlue(canvas, pixels));
    }

    /// <summary>Goes back to before the first frame.</summary>
    public void Reset() => Index = -1;

    /// <summary>Decodes the next frame onto the canvas: the first after the last.</summary>
    /// <exception cref="InvalidDataException">
    /// The frame is damaged. The canvas is part of it; the next call starts from the first frame.
    /// </exception>
    public void MoveNext()
    {
        var frames = _data.Frames;
        var next = Index + 1 == frames.Length ? 0 : Index + 1;
        if (next == 0) Array.Clear(_canvas);
        else Dispose(frames[Index]);
        ref readonly var frame = ref frames[next];
        // Not a frame until it is all there: what a damaged one leaves is never taken for the one before it.
        Index = -1;
        if (frame.Disposal == FrameDisposal.Previous) CopyVisible(frame, _canvas, _saved!);
        var length = frame.Width * frame.Height * 4;
        if (_frame.Length < length) _frame = new byte[length];
        var pixels = _frame.AsSpan(0, length);
        _decoder.Decode(frame, pixels);
        Draw(frame, pixels);
        if (_turned is not null) ExifOrientation.Turn(_canvas, _turned, _data.Width, _data.Height, _data.Orientation);
        Index = next;
    }

    /// <summary>Takes a shown frame off the canvas the way it says to before the next is drawn.</summary>
    private void Dispose(in AnimationFrame frame)
    {
        switch (frame.Disposal)
        {
            case FrameDisposal.Clear:
                var (left, right, bottom) = Visible(frame);
                for (var y = frame.Y; y < bottom; y++) _canvas.AsSpan(((y * _data.Width) + left) * 4, (right - left) * 4).Clear();
                break;
            case FrameDisposal.Previous:
                CopyVisible(frame, _saved!, _canvas);
                break;
            default:
                break;
        }
    }

    private void CopyVisible(in AnimationFrame frame, byte[] from, byte[] to)
    {
        var (left, right, bottom) = Visible(frame);
        for (var y = frame.Y; y < bottom; y++)
        {
            var start = ((y * _data.Width) + left) * 4;
            from.AsSpan(start, (right - left) * 4).CopyTo(to.AsSpan(start));
        }
    }

    /// <summary>The part of the frame on the canvas (a GIF's may reach past it): its left, right and bottom.</summary>
    private (int Left, int Right, int Bottom) Visible(in AnimationFrame frame)
    {
        var left = Math.Min(frame.X, _data.Width);
        return (left, (int)Math.Clamp((long)frame.X + frame.Width, left, _data.Width), (int)Math.Clamp((long)frame.Y + frame.Height, 0, _data.Height));
    }

    private void Draw(in AnimationFrame frame, ReadOnlySpan<byte> pixels)
    {
        var (left, right, bottom) = Visible(frame);
        var length = (right - left) * 4;
        for (var y = frame.Y; y < bottom; y++)
        {
            var source = pixels.Slice((y - frame.Y) * frame.Width * 4, length);
            var target = _canvas.AsSpan(((y * _data.Width) + left) * 4, length);
            if (!frame.Blends)
            {
                source.CopyTo(target);
                continue;
            }
            for (var i = 0; i < source.Length; i += 4)
            {
                int alpha = source[i + 3];
                if (alpha == 0) continue;
                if (alpha == 255)
                {
                    source.Slice(i, 4).CopyTo(target[i..]);
                    continue;
                }
                var rest = 255 - alpha;
                for (var c = 0; c < 4; c++) target[i + c] = (byte)(source[i + c] + (((target[i + c] * rest) + 127) / 255));
            }
        }
    }
}

/// <summary>What happens to a frame's rectangle when the frame has shown.</summary>
internal enum FrameDisposal : byte
{
    /// <summary>It stays, under the next frame.</summary>
    Keep,

    /// <summary>It becomes transparent.</summary>
    Clear,

    /// <summary>It becomes what it was before the frame.</summary>
    Previous,
}

/// <summary>One frame: where it goes on the canvas, how, how long it shows, and where its data is in the file.</summary>
internal readonly record struct AnimationFrame(int X, int Y, int Width, int Height, int Milliseconds, FrameDisposal Disposal, bool Blends)
{
    /// <summary>
    /// The frame's data in the file, as its format's decoder takes it: a GIF's image descriptor, the first of an APNG
    /// frame's data chunks, a WebP frame's chunks.
    /// </summary>
    public int Offset { get; init; }

    /// <summary>The data's length; for an APNG the number of data chunks.</summary>
    public int Length { get; init; }

    /// <summary>A GIF frame's transparent palette index; -1 for none.</summary>
    public int Transparent { get; init; } = -1;

    /// <summary>The time a frame shows, for the <paramref name="milliseconds"/> its file gives: browsers' rule for ones too short to mean it.</summary>
    public static int Lasting(int milliseconds) => milliseconds <= 10 ? 100 : milliseconds;
}

/// <summary>An animation's file and what was read of its structure.</summary>
internal sealed class AnimationData(byte[] file, int width, int height, int playCount, AnimationFrame[] frames, Func<AnimationData, AnimationFrameDecoder> createDecoder)
{
    public byte[] File { get; } = file;

    public int Width { get; } = width;

    public int Height { get; } = height;

    public int PlayCount { get; } = playCount;

    public AnimationFrame[] Frames { get; } = frames;

    /// <summary>How its frames are to be turned to show them (<see cref="ExifOrientation"/>); the sizes and places here are as stored.</summary>
    public int Orientation { get; set; } = ExifOrientation.Stored;

    public AnimationFrameDecoder CreateDecoder() => createDecoder(this);

    /// <summary>The first frame alone, on its transparent canvas: the whole picture, of a file that has one.</summary>
    public Bitmap DecodeFirst()
    {
        ref readonly var frame = ref Frames[0];
        var pixels = new byte[Width * Height * 4];
        if (frame.Width == Width && frame.Height == Height)
        {
            CreateDecoder().Decode(frame, pixels);
            return Bitmap.Adopt(Width, Height, pixels);
        }
        // A first frame is inside the canvas in every format read here.
        var own = new byte[frame.Width * frame.Height * 4];
        CreateDecoder().Decode(frame, own);
        for (var y = 0; y < frame.Height; y++) own.AsSpan(y * frame.Width * 4, frame.Width * 4).CopyTo(pixels.AsSpan((((frame.Y + y) * Width) + frame.X) * 4));
        return Bitmap.Adopt(Width, Height, pixels);
    }

    [DoesNotReturn]
    internal static void TooManyFrames() => throw new InvalidDataException($"The animation has more than {AnimatedBitmap.MaxFrames} frames.");
}

/// <summary>Decodes a format's frames, keeping its buffers from one to the next.</summary>
internal abstract class AnimationFrameDecoder
{
    /// <summary>
    /// Writes the frame's own pixels (premultiplied RGBA8, <c>Width × Height</c> of them, transparent where it has
    /// none) into <paramref name="pixels"/>, whose content is another frame's.
    /// </summary>
    /// <exception cref="InvalidDataException">The frame is damaged.</exception>
    public abstract void Decode(in AnimationFrame frame, Span<byte> pixels);
}
