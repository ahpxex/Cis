using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>
/// What <see cref="SvgImage"/> reads and refuses, how it draws (<see cref="SvgSuiteTests"/> has how that looks), and
/// that files made to do harm don't.
/// </summary>
public sealed class SvgImageTests
{
    private static string Svg(string content, string attributes = "width=\"20\" height=\"10\"") => $"<svg xmlns=\"http://www.w3.org/2000/svg\" {attributes}>{content}</svg>";

    /// <summary>The pixel in the middle of a picture made 20 by 10: what most tests here put something in.</summary>
    private static (int R, int G, int B, int A) Middle(string svg, Color? current = null)
    {
        var pixels = SvgImage.Parse(svg, current).Rasterize(20, 10).Pixels;
        var i = ((5 * 20) + 10) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    private static SceneOpKind[] Operations(string svg)
    {
        var context = new DrawingContext();
        SvgImage.Parse(svg).Draw(context, new Rect(0, 0, 20, 10), 2);
        return [.. ((DisplayList)context.FinishDisplayList().Ops[0].Payload!).Ops.ToArray().Select(o => o.Kind).Where(k => k is not (SceneOpKind.PushTransform or SceneOpKind.PopTransform))];
    }

    [Theory]
    [InlineData("width=\"40\" height=\"30\"", 40, 30)]
    [InlineData("width=\"1in\" height=\"25.4mm\"", 96, 96)]
    [InlineData("viewBox=\"0 0 24 12\"", 24, 12)]
    [InlineData("viewBox=\"0 0 24 12\" width=\"48\"", 48, 24)]
    [InlineData("viewBox=\"0,0,24,12\" height=\"48px\" width=\"100%\"", 96, 48)]
    [InlineData("", 300, 150)]
    [InlineData("width=\"40\"", 40, 150)]
    public void The_size_is_the_one_the_file_gives(string attributes, float width, float height)
    {
        var svg = Svg("", attributes);
        Assert.Equal(new Size(width, height), SvgImage.Parse(svg).NaturalSize);
        Assert.True(SvgImage.TryReadSize(Encoding.UTF8.GetBytes(svg), out var size));
        Assert.Equal(new Size(width, height), size);
    }

    [Fact]
    public void The_size_is_read_from_the_start_of_a_file()
    {
        var data = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!-- by hand -->\n" + Svg("<rect", "width=\"7\" height=\"9\""));
        Assert.True(ImageDecoder.TryReadSize(data, out var width, out var height));
        Assert.Equal((7, 9), (width, height));
        Assert.False(ImageDecoder.TryDecode(data, out _));
    }

    [Theory]
    [InlineData("<svg/>", true)]
    [InlineData("  \n<svg xmlns='http://www.w3.org/2000/svg'/>", true)]
    [InlineData("\uFEFF<?xml version='1.0' encoding='utf-8'?>\n<!DOCTYPE svg PUBLIC '-//W3C//DTD SVG 1.1//EN' 'http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd'>\n<svg/>", true)]
    [InlineData("<!-- a license --><svg/>", true)]
    [InlineData("<html><body><svg/></body></html>", false)]
    [InlineData("<?xml version='1.0'?><rss/>", false)]
    [InlineData("plain text about <svg>", false)]
    public void Files_are_known_for_svgs_by_how_they_start(string text, bool isSvg) =>
        Assert.Equal(isSvg ? ImageFormat.Svg : ImageFormat.Unknown, ImageDecoder.Detect(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Images_are_decoded_as_shapes_or_as_pixels()
    {
        var data = Encoding.UTF8.GetBytes(Svg("<rect width='20' height='10' fill='#f00'/>"));
        Assert.IsType<SvgImage>(ImageDecoder.DecodeImage(data));
        var bitmap = ImageDecoder.Decode(data);
        Assert.Equal((20, 10), (bitmap.Width, bitmap.Height));
        Assert.Equal([255, 0, 0, 255], bitmap.Pixels[..4].ToArray());
        Assert.Contains("more than the", Assert.Throws<InvalidDataException>(() => ImageDecoder.Decode(data, 199)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Files_in_other_encodings_and_with_prefixes_are_read()
    {
        var text = "<?xml version=\"1.0\" encoding=\"utf-16\"?><s:svg xmlns:s=\"http://www.w3.org/2000/svg\" width=\"20\" height=\"10\"><s:rect width=\"20\" height=\"10\" fill=\"lime\"/></s:svg>";
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var image = SvgImage.Decode([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);
            Assert.Equal([0, 255, 0, 255], image.Rasterize(1, 1).Pixels.ToArray());
        }
        // Elements of other namespaces, as editors write them, aren't SVG's.
        Assert.Equal(0, Middle(Svg("<x:rect xmlns:x='http://example.org' width='20' height='10'/>")).A);
    }

    /// <summary>A namespace is an element's and of what is in it: Figma writes HTML in the middle of its files.</summary>
    [Theory]
    [InlineData("<foreignObject><div xmlns='http://www.w3.org/1999/xhtml'/></foreignObject><rect width='20' height='10' fill='lime'/>")]
    [InlineData("<foreignObject><div xmlns='http://www.w3.org/1999/xhtml'><rect width='20' height='10'/></div></foreignObject><rect width='20' height='10' fill='lime'/>")]
    [InlineData("<g xmlns:s='http://www.w3.org/2000/svg'><s:rect width='20' height='10' fill='lime'/></g><s:rect width='20' height='10' fill='red'/>")]
    public void Namespaces_end_with_the_element_that_declares_them(string content) => Assert.Equal((0, 255, 0, 255), Middle(Svg(content)));

    [Fact]
    public void The_title_is_the_pictures_own()
    {
        Assert.Equal("A cat & a dog", SvgImage.Parse(Svg("<g><title>Not this</title></g><title> A cat &amp; a dog </title>")).Title);
        Assert.Null(SvgImage.Parse(Svg("<g><title>Not this</title></g>")).Title);
    }

    [Theory]
    [InlineData("red", 255, 0, 0, 255)]
    [InlineData("#0f08", 0, 136, 0, 136)]
    [InlineData("rgb(0, 0, 255)", 0, 0, 255, 255)]
    [InlineData("rgba(100%, 0%, 0%, .5)", 128, 0, 0, 128)]
    [InlineData("hsl(120 100% 50%)", 0, 255, 0, 255)]
    [InlineData("color(srgb 1 0 0 / 50%)", 128, 0, 0, 128)]
    [InlineData("color(display-p3 0.92 0.3128 0.3253)", 255, 62, 76, 255)]
    [InlineData("color(display-p3 1 1 1)", 255, 255, 255, 255)]
    [InlineData("color(xyz 1 1 1)", 0, 0, 0, 255)]
    [InlineData("currentColor", 0, 0, 255, 255)]
    [InlineData("none", 0, 0, 0, 0)]
    [InlineData("url(#nothing)", 0, 0, 0, 0)]
    [InlineData("url(#nothing) red", 255, 0, 0, 255)]
    [InlineData("nonsense", 0, 0, 0, 255)]
    public void Paint_is_what_css_says(string fill, int r, int g, int b, int a) =>
        Assert.Equal((r, g, b, a), Middle(Svg($"<rect width='20' height='10' fill='{fill}'/>"), new Color(0, 0, 1)));

    [Theory]
    [InlineData("<style>rect{fill:lime}</style><rect width='20' height='10' fill='red'/>")]
    [InlineData("<style>rect{fill:red}</style><rect width='20' height='10' style='fill:lime'/>")]
    [InlineData("<style>rect{fill:lime !important}</style><rect width='20' height='10' style='fill:red'/>")]
    [InlineData("<style>.a{fill:lime}rect{fill:red}</style><rect class='b a' width='20' height='10'/>")]
    [InlineData("<style>#a{fill:lime}.a{fill:red}</style><rect id='a' class='a' width='20' height='10'/>")]
    [InlineData("<style><![CDATA[g > rect, .no{fill:lime}]]></style><g><rect width='20' height='10'/></g>")]
    [InlineData("<style>g > rect{fill:red}</style><g><a><rect width='20' height='10' fill='lime'/></a></g>")]
    [InlineData("<g fill='lime'><rect width='20' height='10' fill='inherit'/></g>")]
    [InlineData("<g color='lime'><rect width='20' height='10' fill='currentColor'/></g>")]
    public void Styles_cascade(string content) => Assert.Equal((0, 255, 0, 255), Middle(Svg(content)));

    [Fact]
    public void What_isnt_supported_isnt_drawn_and_the_rest_is()
    {
        Assert.Equal((0, 255, 0, 255), Middle(Svg("<rect width='20' height='10' fill='lime'/><text x='2' y='8'>Hello</text><script>while(1);</script><foreignObject width='20' height='10'><p>Hi</p></foreignObject><animate/><path d='nonsense'/><rect width='-5' height='10'/><circle r='x'/>")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<svg")]
    [InlineData("<svg>")]
    [InlineData("<svg></g></svg>")]
    [InlineData("<svg/><svg/>")]
    [InlineData("<svg/>text")]
    [InlineData("<svg><rect width=5/></svg>")]
    [InlineData("<svg><rect width='5\"/></svg>")]
    [InlineData("<svg><title>&nothing;</title></svg>")]
    [InlineData("<svg><title>&#x110000;</title></svg>")]
    [InlineData("<svg><title>&#xD800;</title></svg>")]
    [InlineData("<html/>")]
    [InlineData("<svg width='0' height='5'/>")]
    [InlineData("<svg width='1e9' height='5'/>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY a 'b'")]
    public void Files_that_arent_well_formed_are_refused(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        Assert.Throws<InvalidDataException>(() => SvgImage.Decode(data));
        Assert.False(SvgImage.TryDecode(data, out _));
    }

    [Fact]
    public void Shapes_are_drawn_as_shapes()
    {
        Assert.Equal([SceneOpKind.FillRect, SceneOpKind.FillRect, SceneOpKind.FillPath, SceneOpKind.StrokePath], Operations(Svg("<rect width='5' height='5'/><circle cx='8' cy='5' r='2'/><path d='M12 2h4v4z' stroke='red'/>")));
        // A gradient of two colors is a brush, a clip to a rectangle a clip, and a fading group a layer.
        Assert.Equal(
            [SceneOpKind.PushClip, SceneOpKind.PushOpacity, SceneOpKind.FillRect, SceneOpKind.FillPath, SceneOpKind.PopOpacity, SceneOpKind.PopClip],
            Operations(Svg("<linearGradient id='a'><stop stop-color='red'/><stop offset='1' stop-color='blue'/></linearGradient><clipPath id='b'><rect width='9' height='9'/></clipPath><g opacity='.5' clip-path='url(#b)'><rect width='20' height='5' fill='url(#a)'/><path d='M0 0h9v9z'/></g>")));
    }

    [Fact]
    public void What_renderers_have_no_operation_for_becomes_bitmaps_of_the_pixels_shown()
    {
        var svg = SvgImage.Parse(Svg("<linearGradient id='a'><stop stop-color='red'/><stop offset='.5' stop-color='lime'/><stop offset='1' stop-color='blue'/></linearGradient><rect width='3' height='3'/><rect x='4' y='2' width='8' height='4' fill='url(#a)'/>"));
        var context = new DrawingContext();
        svg.Draw(context, new Rect(5, 5, 40, 20), 3);
        var ops = ((DisplayList)context.FinishDisplayList().Ops[0].Payload!).Ops;
        var bitmap = ops[^1];
        Assert.Equal(SceneOpKind.Bitmap, bitmap.Kind);
        // 8 by 4 of its units, twice as large, in three pixels a unit.
        Assert.Equal((48, 24), (((Bitmap)bitmap.Payload!).Width, ((Bitmap)bitmap.Payload).Height));
        Assert.Equal(new Rect(8, 4, 16, 8), bitmap.Rect);
    }

    [Fact]
    public void Pictures_of_a_great_many_shapes_are_drawn_once_and_not_every_frame()
    {
        var content = string.Concat(Enumerable.Range(0, 4000).Select(i => $"<path d='M{i % 20} {i / 400}h1v1z'/>"));
        Assert.Equal([SceneOpKind.Bitmap], Operations(Svg(content)));
        // So are those with many parts that need bitmaps, and groups that fade deep in one another.
        content = "<radialGradient id='a' spreadMethod='reflect' r='.1'><stop stop-color='red'/><stop offset='1' stop-color='blue'/></radialGradient>" + string.Concat(Enumerable.Range(0, 20).Select(i => $"<rect x='{i}' width='1' height='9' fill='url(#a)'/><rect x='{i}' y='9' width='1' height='1'/>"));
        Assert.Equal([SceneOpKind.Bitmap], Operations(Svg(content)));
        var layers = string.Concat(Enumerable.Repeat("<g opacity='.9'><rect width='9' height='9'/>", 30)) + string.Concat(Enumerable.Repeat("</g>", 30));
        Assert.Equal(4, Operations(Svg(layers)).Count(o => o == SceneOpKind.PushOpacity));
    }

    [Fact]
    public void Drawing_again_at_the_same_size_takes_nothing()
    {
        Allocations.SkipUnlessOptimized();
        var svg = SvgImage.Parse(Svg("<path d='M0 0h9v9z'/><circle cx='10' cy='5' r='4' stroke='red' stroke-dasharray='2'/>"));
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        void Draw()
        {
            svg.Draw(context, new Rect(0, 0, 20, 10), 2);
            svg.Draw(context, new Rect(0, 10, 40, 20), 2);
            context.Release(context.FinishDisplayList());
            recycler.NextFrame();
        }
        for (var i = 0; i < 100; i++) Draw();
        Assert.Equal(0, Allocations.Measure(Draw));
    }

    [Fact]
    public void Nothing_outside_the_file_is_read()
    {
        var secret = System.IO.Path.GetTempFileName();
        try
        {
            File.WriteAllText(secret, "<rect width='20' height='10' fill='red'/>");
            var uri = new Uri(secret).AbsoluteUri;
            // An entity of another file is one that isn't there.
            Assert.False(SvgImage.TryDecode(Encoding.UTF8.GetBytes($"<!DOCTYPE svg [<!ENTITY x SYSTEM \"{uri}\">]>" + Svg("<title>&x;</title>")), out _));
            Assert.Equal(0, Middle(Svg($"<use href='{uri}#a'/><image href='{uri}' width='20' height='10'/><style>@import url({uri});</style>")).A);
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Theory]
    [InlineData("<g id='a'><use href='#a'/><rect width='20' height='10' fill='lime'/></g>")]
    [InlineData("<g id='a'><use href='#b'/></g><g id='b'><use href='#a'/><rect width='20' height='10' fill='lime'/></g>")]
    [InlineData("<clipPath id='a' clip-path='url(#a)'><rect width='20' height='10'/></clipPath><rect width='20' height='10' fill='red' clip-path='url(#a)'/><rect width='20' height='10' fill='lime'/>")]
    [InlineData("<mask id='a'><rect width='20' height='10' fill='white' mask='url(#a)'/></mask><rect width='20' height='10' fill='red' mask='url(#a)'/><rect width='20' height='10' fill='lime'/>")]
    [InlineData("<linearGradient id='a' href='#b'/><linearGradient id='b' href='#a'/><rect width='20' height='10' fill='url(#a) lime'/>")]
    public void What_refers_to_itself_ends(string content) => Assert.Equal((0, 255, 0, 255), Middle(Svg(content)));

    public static TheoryData<string, string> Bombs { get; } = new()
    {
        { "uses of uses", Svg(Doubled(40, i => $"<g id='g{i}'><use href='#g{i - 1}'/><use href='#g{i - 1}'/></g>", "<rect id='g0' width='1' height='1'/>")) },
        { "clips of clips", Svg(Doubled(40, i => $"<clipPath id='g{i}'><rect width='9' height='9' clip-path='url(#g{i - 1})'/><rect width='9' height='9' clip-path='url(#g{i - 1})'/></clipPath>", "<clipPath id='g0'><rect width='9' height='9'/></clipPath>") + "<rect width='9' height='9' clip-path='url(#g40)'/>") },
        { "masks of masks", Svg(Doubled(40, i => $"<mask id='g{i}'><rect width='9' height='9' mask='url(#g{i - 1})'/><rect width='9' height='9' mask='url(#g{i - 1})'/></mask>", "<mask id='g0'><rect width='9' height='9'/></mask>") + "<rect width='9' height='9' mask='url(#g40)'/>") },
        { "a chain of clips", Svg(Doubled(50_000, i => $"<clipPath id='g{i}' clip-path='url(#g{i - 1})'><rect width='9' height='9'/></clipPath>", "") + "<rect width='9' height='9' clip-path='url(#g50000)'/>") },
        { "entities of entities", "<!DOCTYPE svg [" + Doubled(40, i => $"<!ENTITY g{i} '&g{i - 1};&g{i - 1};'>", "<!ENTITY g0 'aaaaaaaa'>") + "]>" + Svg("<title>&g40;</title>") },
        { "deep groups", string.Concat(Enumerable.Repeat("<svg>", 100_000)) },
        { "a long path many times", Svg($"<path id='a' d='M0 0{string.Concat(Enumerable.Repeat("h1v1", 50_000))}'/>" + string.Concat(Enumerable.Repeat("<use href='#a'/>", 1000))) },
        { "a filter of very many steps many times", Svg($"<filter id='a'>{string.Concat(Enumerable.Repeat("<feOffset/>", 1000))}</filter><rect id='b' width='9' height='9' filter='url(#a)'/>" + string.Concat(Enumerable.Repeat("<use href='#b'/>", 1000))) },
        { "very many dashes many times", Svg("<path id='a' d='M0 0h90000' stroke='red' stroke-dasharray='1'/>" + string.Concat(Enumerable.Repeat("<use href='#a'/>", 1000))) },
    };

    private static string Doubled(int count, Func<int, string> step, string first) => first + string.Concat(Enumerable.Range(1, count).Select(step));

    [Theory]
    [MemberData(nameof(Bombs))]
    public void Files_made_to_grow_without_end_are_refused(string what, string svg)
    {
        var clock = Stopwatch.StartNew();
        var error = Assert.Throws<InvalidDataException>(() => SvgImage.Parse(svg));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{what}: {clock.Elapsed}, {error.Message}");
    }

    [Theory]
    [InlineData("<rect width='1e30' height='1e30' stroke='red' stroke-width='1e20'/>")]
    [InlineData("<path d='M-1e30 0L1e30 1e30M0 0A1e20 1e-20 0 1 1 5 5' stroke='red'/>")]
    [InlineData("<g transform='scale(1e30)'><g transform='scale(1e30)'><circle r='5' stroke='red'/></g></g>")]
    [InlineData("<g transform='scale(1e-30)'><circle r='1e30' stroke='red' stroke-width='1e30'/></g>")]
    [InlineData("<path d='M0 0L20 10' stroke='red' stroke-width='5' stroke-linejoin='round' stroke-dasharray='1e-20 1e-20'/>")]
    [InlineData("<radialGradient id='a' r='1e-30' fx='1e20' spreadMethod='repeat'><stop/><stop offset='1'/></radialGradient><rect width='20' height='10' fill='url(#a)'/>")]
    [InlineData("<filter id='a' x='-1e30' width='1e35'><feGaussianBlur stdDeviation='1e30'/><feOffset dx='1e30' dy='-1e30'/><feMorphology operator='dilate' radius='1e30'/><feColorMatrix values='1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 1e30 -1e30'/></filter><rect width='20' height='10' filter='url(#a)' transform='rotate(1)'/>")]
    [InlineData("<filter id='a' primitiveUnits='objectBoundingBox'><feGaussianBlur stdDeviation='1e30'/><feTile width='1e-30'/><feComponentTransfer><feFuncA type='gamma' exponent='-1e30' amplitude='0'/></feComponentTransfer><feComposite operator='arithmetic' k1='1e30' k4='-1e30'/></filter><g transform='scale(1e20)'><circle r='1' filter='url(#a)'/></g>")]
    public void Extreme_numbers_draw_something_or_nothing(string content)
    {
        var svg = SvgImage.Parse(Svg(content));
        svg.Rasterize(64, 64);
        svg.Draw(new DrawingContext(), new Rect(0, 0, 1e5f, 1e5f), 1);
    }

    /// <summary>
    /// What ends, however busy the machine: the limits stop these after five seconds each unoptimized, alone, and
    /// without them forty thousand pictures of a million pixels would be painted.
    /// </summary>
    private static readonly TimeSpan s_end = TimeSpan.FromMinutes(2);

    [Fact]
    public void Pictures_that_paint_over_themselves_without_end_stop()
    {
        var clock = Stopwatch.StartNew();
        var svg = SvgImage.Parse(Svg("<g id='a'><g opacity='.99'><rect width='20' height='10' fill='red'/></g></g>" + string.Concat(Enumerable.Repeat("<use href='#a'/>", 40_000))));
        svg.Rasterize(1000, 1000);
        Assert.True(clock.Elapsed < s_end, $"{clock.Elapsed}");
    }

    [Fact]
    public void Filters_that_take_without_end_stop()
    {
        var clock = Stopwatch.StartNew();
        var svg = SvgImage.Parse(Svg("<filter id='a'>" + string.Concat(Enumerable.Range(0, 5000).Select(i => $"<feGaussianBlur stdDeviation='{i % 90}' in='SourceGraphic' result='r{i}'/>")) + $"<feMerge>{string.Concat(Enumerable.Range(0, 5000).Select(i => $"<feMergeNode in='r{i}'/>"))}</feMerge></filter><g id='b'><rect width='20' height='10' fill='red' filter='url(#a)'/></g>" + string.Concat(Enumerable.Repeat("<use href='#b'/>", 10))));
        svg.Rasterize(1000, 1000);
        Assert.True(clock.Elapsed < s_end, $"{clock.Elapsed}");
    }

    /// <summary>What a pixel shows may come from where nothing is shown: outside the picture, or outside the part that is drawn.</summary>
    [Theory]
    [InlineData("<filter id='a' x='-2' width='5' color-interpolation-filters='sRGB'><feOffset dx='30'/></filter><rect x='-30' width='20' height='10' fill='lime' filter='url(#a)'/>")]
    [InlineData("<filter id='a' filterUnits='userSpaceOnUse' x='-50' y='-50' width='100' height='100'><feOffset dx='30'/></filter><rect x='-30' width='20' height='10' fill='lime' filter='url(#a)'/>")]
    [InlineData("<filter id='a' filterUnits='userSpaceOnUse' x='-50' y='-50' width='100' height='100'><feOffset x='-40' y='-40' width='10' height='5'/><feTile/></filter><rect x='-50' y='-50' width='20' height='20' fill='lime' filter='url(#a)'/>")]
    public void Filters_show_what_comes_from_outside(string content) => Assert.Equal((0, 255, 0, 255), Middle(Svg(content)));

    /// <summary>What makes something of nothing makes nothing; what changes an element leaves it as it is.</summary>
    [Theory]
    [InlineData("<feTurbulence/><feComposite in='SourceGraphic' operator='over'/>")]
    [InlineData("<feImage href='x.png'/><feMerge><feMergeNode/><feMergeNode in='SourceGraphic'/></feMerge>")]
    [InlineData("<feConvolveMatrix kernelMatrix='1 1 1 1 1 1 1 1 1'/>")]
    [InlineData("<feDisplacementMap in2='SourceAlpha' scale='9'/>")]
    [InlineData("<feUnknown/>")]
    [InlineData("<feColorMatrix values='1 2 3'/>")]
    [InlineData("<feGaussianBlur stdDeviation='-4'/>")]
    [InlineData("<feOffset in='nothing'/>")]
    public void Steps_of_filters_that_arent_supported_leave_the_element(string steps) =>
        Assert.Equal((0, 255, 0, 255), Middle(Svg($"<filter id='a'>{steps}</filter><rect width='20' height='10' fill='lime' filter='url(#a)'/>")));

    [Theory]
    [InlineData("<g color-interpolation-filters='sRGB'><filter id='a'><feFlood flood-color='#0a0'/></filter></g>", 0, 170, 0, 255)]
    [InlineData("<filter id='a'><feFlood style='flood-color:currentColor;flood-opacity:.4'/></filter>", 0, 49, 102, 102)]
    [InlineData("<filter id='a'><feFlood/><feOffset in='SourceGraphic' result='x'/><feMerge/></filter>", 0, 0, 0, 0)]
    [InlineData("<filter id='a' width='0'><feOffset/></filter>", 0, 0, 0, 0)]
    public void Filters_make_what_they_say(string filter, int r, int g, int b, int a) =>
        Assert.Equal((r, g, b, a), Middle(Svg($"{filter}<rect width='20' height='10' fill='lime' filter='url(#a)'/>"), Colors.Blue));

    public static TheoryData<string> Pictures => SvgSuiteTests.Pictures;

    [Theory]
    [MemberData(nameof(Pictures))]
    public void Damaged_files_are_refused_with_the_documented_exception(string name)
    {
        var data = File.ReadAllBytes(System.IO.Path.Combine(SourceDirectory(), "SvgSuite", name + ".svg"));
        var random = new Random(name.Length * 7919);
        for (var round = 0; round < 300; round++)
        {
            var damaged = data.ToArray();
            if (round % 3 == 0) damaged = damaged[..random.Next(damaged.Length)];
            for (var i = random.Next(1, 8); i > 0 && damaged.Length > 0; i--)
            {
                var at = random.Next(damaged.Length);
                switch (random.Next(4))
                {
                    case 0:
                        damaged[at] = (byte)random.Next(256);
                        break;
                    case 1:
                        damaged[at] = (byte)"0123456789-.e%,'\"<>/=#()"[random.Next(24)];
                        break;
                    case 2:
                        // A piece of it somewhere else.
                        var length = random.Next(1, Math.Min(24, damaged.Length - at) + 1);
                        damaged.AsSpan(at, length).CopyTo(damaged.AsSpan(random.Next(damaged.Length - length + 1)));
                        break;
                    default:
                        damaged = [.. damaged[..at], .. damaged[random.Next(damaged.Length)..]];
                        break;
                }
            }
            Exercise($"{name}, round {round}", damaged);
        }
    }

    private static void Exercise(string what, byte[] data)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            SvgImage.TryReadSize(data, out _);
            if (SvgImage.TryDecode(data, out var image))
            {
                image.Rasterize(60, 45);
                image.Draw(new DrawingContext(), new Rect(0.3f, 0, 33.3f, 71), 1.5f);
            }
        }
        catch (Exception e)
        {
            Assert.Fail($"{what}: {e}\n{Encoding.UTF8.GetString(data)}");
        }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{what} took {clock.Elapsed}.");
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
