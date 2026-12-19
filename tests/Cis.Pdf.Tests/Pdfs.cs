using System.Runtime.Versioning;
using Cis.Graphics;
using Cis.Rendering.Software;
using Cis.Testing;

namespace Cis.Pdf.Tests;

/// <summary>Writing scenes to PDF in memory, and drawing them with the CPU reference renderer to compare.</summary>
internal static class Pdfs
{
    /// <summary>A one-page PDF of <paramref name="scene"/>.</summary>
    public static byte[] Write(Scene scene, Size size, PdfDocumentInfo? info = null)
    {
        using var stream = new MemoryStream();
        var writer = new PdfWriter(stream, info);
        writer.AddPage(scene, size);
        writer.Finish();
        return stream.ToArray();
    }

    /// <summary>A one-page PDF of a reference scene.</summary>
    public static byte[] Write(ReferenceScene scene) => Write(scene.Record(), scene.Size);

    /// <summary>The CPU reference renderer's image of <paramref name="scene"/>.</summary>
    public static RenderedImage RenderCpu(Scene scene, Size size, float scale)
    {
        using var renderer = new SoftwareRenderer();
        renderer.Render(scene, size, scale, null);
        return new RenderedImage(renderer.Pixels.ToArray(), renderer.PixelWidth, renderer.PixelHeight);
    }

    /// <summary>CoreGraphics' image of the first page of <paramref name="pdf"/>, the size the CPU renderer makes it.</summary>
    [SupportedOSPlatform("macos")]
    public static RenderedImage RenderQuartz(byte[] pdf, Size size, float scale) =>
        Quartz.Render(pdf, 1, scale, SoftwareRenderer.ToPixels(size.Width, scale), SoftwareRenderer.ToPixels(size.Height, scale));

    /// <summary>
    /// The system's own reader's image of the first page of <paramref name="pdf"/>, the size the CPU renderer makes it,
    /// on a transparent background: CoreGraphics on macOS, the PDF renderer of <c>Windows.Data.Pdf</c> on Windows (with
    /// Direct3D's software rasterizer, the same on every machine).
    /// </summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("windows")]
    public static RenderedImage RenderReader(byte[] pdf, Size size, float scale)
    {
        if (OperatingSystem.IsMacOS()) return RenderQuartz(pdf, size, scale);
        var (width, height) = (SoftwareRenderer.ToPixels(size.Width, scale), SoftwareRenderer.ToPixels(size.Height, scale));
        return new RenderedImage(Platform.Windows.WinPrint.RenderPage(pdf, 0, scale, width, height), width, height);
    }

    /// <summary>
    /// Skips a test that reads with CoreGraphics or PDFKit on systems other than macOS; such tests are in classes marked
    /// as macOS's, which the analyzer checks, and this makes the runtime agree.
    /// </summary>
    public static void RequireQuartz()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("CoreGraphics and PDFKit are macOS's.");
    }

    /// <summary>Skips a test that draws pages with the system's reader (<see cref="RenderReader"/>) where there is none: Linux.</summary>
    public static void RequireReader()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) Assert.Skip("The system has no PDF renderer the tests read with (CoreGraphics, Windows.Data.Pdf).");
    }

    /// <summary>
    /// Where a failing test leaves what it made, to be looked at: <c>Output</c> beside the test sources (ignored by
    /// git).
    /// </summary>
    public static string OutputDirectory([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, "Output");

    /// <summary>Saves a PDF made by a failing test in <see cref="OutputDirectory"/>.</summary>
    public static void Keep(byte[] pdf, string name)
    {
        var directory = OutputDirectory();
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(System.IO.Path.Combine(directory, name + ".pdf"), pdf);
    }
}
