namespace Cis.Platform.Headless.Tests;

/// <summary>Opening a URL with the system's app for it (<see cref="IPlatform.OpenUrl"/>), as the headless backend records it.</summary>
public partial class HeadlessTests
{
    [Fact]
    public void Urls_the_app_opens_are_recorded_in_order_and_answered_as_the_options_say()
    {
        var platform = new HeadlessPlatform();
        Assert.True(platform.OpenUrl(new Uri("https://example.com/books")));
        Assert.True(platform.OpenUrl(new Uri("mailto:someone@example.com")));
        Assert.Equal(["https://example.com/books", "mailto:someone@example.com"], platform.OpenedUrls.Select(u => u.ToString()));

        var none = new HeadlessPlatform(new HeadlessOptions { OpensUrls = false });
        Assert.False(none.OpenUrl(new Uri("https://example.com")));
        Assert.Single(none.OpenedUrls);
    }

    [Fact]
    public void A_relative_url_is_refused()
    {
        var platform = new HeadlessPlatform();
        Assert.Throws<ArgumentException>(() => platform.OpenUrl(new Uri("books/1", UriKind.Relative)));
        Assert.Empty(platform.OpenedUrls);
    }
}
