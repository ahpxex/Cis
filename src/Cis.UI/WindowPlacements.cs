using System.Text.Json;
using Cis.Platform;
using Cis.Reactive;
using Cis.Storage;

namespace Cis.UI;

/// <summary>
/// Where the app's named windows were last (<see cref="Window.PlacementName"/>), kept in a file from one run to the next:
/// what the user moved, resized, maximized or put in full screen opens so again.
/// </summary>
/// <remarks>
/// The file is written soon after a change, off the UI thread, and as a window closes and the app ends. It is only a
/// convenience: a file that can't be read or written is as good as none, and nothing is said of it.
/// </remarks>
public sealed class WindowPlacements
{
    private const int Version = 1;

    private static readonly TimeSpan s_delay = TimeSpan.FromSeconds(1);

    private readonly SortedDictionary<string, WindowPlacement> _placements = new(StringComparer.Ordinal);
    private readonly Signal<int> _changes = new(0);
    private string? _file;
    private bool _loaded;
    private bool _chosen;
    private AutoSave? _save;

    private readonly Application _app;

    internal WindowPlacements(Application app) => _app = app;

    /// <summary>
    /// The file they are kept in; null to keep them for this run alone, as an app does that isn't run by <c>DesktopApp</c>
    /// (a test). <c>DesktopApp.Run</c> gives an app without one <c>window-placements.json</c> in the folder of the app's
    /// own that the system has for such things. An app that keeps its data elsewhere (a profile, a run on sample data)
    /// sets it, or clears it with <see cref="KeepForThisRun"/>, before its first window opens.
    /// </summary>
    /// <exception cref="InvalidOperationException">They were read already: a named window opened.</exception>
    public string? File
    {
        get => _file;
        set
        {
            if (_loaded) throw new InvalidOperationException("The app's window placements were read already: say where they are before the first named window opens.");
            _file = value;
            _chosen = true;
        }
    }

    /// <summary>The app is about to run: they are kept in <paramref name="file"/> unless it said otherwise, or read them already.</summary>
    internal void KeepIn(string file)
    {
        if (!_chosen && !_loaded) File = file;
    }

    /// <summary>Keeps them for this run alone, writing no file: <see cref="File"/> set to null.</summary>
    public void KeepForThisRun() => File = null;

    /// <summary>Where the window named <paramref name="name"/> was last; null if it was never moved from where it opened.</summary>
    public WindowPlacement? Find(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Load();
        return _placements.TryGetValue(name, out var placement) ? placement : null;
    }

    /// <summary>
    /// Forgets where the window was: it opens next as the app gives it, unless it is moved again. For a command that
    /// resets the app's windows.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public void Forget(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        _ = _app.Dispatcher;
        Load();
        if (!_placements.ContainsKey(name)) return;
        Follow();
        _ = _placements.Remove(name);
        _changes.Value = _changes.Peek() + 1;
    }

    /// <summary>Notes where the window is now. Without allocating, as it is called for each step of a drag.</summary>
    internal void Note(string name, WindowPlacement placement)
    {
        Load();
        // Minimized, it opens as it was before, not back in the Dock.
        placement = placement with { IsMinimized = false };
        if (_placements.TryGetValue(name, out var known) && known == placement) return;
        Follow();
        _placements[name] = placement;
        _changes.Value = _changes.Peek() + 1;
    }

    /// <summary>Keeps the file in step, from what it holds now: called before the first change, which is then one to write.</summary>
    private void Follow()
    {
        if (_file is { } file) _save ??= new AutoSave(_app.Dispatcher, file, Serialize, s_delay, static _ => { });
    }

    /// <summary>Writes what isn't written yet, now: a window closed.</summary>
    internal void Flush() => _save?.Flush();

    /// <summary>The app is ending: writes what isn't written yet, and stops.</summary>
    internal void Close()
    {
        _save?.Dispose();
        _save = null;
    }

    private byte[] Serialize()
    {
        _ = _changes.Value;
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("version", Version);
            json.WriteStartObject("windows");
            foreach (var (name, placement) in _placements)
            {
                json.WriteStartObject(name);
                json.WriteNumber("x", placement.Bounds.X);
                json.WriteNumber("y", placement.Bounds.Y);
                json.WriteNumber("width", placement.Bounds.Width);
                json.WriteNumber("height", placement.Bounds.Height);
                json.WriteBoolean("fullScreen", placement.IsFullScreen);
                json.WriteBoolean("maximized", placement.IsMaximized);
                json.WriteEndObject();
            }
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    private void Load()
    {
        if (_loaded) return;
        _loaded = true;
        if (_file is null) return;
        try
        {
            if (!System.IO.File.Exists(_file)) return;
            using var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(_file));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("windows", out var windows)
                || windows.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            foreach (var window in windows.EnumerateObject())
            {
                if (Read(window.Value) is { } placement) _placements[window.Name] = placement;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Not readable: the windows open as the app gives them.
        }
    }

    /// <summary>A window's placement in the file; null when anything of it is missing or makes no sense.</summary>
    private static WindowPlacement? Read(JsonElement window)
    {
        if (window.ValueKind != JsonValueKind.Object) return null;
        if (Number(window, "x") is not { } x || Number(window, "y") is not { } y || Number(window, "width") is not { } width ||
            Number(window, "height") is not { } height || width <= 0 || height <= 0)
        {
            return null;
        }
        return new WindowPlacement(new Rect(x, y, width, height), Is(window, "fullScreen"), Is(window, "maximized"));
    }

    private static float? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var number) && float.IsFinite(number)
            ? number
            : null;

    private static bool Is(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
