using System.Text.Json;

namespace Cis.Platform.Windows;

/// <summary>
/// What the engine's DevTools protocol answers a web view's questions with (<see cref="WinWebView"/>). An answer holds
/// what a page made (a script's result, what it threw), so any of it may be anything: what can't be read is the script's
/// failure or no answer, never the app's.
/// </summary>
internal static class DevToolsAnswers
{
    /// <summary>The string the script's wrapper returned (<c>Runtime.evaluate</c>), to read with <see cref="WebBridge.ReadResult"/>.</summary>
    /// <exception cref="WebScriptException">The script threw, in its words; or the answer can't be read.</exception>
    public static string? ReadScript(string answer)
    {
        try
        {
            using var document = JsonDocument.Parse(answer);
            if (document.RootElement.TryGetProperty("exceptionDetails", out var details)) throw new WebScriptException(Thrown(details));
            return document.RootElement.GetProperty("result").TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            throw new WebScriptException("What the script gave can't be read.");
        }
    }

    /// <summary>
    /// The origin of the page shown as the browser judges it (<c>Page.getFrameTree</c>): empty for one of nobody else's (a
    /// page in a sandbox, the app's HTML), null where the answer doesn't say, which no page is trusted by.
    /// </summary>
    public static string? ReadOrigin(string? answer)
    {
        if (answer is null) return null;
        try
        {
            using var document = JsonDocument.Parse(answer);
            var origin = document.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("securityOrigin").GetString();
            return origin is "://" or "null" ? "" : origin;
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            return null;
        }
    }

    // An error's description has its stack under it.
    private static string Thrown(JsonElement details)
    {
        if (details.TryGetProperty("exception", out var exception))
        {
            if (exception.TryGetProperty("description", out var description) && description.GetString() is { } text) return text.Split('\n')[0];
            if (exception.TryGetProperty("value", out var value)) return value.ToString();
        }
        return details.TryGetProperty("text", out var said) && said.GetString() is { } words ? words : "The script failed.";
    }

    // Not JSON; of other kinds than it should be, or text with half a character in it; without what it should have.
    private static bool IsUnreadable(Exception ex) => ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException;
}
