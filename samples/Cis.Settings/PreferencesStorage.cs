using System.Text.Json;
using Cis.Platform;

namespace Cis.Settings;

/// <summary>
/// Keeps the settings in a JSON file: read once at start, written whole after changes (<see cref="Cis.Storage.AutoSave"/>,
/// all or nothing, so a crash mid-write leaves the last complete one).
/// </summary>
/// <remarks>
/// Written and read by hand with the JSON writer and document (no reflection, so trimming and NativeAOT keep it). A
/// setting missing, of the wrong kind or out of range keeps its default, and unknown ones are skipped, so a file from
/// an older or newer version, or edited by hand, still opens with everything it can say.
/// </remarks>
public sealed class PreferencesStorage(string path)
{
    private const int Version = 1;

    public string Path { get; } = path;

    /// <summary>Where the app keeps its settings: <c>~/Library/Application Support/Cis Settings/settings.json</c> on macOS.</summary>
    public static PreferencesStorage Default()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        return new PreferencesStorage(System.IO.Path.Combine(folder, "Cis Settings", "settings.json"));
    }

    /// <summary>Whether there is a file to read.</summary>
    public bool Exists => File.Exists(Path);

    /// <summary>Sets <paramref name="preferences"/> from the file, in one change.</summary>
    /// <exception cref="InvalidDataException">The file isn't JSON, or doesn't hold an object.</exception>
    public void Load(Preferences preferences)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllBytes(Path));
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{Path} isn't valid JSON: {e.Message}", e);
        }
        using var _ = document;
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{Path} doesn't hold settings.");
        Reactive.Reactive.Batch(() =>
        {
            var p = preferences;
            p.DisplayName.Value = String(root, "displayName") ?? "";
            p.Language.Value = String(root, "language") is { } language && Preferences.Languages.Contains(language) ? language : Preferences.DefaultLanguage;
            p.AutomaticUpdates.Value = Bool(root, "automaticUpdates", true);
            p.Channel.Value = Enum(root, "updateChannel", UpdateChannel.Stable);
            p.Appearance.Value = Enum(root, "appearance", Appearance.System);
            p.Accent.Value = Enum(root, "accent", AccentColor.Blue);
            p.CustomAccent.Value = String(root, "customAccent") is { } custom && Color.TryParse(custom, out var picked)
                ? picked.WithAlpha(1)
                : Preferences.DefaultCustomAccent;
            p.TextSize.Value = Number(root, "textSize") is { } size && size >= Preferences.MinTextSize && size <= Preferences.MaxTextSize
                ? Math.Round(size)
                : Preferences.DefaultTextSize;
            p.Notifications.Value = Bool(root, "notifications", true);
            p.Previews.Value = Enum(root, "previews", Previews.WhenUnlocked);
            p.Sounds.Value = Bool(root, "sounds", true);
            p.Badges.Value = Bool(root, "badges", true);
            p.QuietHours.Value = Bool(root, "quietHours", false);
            p.QuietFrom.Value = Hour(root, "quietFrom") ?? Preferences.DefaultQuietFrom;
            p.QuietTo.Value = Hour(root, "quietTo") ?? Preferences.DefaultQuietTo;
            p.ShareUsage.Value = Bool(root, "shareUsage", false);
            p.CrashReports.Value = Bool(root, "crashReports", true);
            p.ConfirmReset.Value = Bool(root, "confirmReset", false);
            p.Placement.Value = Placement(root, "window");
        });
    }

    /// <summary>The settings as the file holds them. Reads every setting, so an effect calling it reruns on any change.</summary>
    public static byte[] Serialize(Preferences p)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("version", Version);
            json.WriteString("displayName", p.DisplayName.Value);
            json.WriteString("language", p.Language.Value);
            json.WriteBoolean("automaticUpdates", p.AutomaticUpdates.Value);
            json.WriteString("updateChannel", p.Channel.Value.ToString());
            json.WriteString("appearance", p.Appearance.Value.ToString());
            json.WriteString("accent", p.Accent.Value.ToString());
            json.WriteString("customAccent", p.CustomAccent.Value.ToString());
            json.WriteNumber("textSize", p.TextSize.Value);
            json.WriteBoolean("notifications", p.Notifications.Value);
            json.WriteString("previews", p.Previews.Value.ToString());
            json.WriteBoolean("sounds", p.Sounds.Value);
            json.WriteBoolean("badges", p.Badges.Value);
            json.WriteBoolean("quietHours", p.QuietHours.Value);
            json.WriteNumber("quietFrom", p.QuietFrom.Value);
            json.WriteNumber("quietTo", p.QuietTo.Value);
            json.WriteBoolean("shareUsage", p.ShareUsage.Value);
            json.WriteBoolean("crashReports", p.CrashReports.Value);
            json.WriteBoolean("confirmReset", p.ConfirmReset.Value);
            if (p.Placement.Value is { } placement)
            {
                json.WriteStartObject("window");
                json.WriteNumber("x", placement.Bounds.X);
                json.WriteNumber("y", placement.Bounds.Y);
                json.WriteNumber("width", placement.Bounds.Width);
                json.WriteNumber("height", placement.Bounds.Height);
                json.WriteBoolean("fullScreen", placement.IsFullScreen);
                // Maximized, it opens so again; minimized, it opens as it was before, not back in the Dock.
                json.WriteBoolean("maximized", placement.IsMaximized);
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    // ---- Reading fields ---------------------------------------------------------------------------------------------
    // Every reader checks the kind of value before reading it (the document's Try methods throw on the wrong kind), so a
    // field of the wrong kind reads as missing.

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(JsonElement element, string name, bool fallback) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        } : fallback;

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            && double.IsFinite(number)
            ? number
            : null;

    private static int? Hour(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var hour)
            && hour is >= 0 and < 24
            ? hour
            : null;

    /// <summary>Where the window was: none when anything about it is missing or makes no sense (a size that isn't positive).</summary>
    private static WindowPlacement? Placement(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object) return null;
        if (Number(window, "x") is not { } x || Number(window, "y") is not { } y || Number(window, "width") is not { } width
            || Number(window, "height") is not { } height || width <= 0 || height <= 0)
        {
            return null;
        }
        return new WindowPlacement(new Rect((float)x, (float)y, (float)width, (float)height), Bool(window, "fullScreen", false), Bool(window, "maximized", false));
    }

    private static T Enum<T>(JsonElement element, string name, T fallback)
        where T : struct, Enum =>
        String(element, name) is { } text && !text.Any(char.IsDigit)
            && System.Enum.TryParse<T>(text, ignoreCase: false, out var parsed) && System.Enum.IsDefined(parsed)
            ? parsed
            : fallback;
}
