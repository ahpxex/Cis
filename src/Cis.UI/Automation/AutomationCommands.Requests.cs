using System.Buffers;
using System.Text.Json;
using Cis.Platform;

namespace Cis.UI.Automation;

// Reading requests: keys and modifiers by name, and the arguments of a command.
internal sealed partial class AutomationCommands
{
    // ---- Keys ------------------------------------------------------------------------------------------------

    /// <summary>A key with its modifiers, written as "Shift+Tab", "Shortcut+S", "Enter", "a".</summary>
    private static (Key Key, KeyModifiers Modifiers) ParseKey(Window window, string spec)
    {
        var parts = spec.Split('+', StringSplitOptions.TrimEntries);
        // "Shortcut++" is the Plus key... spelled out as "Equal" with Shift on most layouts; a lone "+" is no key name.
        if (parts.Any(p => p.Length == 0)) throw new AutomationException($"\"{spec}\" isn't a key: write keys as \"Shift+Tab\".");
        var modifiers = KeyModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++) modifiers |= Modifier(window, parts[i]) ?? throw new AutomationException($"\"{parts[i]}\" isn't a modifier: Shift, Control, Alt (Option), Meta (Command), or Shortcut.");
        return (KeyNamed(parts[^1]), modifiers);
    }

    private static KeyModifiers Modifiers(Window window, string? spec)
    {
        if (spec is null) return KeyModifiers.None;
        var modifiers = KeyModifiers.None;
        foreach (var part in spec.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            modifiers |= Modifier(window, part) ?? throw new AutomationException($"\"{part}\" isn't a modifier: Shift, Control, Alt (Option), Meta (Command), or Shortcut.");
        }
        return modifiers;
    }

    private static KeyModifiers? Modifier(Window window, string name) => name.ToLowerInvariant() switch
    {
        "shift" => KeyModifiers.Shift,
        "control" or "ctrl" => KeyModifiers.Control,
        "alt" or "option" or "opt" => KeyModifiers.Alt,
        "meta" or "command" or "cmd" => KeyModifiers.Meta,
        "shortcut" => window.KeyBindings.ShortcutModifier(),
        _ => null,
    };

    private static Key KeyNamed(string name)
    {
        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z') return (Key)((int)Key.A + (c - 'A'));
            if (c is >= '0' and <= '9') return (Key)((int)Key.Digit0 + (c - '0'));
        }
        var alias = name.ToLowerInvariant() switch
        {
            "return" => Key.Enter,
            "esc" => Key.Escape,
            "up" => Key.ArrowUp,
            "down" => Key.ArrowDown,
            "left" => Key.ArrowLeft,
            "right" => Key.ArrowRight,
            "del" or "forwarddelete" => Key.Delete,
            "pgup" => Key.PageUp,
            "pgdn" => Key.PageDown,
            _ => (Key?)null,
        };
        if (alias is { } aliased) return aliased;
        return Enum.TryParse<Key>(name, ignoreCase: true, out var key) && Enum.IsDefined(key) && key != Key.Unidentified
            ? key
            : throw new AutomationException($"There is no key \"{name}\": name it as Cis.Platform.Key does (Enter, Tab, ArrowUp, PageDown, F5, A, Digit1, Comma…).");
    }

    // ---- Reading requests ------------------------------------------------------------------------------------

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is a string."),
        } : null;

    private static double? Double(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is a number."),
        } : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var n) => n,
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is a whole number."),
        } : null;

    private static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is true or false."),
        } : null;

    private static JsonElement Object(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : throw new AutomationException($"\"{name}\" is an object: a \"label\" (and \"role\"), an \"element\", or \"x\" and \"y\".");

    private static TimeSpan Seconds(JsonElement e, string name, double fallback)
    {
        var seconds = Double(e, name) ?? fallback;
        if (seconds < 0 || seconds > 600) throw new AutomationException($"\"{name}\" is a number of seconds from 0 to 600.");
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>A reply being made: its fields, written as one JSON line.</summary>
    private sealed class Reply
    {
        private readonly List<(string Name, double Value)> _numbers = new();
        private readonly List<(string Name, byte[] Json)> _json = new();
        private string? _error;

        public JsonElement? Id { get; set; }
        public string? Text { get; set; }
        public bool? Settled { get; set; }
        public bool Animating { get; set; }
        // Why the window kept asking for frames, when it didn't settle.
        public string? FrameRequests { get; set; }
        public Action? AfterReply { get; set; }

        public void Number(string name, double value) => _numbers.Add((name, value));

        /// <summary>Adds a field whose value <paramref name="write"/> writes now (on the UI thread, where what it reads lives).</summary>
        public void Json(string name, Action<Utf8JsonWriter> write)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer)) write(json);
            _json.Add((name, buffer.WrittenSpan.ToArray()));
        }

        public void Fail(string error) => _error = error;

        public byte[] ToJsonLine()
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                if (Id is { } id)
                {
                    json.WritePropertyName("id");
                    id.WriteTo(json);
                }
                json.WriteBoolean("ok", _error is null);
                if (_error is not null)
                {
                    json.WriteString("error", _error);
                }
                else
                {
                    if (Text is not null) json.WriteString("text", Text);
                    foreach (var (name, value) in _numbers) json.WriteNumber(name, value);
                    foreach (var (name, value) in _json)
                    {
                        json.WritePropertyName(name);
                        json.WriteRawValue(value, skipInputValidation: true);
                    }
                }
                if (Settled is { } settled) json.WriteBoolean("settled", settled);
                if (Animating) json.WriteBoolean("animating", true);
                if (FrameRequests is not null) json.WriteString("frames", FrameRequests);
                json.WriteEndObject();
            }
            buffer.Write("\n"u8);
            return buffer.WrittenSpan.ToArray();
        }
    }
}
