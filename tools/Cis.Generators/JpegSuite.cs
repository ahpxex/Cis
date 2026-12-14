using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Cis.Generators.Jpeg;

namespace Cis.Generators;

/// <summary>
/// Writes the JPEG images JpegDecoderTests decodes, in <c>tests/Cis.Graphics.Tests/JpegSuite</c>, and the pixels each
/// should decode to, as libjpeg-turbo decodes it; takes libjpeg-turbo's cjpeg and djpeg, or finds them on the PATH.
/// </summary>
/// <remarks>
/// <para>
/// The images are made from synthetic pictures (<see cref="SuitePicture"/>) by cjpeg, which can write every sampling,
/// progressive and sequential scans, restart intervals, 16-bit quantization tables and the modes the decoder rejects;
/// the CMYK image, which cjpeg can't make, by <see cref="AdobeCmykEncoder"/>. The images were first made in Python,
/// the pictures drawn with Pillow and two of the images written by it (the CMYK one, and one progressive and optimized
/// as images on the web often are, which cjpeg writes the same from the same options), and come out the same.
/// </para>
/// <para>
/// djpeg (libjpeg-turbo with its default accurate integer DCT and fancy upsampling) is the reference: each image gets
/// <c>expected/&lt;name&gt;.rgba.gz</c>, its width and height (32-bit big-endian), then its pixels as RGBA, 8 bits,
/// gzipped. Gray becomes equal red, green and blue, and CMYK what its ink lets through, rounded. Images whose names
/// start with <c>u-</c> use what the decoder doesn't support, and have no expected pixels. A file is written only when
/// what it holds changes, so making the suite again with the same libjpeg-turbo leaves it alone.
/// </para>
/// </remarks>
internal static class JpegSuite
{
    private const string Suite = "tests/Cis.Graphics.Tests/JpegSuite";

    /// <summary>
    /// The images cjpeg makes: a picture of the size, encoded with the options. Each picture's seed is the image's
    /// place among them in ordinal order of name.
    /// </summary>
    private static readonly (string Name, int Width, int Height, string[] Options)[] s_cjpeg =
    [
        ("baseline-444", 61, 43, ["-quality", "85", "-sample", "1x1"]),
        ("baseline-422", 61, 43, ["-quality", "85", "-sample", "2x1"]),
        ("baseline-420", 61, 43, ["-quality", "85", "-sample", "2x2"]),
        ("baseline-440", 61, 43, ["-quality", "85", "-sample", "1x2"]),
        ("baseline-411", 61, 43, ["-quality", "85", "-sample", "4x1"]),
        ("baseline-410", 61, 43, ["-quality", "85", "-sample", "4x2"]),
        ("baseline-420-1x1", 1, 1, ["-quality", "85", "-sample", "2x2"]),
        ("baseline-420-3x5", 3, 5, ["-quality", "85", "-sample", "2x2"]),
        ("baseline-422-4x3", 4, 3, ["-quality", "85", "-sample", "2x1"]),
        ("baseline-420-17x17", 17, 17, ["-quality", "85", "-sample", "2x2"]),
        ("baseline-420-large", 160, 112, ["-quality", "90", "-sample", "2x2"]),
        ("baseline-420-q100", 61, 43, ["-quality", "100", "-sample", "2x2"]),
        ("baseline-420-q5", 61, 43, ["-quality", "5", "-sample", "2x2"]),
        ("extended-q1-16bit-tables", 61, 43, ["-quality", "1", "-sample", "2x2"]),
        ("baseline-gray", 50, 37, ["-quality", "80", "-grayscale"]),
        ("baseline-rgb", 61, 43, ["-quality", "85", "-rgb"]),
        ("baseline-optimized", 61, 43, ["-quality", "85", "-sample", "2x2", "-optimize"]),
        ("baseline-restart-every-mcu", 61, 43, ["-quality", "85", "-sample", "2x2", "-restart", "1B"]),
        ("baseline-restart-every-row", 61, 43, ["-quality", "85", "-sample", "2x1", "-restart", "1"]),
        ("progressive-444", 61, 43, ["-quality", "85", "-sample", "1x1", "-progressive"]),
        ("progressive-420", 61, 43, ["-quality", "85", "-sample", "2x2", "-progressive"]),
        ("progressive-422", 61, 43, ["-quality", "85", "-sample", "2x1", "-progressive"]),
        ("progressive-gray", 50, 37, ["-quality", "80", "-grayscale", "-progressive"]),
        ("progressive-420-large", 160, 112, ["-quality", "90", "-sample", "2x2", "-progressive", "-optimize"]),
        ("progressive-420-q100", 61, 43, ["-quality", "100", "-sample", "2x2", "-progressive"]),
        ("progressive-restart", 61, 43, ["-quality", "85", "-sample", "2x2", "-progressive", "-restart", "3B"]),
        ("u-arithmetic", 16, 16, ["-quality", "85", "-arithmetic"]),
        ("u-12-bit", 16, 16, ["-quality", "85", "-precision", "12"]),
        ("u-lossless", 16, 16, ["-lossless", "1"]),
    ];

    public static string Run(string[] args)
    {
        if (args.Length is not (0 or 2)) throw GeneratorException.Usage();
        var cjpeg = new Tool(args.Length == 2 ? args[0] : OnPath("cjpeg"));
        var djpeg = new Tool(args.Length == 2 ? args[1] : OnPath("djpeg"));
        var version = cjpeg.LibjpegTurboVersion();
        if (djpeg.LibjpegTurboVersion() != version) throw new GeneratorException($"{cjpeg.Path} and {djpeg.Path} are of different libjpeg-turbo");

        var suite = Sources.InRepository(Suite);
        var work = Directory.CreateTempSubdirectory("cis-jpeg-suite-");
        var written = 0;
        var made = new List<string>();
        try
        {
            void Encode(string name, int width, int height, int seed, IEnumerable<string> options)
            {
                var source = Path.Combine(work.FullName, name + ".ppm");
                WritePpm(source, width, height, SuitePicture.Draw(width, height, seed));
                var target = Path.Combine(work.FullName, name + ".jpg");
                cjpeg.Run([.. options, "-outfile", target, source]);
                if (Sources.WriteIfChanged(Path.Combine(suite, name + ".jpg"), File.ReadAllBytes(target))) written++;
                made.Add(name);
            }

            var seed = 0;
            foreach (var (name, width, height, options) in s_cjpeg.OrderBy(c => c.Name, StringComparer.Ordinal))
                Encode(name, width, height, seed++, options);

            // One component a scan, in sequence: the non-interleaved case of a sequential image.
            var scans = Path.Combine(work.FullName, "scans.txt");
            File.WriteAllText(scans, "0;\n1;\n2;\n");
            Encode("sequential-noninterleaved", 61, 43, 100, ["-quality", "85", "-sample", "2x2", "-scans", scans]);

            // CMYK as Adobe applications write it: inverted, with an Adobe marker.
            if (Sources.WriteIfChanged(Path.Combine(suite, "adobe-cmyk.jpg"), AdobeCmyk())) written++;
            made.Add("adobe-cmyk");

            // Progressive and optimized as Pillow writes it by default (4:2:0, with a JFIF marker), as images on the web often are.
            Encode("pillow-progressive", 64, 48, 300, ["-quality", "80", "-progressive", "-optimize"]);

            Directory.CreateDirectory(Path.Combine(suite, "expected"));
            foreach (var name in made.Where(n => !n.StartsWith("u-", StringComparison.Ordinal)))
            {
                var pixels = Rgba(djpeg.Run(["-pnm", Path.Combine(suite, name + ".jpg")]), name);
                if (Sources.WriteGzip(Path.Combine(suite, "expected", name + ".rgba.gz"), pixels)) written++;
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
        return $"{made.Count} images with libjpeg-turbo {version}; {(written == 0 ? "nothing changed" : $"wrote {written} files")}";
    }

    /// <summary>The CMYK image: the picture's red, green and blue as inverted cyan, magenta and yellow, with no black, at quality 90.</summary>
    public static byte[] AdobeCmyk()
    {
        const int Width = 40;
        const int Height = 30;
        var rgb = SuitePicture.Draw(Width, Height, 200);
        var cmyk = new byte[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            cmyk[i * 4] = rgb[i * 3];
            cmyk[i * 4 + 1] = rgb[i * 3 + 1];
            cmyk[i * 4 + 2] = rgb[i * 3 + 2];
            cmyk[i * 4 + 3] = 255;
        }
        return AdobeCmykEncoder.Encode(Width, Height, cmyk, quality: 90);
    }

    private static void WritePpm(string path, int width, int height, byte[] rgb)
    {
        using var file = File.Create(path);
        file.Write(Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n"));
        file.Write(rgb);
    }

    /// <summary>The expected file's content from djpeg's PPM (color) or PGM (gray): width, height, then RGBA.</summary>
    private static byte[] Rgba(byte[] pnm, string name)
    {
        var at = 0;
        string Token()
        {
            while (at < pnm.Length && char.IsWhiteSpace((char)pnm[at])) at++;
            var start = at;
            while (at < pnm.Length && !char.IsWhiteSpace((char)pnm[at])) at++;
            return Encoding.ASCII.GetString(pnm, start, at - start);
        }
        var magic = Token();
        var width = Sources.Integer(Token());
        var height = Sources.Integer(Token());
        var maximum = Token();
        at++;
        var channels = magic switch
        {
            "P6" => 3,
            "P5" => 1,
            _ => throw new GeneratorException($"djpeg wrote {name} as {magic}, not PPM or PGM"),
        };
        if (maximum != "255" || pnm.Length - at != width * height * channels)
            throw new GeneratorException($"djpeg wrote {name} as {width}x{height} with a maximum of {maximum} in {pnm.Length - at} bytes");
        var rgba = new byte[8 + width * height * 4];
        BinaryPrimitives.WriteInt32BigEndian(rgba, width);
        BinaryPrimitives.WriteInt32BigEndian(rgba.AsSpan(4), height);
        for (var i = 0; i < width * height; i++)
        {
            for (var c = 0; c < 3; c++) rgba[8 + i * 4 + c] = pnm[at + i * channels + (channels == 1 ? 0 : c)];
            rgba[8 + i * 4 + 3] = 255;
        }
        return rgba;
    }

    private static string OnPath(string name)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.Combine(directory, name);
            if (File.Exists(path)) return path;
        }
        throw new GeneratorException($"{name} (libjpeg-turbo) is not on the PATH; give cjpeg's and djpeg's paths");
    }

    /// <summary>One of libjpeg-turbo's programs.</summary>
    private sealed class Tool(string path)
    {
        public string Path { get; } = File.Exists(path) ? path : throw new GeneratorException($"no program at {path}");

        /// <summary>The libjpeg-turbo version it says it is of (it says so on standard error); stops at anything else.</summary>
        public string LibjpegTurboVersion()
        {
            var (_, error) = Start(["-version"]);
            const string Prefix = "libjpeg-turbo version ";
            var line = error.Split('\n')[0].Trim();
            if (!line.StartsWith(Prefix, StringComparison.Ordinal)) throw new GeneratorException($"{Path} is not of libjpeg-turbo: {line}");
            return line[Prefix.Length..].Split(' ')[0];
        }

        /// <summary>Runs it, giving what it writes on standard output.</summary>
        public byte[] Run(IEnumerable<string> arguments) => Start(arguments).Output;

        private (byte[] Output, string Error) Start(IEnumerable<string> arguments)
        {
            var start = new ProcessStartInfo(Path) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new GeneratorException($"{Path} didn't start");
            var error = process.StandardError.ReadToEndAsync();
            using var output = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(output);
            process.WaitForExit();
            if (process.ExitCode != 0) throw new GeneratorException($"{Path} {string.Join(' ', start.ArgumentList)} failed ({process.ExitCode}): {error.Result.Trim()}");
            return (output.ToArray(), error.Result);
        }
    }
}
