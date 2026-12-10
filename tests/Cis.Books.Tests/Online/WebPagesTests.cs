using Cis.Books.Online;

namespace Cis.Books.Tests.Online;

/// <summary>Telling a web page sent for a book, and the way on a download page gives to the file.</summary>
public sealed class WebPagesTests
{
    private static readonly Uri s_page = new("https://standardebooks.org/ebooks/a/b/downloads/a_b.epub?source=feed");
    private static readonly Uri s_book = s_page;

    [Theory]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0; url=/ebooks/a/b/downloads/a_b.epub?download-token=1.ab\" />",
        "https://standardebooks.org/ebooks/a/b/downloads/a_b.epub?download-token=1.ab")]
    [InlineData("<META CONTENT='5;URL=a_b.epub?t=1&amp;u=2' HTTP-EQUIV='Refresh'>",
        "https://standardebooks.org/ebooks/a/b/downloads/a_b.epub?t=1&u=2")]
    [InlineData("<meta name=\"viewport\" content=\"width=device-width\"/><meta http-equiv=refresh content=\"0;url='https://standardebooks.org/x.epub'\">",
        "https://standardebooks.org/x.epub")]
    public void A_download_pages_refresh_is_where_it_goes_on_to(string head, string expected)
    {
        var page = $"<?xml version=\"1.0\"?><html><head>{head}</head><body/></html>";
        Assert.Equal(new Uri(expected), WebPages.Continuation(page, s_page, s_book));
    }

    [Theory]
    [InlineData("<meta charset=\"utf-8\"/>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"30\"/>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0; url=https://elsewhere.example/a.epub\"/>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0; url=http://standardebooks.org/a.epub\"/>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0; url=javascript:alert(1)\"/>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0; url=/a.epub")]
    [InlineData("")]
    public void A_page_that_refreshes_nowhere_or_elsewhere_goes_on_nowhere(string head)
    {
        var page = $"<html><head>{head}</head></html>";
        Assert.Null(WebPages.Continuation(page, s_page, s_book));
    }

    [Theory]
    [InlineData("<html>", true)]
    [InlineData("﻿ \r\n\t<?xml version=\"1.0\"?>", true)]
    [InlineData("PK\u0003\u0004", false)]
    [InlineData("   ", false)]
    [InlineData("", false)]
    public void Markup_is_told_by_its_first_character(string start, bool markup) =>
        Assert.Equal(markup, WebPages.LooksLikeMarkup(System.Text.Encoding.UTF8.GetBytes(start)));
}
