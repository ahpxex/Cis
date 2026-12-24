namespace Cis.Platform.Tests;

/// <summary>Origins as a browser writes them, which senders of messages are believed, and names of downloads made safe.</summary>
public class WebBridgeTests
{
    [Theory]
    [InlineData("https://example.com/a?b#c", "https://example.com")]
    [InlineData("https://EXAMPLE.com:443/", "https://example.com")]
    [InlineData("http://127.0.0.1:8080/x", "http://127.0.0.1:8080")]
    [InlineData("http://[::1]:8080/x", "http://[::1]:8080")]
    [InlineData("https://bücher.example/", "https://xn--bcher-kva.example")]
    [InlineData("about:blank", null)]
    [InlineData("data:text/html,hi", null)]
    [InlineData("file:///etc/hosts", null)]
    public void An_origin_is_the_scheme_the_host_and_a_port_not_the_schemes_own(string url, string? origin) =>
        Assert.Equal(origin, WebOrigins.Of(new Uri(url)));

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://localhost:3000", true)]
    [InlineData("html", true)]
    [InlineData("https://example.com/", false)]
    [InlineData("https://example.com:443", false)]
    [InlineData("https://*.example.com", false)]
    [InlineData("*", false)]
    [InlineData("null", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void An_origin_named_is_written_exactly(string? origin, bool valid) => Assert.Equal(valid, WebOrigins.IsValid(origin));

    [Theory]
    [InlineData("https://example.com/page", "https://example.com", false, "https://example.com")]
    [InlineData("https://example.com/page", null, false, "https://example.com")]
    [InlineData("https://example.com.evil.test/", null, false, null)]
    [InlineData("http://example.com/", null, false, null)]
    [InlineData("https://example.com:8443/", null, false, null)]
    // Sandboxed by its server: its address's origin isn't its own.
    [InlineData("https://example.com/page", "null", false, null)]
    [InlineData("about:blank", null, true, "html")]
    [InlineData("", "", true, "html")]
    [InlineData("about:blank", null, false, null)]
    [InlineData("about:blank", "https://example.com", true, null)]
    [InlineData("data:text/html,hi", null, true, null)]
    public void A_sender_is_believed_by_the_engines_word(string document, string? engine, bool showsHtml, string? origin) =>
        Assert.Equal(origin, WebBridge.AllowedSender(["https://example.com", WebOrigins.Html], document, engine, showsHtml));

    [Fact]
    public void No_one_is_believed_unless_named()
    {
        Assert.Null(WebBridge.AllowedSender([], "https://example.com/", "https://example.com", false));
        Assert.Null(WebBridge.AllowedSender(["https://example.com"], "about:blank", null, true));
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("../../.ssh/authorized_keys", "authorized_keys")]
    [InlineData("C:\\Windows\\evil.exe", "evil.exe")]
    [InlineData("a:b.txt", "b.txt")]
    [InlineData(".bashrc", "bashrc")]
    [InlineData("na\u0000me?.txt", "name.txt")]
    [InlineData("...", "download")]
    [InlineData("", "download")]
    [InlineData(null, "download")]
    public void A_name_from_a_server_has_no_folder_and_nothing_the_system_minds(string? name, string safe) =>
        Assert.Equal(safe, WebBridge.SafeFileName(name));

    [Fact]
    public void What_the_app_gives_a_page_is_quoted_so_it_cant_end_the_script()
    {
        var quoted = WebBridge.Quote("</script>\"'\u2028\n\\");
        Assert.DoesNotContain("<", quoted, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", quoted, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", quoted, StringComparison.Ordinal);
        Assert.Equal('"', quoted[^1]);
        Assert.Throws<ArgumentException>(() => WebBridge.CheckMessage("not json"));
        WebBridge.CheckMessage("{\"a\":[1,null]}");
    }

    [Fact]
    public void Only_web_pages_load_and_html_has_a_limit()
    {
        Assert.Throws<ArgumentException>(() => WebBridge.Check(new Uri("file:///etc/hosts")));
        Assert.Throws<ArgumentException>(() => WebBridge.Check(new Uri("javascript:alert(1)")));
        Assert.Throws<ArgumentException>(() => WebBridge.Check(new Uri("/relative", UriKind.Relative)));
        WebBridge.Check(new Uri("https://example.com"));
        WebBridge.Check(new string('a', IWebView.MaxHtmlBytes));
        Assert.Throws<ArgumentException>(() => WebBridge.Check(new string('é', IWebView.MaxHtmlBytes)));
    }
}
