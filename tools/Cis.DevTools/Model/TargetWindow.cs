using System.Text.Json;

namespace Cis.DevTools;

/// <summary>A window of the app inspected, as its <c>windows</c> command lists it.</summary>
/// <param name="Id">The id the automation channel gave it, which commands name it by.</param>
/// <param name="Title">Its title.</param>
/// <param name="HasKeyboard">Whether it has the keyboard.</param>
public sealed record TargetWindow(long Id, string Title, Size Size, bool HasKeyboard)
{
    /// <summary>The windows in a <c>windows</c> reply, in its order.</summary>
    public static IReadOnlyList<TargetWindow> ListIn(JsonElement reply)
    {
        var windows = new List<TargetWindow>();
        if (!reply.TryGetProperty("windows", out var list)) return windows;
        foreach (var window in list.EnumerateArray())
        {
            windows.Add(new TargetWindow(
                window.GetProperty("id").GetInt64(),
                window.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "",
                new Size(Number(window, "width"), Number(window, "height")),
                window.TryGetProperty("keyboard", out var keyboard) && keyboard.ValueKind == JsonValueKind.True));
        }
        return windows;

        static float Number(JsonElement json, string name) =>
            json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetSingle() : 0;
    }
}
