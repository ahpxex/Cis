namespace Cis.Pdf;

/// <summary>Writes images: 8-bit RGB pixels, with an 8-bit soft mask when some aren't opaque, Flate-compressed.</summary>
internal static class Images
{
    /// <summary>
    /// Writes premultiplied RGBA8 pixels (rows of <paramref name="width"/> * 4 bytes) as an image, its colors
    /// unpremultiplied as PDF takes them; returns its resource name.
    /// </summary>
    public static string Write(PdfResources resources, ReadOnlySpan<byte> premultipliedRgba, int width, int height) =>
        Write(resources, premultipliedRgba, width, height, width * 4);

    /// <summary>
    /// As <see cref="Write(PdfResources, ReadOnlySpan{byte}, int, int)"/>, for rows <paramref name="stride"/> bytes apart;
    /// <paramref name="bgra"/> when the bytes are B, G, R, A (a video frame's) rather than R, G, B, A.
    /// </summary>
    public static string Write(PdfResources resources, ReadOnlySpan<byte> premultipliedRgba, int width, int height, int stride, bool bgra = false)
    {
        var rgb = new byte[width * height * 3];
        var alpha = new byte[width * height];
        var opaque = true;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var s = (y * stride) + (x * 4);
                var d = (y * width) + x;
                int a = premultipliedRgba[s + 3];
                alpha[d] = (byte)a;
                opaque &= a == 255;
                for (var c = 0; c < 3; c++)
                {
                    int v = premultipliedRgba[s + (bgra ? 2 - c : c)];
                    rgb[(d * 3) + c] = a switch
                    {
                        0 => 0,
                        255 => (byte)v,
                        _ => (byte)Math.Min(255, ((v * 255) + (a / 2)) / a),
                    };
                }
            }
        }
        return WriteImage(resources, rgb, opaque ? null : alpha, width, height);
    }

    /// <summary>
    /// Writes an image of <paramref name="rgb"/> pixels with the soft mask <paramref name="alpha"/> (none when it is
    /// empty); returns its resource name.
    /// </summary>
    public static string WriteImage(PdfResources resources, ReadOnlySpan<byte> rgb, ReadOnlySpan<byte> alpha, int width, int height)
    {
        var file = resources.File;
        var obj = file.Allocate();
        var mask = 0;
        if (!alpha.IsEmpty)
        {
            mask = file.Allocate();
            var m = new PdfBytes();
            m.Key("Type").Name("XObject").Key("Subtype").Name("Image").Key("Width").Int(width).Key("Height").Int(height)
                .Key("ColorSpace").Name("DeviceGray").Key("BitsPerComponent").Int(8).Key("Interpolate").Raw(" true");
            file.WriteStream(mask, m, alpha);
        }
        var d = new PdfBytes();
        d.Key("Type").Name("XObject").Key("Subtype").Name("Image").Key("Width").Int(width).Key("Height").Int(height)
            .Key("ColorSpace").Name("DeviceRGB").Key("BitsPerComponent").Int(8).Key("Interpolate").Raw(" true");
        if (mask != 0) d.Key("SMask").Ref(mask);
        file.WriteStream(obj, d, rgb);
        return resources.AddXObject(obj);
    }
}
