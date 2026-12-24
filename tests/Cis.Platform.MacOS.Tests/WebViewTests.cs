namespace Cis.Platform.MacOS.Tests;

/// <summary>What the web views work out themselves; what WebKit does with them, <c>WebPages</c> of the window tests checks.</summary>
public class WebViewTests
{
    // The marketing build has the system's major digits in front of WebKit's own version.
    [Theory]
    [InlineData("20623.1.14.11.9", "WebKit 623.1.14.11.9")]
    [InlineData("623.1", "WebKit 623.1")]
    [InlineData("", "WebKit")]
    public void The_engine_is_called_by_webkits_version(string build, string engine) => Assert.Equal(engine, MacWebViews.EngineOf(build));

    [Theory]
    [InlineData("https", "example.com", 0, "https://example.com")]
    [InlineData("http", "127.0.0.1", 8080, "http://127.0.0.1:8080")]
    [InlineData("http", "::1", 8080, "http://[::1]:8080")]
    [InlineData("http", "[::1]", 0, "http://[::1]")]
    [InlineData("https", "", 0, "")]
    [InlineData("", "", 0, "")]
    public void An_origin_is_written_as_the_app_names_it(string scheme, string host, int port, string origin) =>
        Assert.Equal(origin, MacWebView.OriginOf(scheme, host, port));
}
