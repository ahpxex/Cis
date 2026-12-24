using System.Text.Json;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// A web page in the window: the gallery's own, written here, so that nothing is asked of the network; what it and the
/// app say to each other, and what becomes of it under a dialog.
/// </summary>
public static class WebViewPage
{
    /// <summary>The name of the page's view, which the tests find it by.</summary>
    public const string PageName = "A page of the gallery's";

    /// <summary>The page: a field and a button that count and tell the app, and a line the app's words show in.</summary>
    private const string Html = """
        <!doctype html>
        <html lang="en">
        <title>Hello from a page</title>
        <style>
          :root { color-scheme: light dark; font: 13px system-ui, sans-serif }
          body { margin: 0; padding: 16px; background: #eaf1fb; color: #14253d }
          h1 { font-size: 20px; margin: 0 0 8px }
          button, input { font: inherit; padding: 5px 10px; border-radius: 6px; border: 1px solid #8aa4c8; background: #fff; color: inherit }
          button { background: #2563eb; border-color: #2563eb; color: #fff }
          #said { min-height: 1.4em }
          @media (prefers-color-scheme: dark) { body { background: #17243a; color: #dfe9f8 } input { background: #22324d } }
        </style>
        <h1>Drawn by the system’s browser engine</h1>
        <p><input id="name" value="World" aria-label="Your name"> <button id="tell">Tell the App</button></p>
        <p id="said">The app hasn’t said anything.</p>
        <p><a href="https://example.com/" target="_blank">A link that leaves for the browser</a></p>
        <script>
          let presses = 0
          document.getElementById('tell').onclick = () => cis.postMessage({ name: document.getElementById('name').value, presses: ++presses })
          cis.onmessage = message => document.getElementById('said').textContent = 'The app says: ' + message
        </script>
        """;

    public static void Build() =>
        Page(GalleryPage.WebView, () =>
        {
            var page = UseWebPage(html: Html, options: new WebPageOptions { KeepsData = false, MessageOrigins = [WebOrigins.Html] });
            var heard = new Signal<string>("The page hasn't said anything.");
            var words = new Signal<string?>(null);
            page.MessageReceived += message => heard.Value = Heard(message.Json);
            var window = UseWindow();
            Example("A page and the app", () =>
            {
                Note("The page is HTML of the app's, shown by WebKit on a Mac and by WebView2 on Windows. It gets nothing of the " +
                    "app's by itself: these two talk because the app named the page's origin. Links that want a window of their own open in your browser.");
                StackPanel(spacing: 10, maxWidth: 460, horizontalAlignment: Alignment.Start, content: () =>
                {
                    Label(() => page.IsLoading.Value ? "Loading…" : page.Title.Value is { Length: > 0 } title ? title : "No page", fontWeight: 600);
                    WebView(page, height: 200, accessibilityLabel: PageName);
                    Flex(spacing: 8, wrap: true, content: () =>
                    {
                        Button("Say Hello", enabled: Bind(() => !page.IsLoading.Value && page.Problem.Value is null),
                            onClick: () => page.PostMessage("\"Hello from Cis!\""));
                        Button("Read the Name", enabled: Bind(() => !page.IsLoading.Value && page.Problem.Value is null),
                            onClick: () => window.Dispatcher.Observe(ReadAsync(page, words)));
                        Button("Load Again", enabled: Bind(() => page.Problem.Value is null), onClick: () => page.LoadHtml(Html));
                    });
                    Note(() => heard.Value);
                    Note(() => words.Value ?? "A script run in the page answers here.");
                });
            });
            Example("Under a dialog", () =>
            {
                var asking = new Signal<bool>(false);
                Note("The engine draws over what the window draws. When something of the window's comes over the page, a picture of the page " +
                    "stands in for it until it is gone; menus and pop-overs have windows of their own and go over the page itself.");
                Button("Ask over the Page…", horizontalAlignment: Alignment.Start, onClick: () => asking.Value = true);
                Confirm(asking, "Is the page still there?", message: "Dimmed behind this is a picture of it.", confirm: "It Is");
            });
            Keyboard(
                ("Tab", "Goes into the page, through its fields and links, and out at its end; Shift+Tab the other way."),
                ("The app's shortcuts", "Work in the page too, before the page sees them."));
            ScreenReader("The page is a group of its name, and reads as in a browser: inside the group on a Mac, after the window's own content on Windows.");
        });

    // A page's words are somebody else's: read as data, whatever they are.
    private static string Heard(string json)
    {
        try
        {
            using var read = JsonDocument.Parse(json);
            if (read.RootElement is { ValueKind: JsonValueKind.Object } said
                && said.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && said.TryGetProperty("presses", out var presses) && presses.TryGetInt32(out var count))
            {
                return $"The page says: {name.GetString()}, {count} {(count == 1 ? "time" : "times")}.";
            }
        }
        catch (JsonException)
        {
            // Not this page's.
        }
        return "The page said something else.";
    }

    private static async Task ReadAsync(WebPage page, Signal<string?> words)
    {
        try
        {
            words.Value = $"The script read: {await page.RunScriptAsync("return document.getElementById('name').value")}";
        }
        catch (Exception ex) when (ex is WebScriptException or OperationCanceledException or InvalidOperationException)
        {
            words.Value = $"The script failed: {ex.Message}";
        }
    }
}
