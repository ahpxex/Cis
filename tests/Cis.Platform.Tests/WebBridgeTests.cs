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
    [InlineData("about:blank#part-2", "", true, "html")]
    [InlineData("about:blank?x", "", true, null)]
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

    [Fact]
    public void A_message_is_written_only_for_a_page_the_engine_says_may_have_it()
    {
        string[] origins = ["https://example.com", "https://other.example", WebOrigins.Html];
        Assert.Null(WebBridge.MessageScript(origins, "1", "https://evil.example/", null, false));
        Assert.Null(WebBridge.MessageScript(origins, "1", "https://example.com/", "null", false));
        Assert.Null(WebBridge.MessageScript(origins, "1", "about:blank", "https://evil.example", true));
        Assert.Null(WebBridge.MessageScript(origins, "1", "about:blank", null, false));
        Assert.Null(WebBridge.MessageScript([], "1", "https://example.com/", null, false));

        // For the one origin asked about, not the others that may have messages too.
        var script = WebBridge.MessageScript(origins, "{\"secret\":1}", "https://example.com/page", null, false)!;
        Assert.Contains("location.origin === \"https://example.com\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("other.example", script, StringComparison.Ordinal);
        Assert.DoesNotContain("about:", script, StringComparison.Ordinal);
        Assert.Contains("location.protocol === \"about:\" && location.pathname === \"blank\"", WebBridge.MessageScript(origins, "1", null, null, true)!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The page can replace what its prototypes have (Array.prototype.includes), so nothing of theirs may decide who gets
    /// a message: until the script knows where it is, it calls no function.
    /// </summary>
    [Fact]
    public void Where_a_script_is_is_asked_without_calling_anything_a_page_can_replace()
    {
        string[] origins = ["https://example.com", "http://127.0.0.1:8080", WebOrigins.Html];
        const string Test = "if (window !== window.top || !(location.origin === \"https://example.com\")) return;";
        Assert.StartsWith("(() => { " + Test, WebBridge.MessageScript(origins, "1", "https://example.com/", null, false), StringComparison.Ordinal);
        var start = WebBridge.StartScript(origins, "post(s)");
        var asked = start[..start.IndexOf("return;", StringComparison.Ordinal)];
        Assert.Contains("location.origin === \"https://example.com\" || location.origin === \"http://127.0.0.1:8080\" || location.protocol === \"about:\"", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("includes", start, StringComparison.Ordinal);
        Assert.Contains("!(false)", WebBridge.StartScript([], "post(s)"), StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_page_sends_past_the_script_is_read_as_a_message_or_dropped()
    {
        Assert.Equal("{\"a\":1}", WebBridge.ReadMessage("{\"a\":1}"));
        Assert.Null(WebBridge.ReadMessage("not json"));
        Assert.Null(WebBridge.ReadMessage(""));
        Assert.Null(WebBridge.ReadMessage(null));
        Assert.Null(WebBridge.ReadMessage(new string('1', WebBridge.MaxMessageLength + 1)));
        // Half a character as it is, which UTF-8 can't write.
        Assert.Null(WebBridge.ReadMessage("\"\ud800\""));
    }

    // JSON.stringify writes half a character as its escape, which .NET reads as JSON and throws at as the string is read.
    [Theory]
    [InlineData(@"""\ud800""", @"""\uFFFD""")]
    [InlineData(@"""\udc00\ud83d\ude00\ud83d""", @"""\uFFFD\ud83d\ude00\uFFFD""")]
    [InlineData(@"""\ud83d\ud83d\ude00""", @"""\uFFFD\ud83d\ude00""")]
    [InlineData(@"""\\ud800 \n\u00e9""", @"""\\ud800 \n\u00e9""")]
    [InlineData(@"{""\ud800"":1}", @"{""\uFFFD"":1}")]
    public void Half_a_character_is_the_replacement_character(string sent, string read)
    {
        Assert.Equal(read, WebBridge.ReadMessage(sent));
        Assert.Equal(read, WebBridge.ReadResult(sent));
        using var document = System.Text.Json.JsonDocument.Parse(read);
        if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.String) Assert.NotNull(document.RootElement.GetString());
    }

    [Fact]
    public void A_scripts_result_is_json_or_the_scripts_failure()
    {
        Assert.Null(WebBridge.ReadResult(null));
        Assert.Null(WebBridge.ReadResult(""));
        Assert.Equal("null", WebBridge.ReadResult("null"));
        Assert.Throws<WebScriptException>(() => WebBridge.ReadResult("a page's own JSON.stringify wrote this"));
    }

    [Fact]
    public void A_host_with_letters_none_may_have_has_no_origin() => Assert.Null(WebOrigins.Of(new Uri("http://ex\u0600a/")));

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
