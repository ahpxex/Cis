using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The links the system asks the app to open, as <c>application:openURLs:</c> hands them over: each <c>NSURL</c> that
/// isn't a file's, as .NET reads its text.
/// </summary>
public sealed class LinkTests
{
    public LinkTests() => Frameworks.EnsureAppKitLoaded();

    private static Uri? LinkOf(string text)
    {
        using var pool = AutoreleasePool.Push();
        var url = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(text));
        Assert.NotEqual(0, url);
        return MacPlatform.LinkOf(url);
    }

    [Theory]
    // As .NET reads it: the scheme in lower case, an empty path after the host as "/", escapes kept.
    [InlineData("cis-todo://new?title=Milk%20%26%20eggs&due=2026-12-24", "cis-todo://new/?title=Milk%20%26%20eggs&due=2026-12-24")]
    [InlineData("CIS-TODO://show/today", "cis-todo://show/today")]
    [InlineData("mailto:someone@example.org", "mailto:someone@example.org")]
    [InlineData("https://example.org/a%20b#part", "https://example.org/a%20b#part")]
    public void A_link_reads_as_its_text(string text, string expected) => Assert.Equal(expected, LinkOf(text)?.AbsoluteUri);

    [Fact]
    public void A_files_url_or_a_relative_one_is_no_link()
    {
        Assert.Null(LinkOf("file:///tmp/Emma.epub"));
        Assert.Null(LinkOf("show/today"));
        Assert.Null(MacPlatform.LinkOf(0));
    }
}
