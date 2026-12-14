namespace Cis.Generators.Tests;

/// <summary>
/// The part of the JPEG suite made without libjpeg-turbo's programs: the CMYK image, from its synthetic picture
/// through the encoder, which together have to reproduce the image Pillow first wrote, byte for byte.
/// </summary>
public class JpegSuiteTests
{
    [Fact]
    public void The_CMYK_image_is_what_the_encoder_writes()
    {
        var file = File.ReadAllBytes(Sources.InRepository("tests/Cis.Graphics.Tests/JpegSuite/adobe-cmyk.jpg"));
        var encoded = JpegSuite.AdobeCmyk();
        var first = 0;
        while (first < file.Length && first < encoded.Length && file[first] == encoded[first]) first++;
        Assert.True(file.Length == encoded.Length && first == file.Length,
            $"adobe-cmyk.jpg ({file.Length} bytes) and the encoder's output ({encoded.Length} bytes) differ from byte {first}");
    }
}
