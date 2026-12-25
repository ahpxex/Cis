using System.Text.Encodings.Web;
using System.Text.Json;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.Storage;

/// <summary>
/// An app's settings and other small state, kept in one JSON file under names: each value is a <see cref="Signal{T}"/>
/// the app reads, binds and sets as any other, starting with what the file has, and the file follows
/// (<see cref="AutoSave"/>). Nothing is found by reflection, so it trims and compiles ahead of time.
/// </summary>
/// <remarks>
/// <para>
/// Each name has a type, a value it has until set (its fallback), and one signal, however often it is asked for. A value
/// in the file that isn't of the type (written by hand, or by another version) reads as the fallback, and stays in the
/// file until the value is set.
/// </para>
/// <para>
/// Only what was set is written: a value left at its fallback isn't, so a later version's better fallback reaches the
/// user. Names the app never asked for (a newer version's) are kept as they are.
/// </para>
/// <para>
/// For values that stand on their own. A document, a list the user builds or a model with rules of its own is better
/// read and written whole, with <see cref="AutoSave"/>; secrets belong in the platform's secret store.
/// </para>
/// </remarks>
public sealed class KeyValueStore : IDisposable
{
    /// <summary>How long after a change the file has it, at most, unless given.</summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(500);

    private static readonly JsonWriterOptions s_writerOptions = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Dispatcher _dispatcher;
    // In the file's order, new names after: a file the user reads stays put.
    private readonly OrderedDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Signal<int> _changes = new(0);
    private readonly AutoSave _save;

    /// <summary>Opens the store in <paramref name="path"/>, or an empty one when there is no such file yet.</summary>
    /// <param name="dispatcher">The UI thread's: the store is used on it alone.</param>
    /// <param name="path">The file; its folder is made when it is first written.</param>
    /// <param name="failed">Told, on the dispatcher's thread, of a write that failed; it is tried again with the next change.</param>
    /// <param name="delay">How long after a change the file has it, at most: <see cref="DefaultDelay"/> unless given.</param>
    /// <exception cref="IOException">The file is there but can't be read. (One that isn't JSON is set aside, see <see cref="SetAside"/>.)</exception>
    /// <exception cref="UnauthorizedAccessException">The app may not read the file.</exception>
    public KeyValueStore(Dispatcher dispatcher, string path, Action<Exception> failed, TimeSpan? delay = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentException.ThrowIfNullOrEmpty(path);
        _dispatcher = dispatcher;
        dispatcher.VerifyAccess();
        Read(path);
        // The store's own, wherever it is opened: not gone with a component that did.
        AutoSave? save = null;
        Reactive.Reactive.Detached(this, store => save = new AutoSave(dispatcher, path, store.Serialize, delay ?? DefaultDelay, failed));
        _save = save!;
    }

    /// <summary>Where the file is.</summary>
    public string Path => _save.Path;

    /// <summary>Whether a change hasn't reached the file yet.</summary>
    public bool IsPending => _save.IsPending;

    /// <summary>
    /// Where the file went that was there but wasn't a JSON object, so the store started empty: beside it, for a person
    /// to look at. Null when it was read, or there was none.
    /// </summary>
    public string? SetAside { get; private set; }

    /// <summary>The value under <paramref name="name"/>, yes or no.</summary>
    public Signal<bool> Get(string name, bool fallback) =>
        Get(name, fallback, static json => json.GetBoolean(), static (writer, value) => writer.WriteBooleanValue(value));

    /// <summary>The value under <paramref name="name"/>, a whole number.</summary>
    public Signal<int> Get(string name, int fallback) =>
        Get(name, fallback, static json => json.GetInt32(), static (writer, value) => writer.WriteNumberValue(value));

    /// <summary>The value under <paramref name="name"/>, a whole number of 64 bits.</summary>
    public Signal<long> Get(string name, long fallback) =>
        Get(name, fallback, static json => json.GetInt64(), static (writer, value) => writer.WriteNumberValue(value));

    /// <summary>The value under <paramref name="name"/>, a number: finite, as JSON has no others (setting another fails the save).</summary>
    public Signal<double> Get(string name, double fallback) =>
        Get(name, fallback, static json => double.IsFinite(json.GetDouble()) ? json.GetDouble() : throw new FormatException(), static (writer, value) => writer.WriteNumberValue(value));

    /// <summary>The value under <paramref name="name"/>, a text.</summary>
    public Signal<string> Get(string name, string fallback) =>
        Get(name, fallback, static json => json.GetString() ?? throw new FormatException(), static (writer, value) => writer.WriteStringValue(value));

    /// <summary>The value under <paramref name="name"/>, a moment, kept in the round-trip form (ISO 8601).</summary>
    public Signal<DateTimeOffset> Get(string name, DateTimeOffset fallback) =>
        Get(name, fallback, static json => json.GetDateTimeOffset(), static (writer, value) => writer.WriteStringValue(value));

    /// <summary>The value under <paramref name="name"/>, one of an enum's, kept by its name: renaming a member forgets it.</summary>
    public Signal<TEnum> Get<TEnum>(string name, TEnum fallback)
        where TEnum : struct, Enum =>
        Get(name, fallback, static json => Enum.TryParse<TEnum>(json.GetString(), out var value) && Enum.IsDefined(value) ? value : throw new FormatException(),
            static (writer, value) => writer.WriteStringValue(value.ToString()));

    /// <summary>The value under <paramref name="name"/>, of the app's own type, read and written by the app.</summary>
    /// <param name="read">
    /// The value of what the file has. Throwing as <see cref="JsonElement"/>'s methods do (<see cref="InvalidOperationException"/>,
    /// <see cref="FormatException"/>, <see cref="KeyNotFoundException"/>, <see cref="ArgumentException"/>), it says that it isn't one: the fallback stands.
    /// </param>
    /// <param name="write">Writes the value: one JSON value, an object or array whole.</param>
    /// <exception cref="InvalidOperationException">The name was asked for before with another type.</exception>
    public Signal<T> Get<T>(string name, T fallback, Func<JsonElement, T> read, Action<Utf8JsonWriter, T> write)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        _dispatcher.VerifyAccess();
        if (!_entries.TryGetValue(name, out var entry)) _entries.Add(name, entry = new Entry());
        if (entry.Value is { } known)
        {
            return known is Typed<T> typed ? typed.Signal : throw new InvalidOperationException($"'{name}' was asked for with another type before.");
        }
        var value = fallback;
        var isSet = false;
        if (entry.Raw is { } raw)
        {
            try
            {
                value = read(raw);
                isSet = true;
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException)
            {
            }
        }
        var made = new Typed<T>(this, new Signal<T>(value), fallback, write, isSet);
        entry.Value = made;
        Reactive.Reactive.Detached(made, static typed => typed.Follow());
        return made.Signal;
    }

    /// <summary>Whether <paramref name="name"/> was set, now or in the file: its value is the user's, not the fallback.</summary>
    public bool IsSet(string name)
    {
        _dispatcher.VerifyAccess();
        return _entries.TryGetValue(name, out var entry) && (entry.Value?.IsSet ?? entry.Raw is not null);
    }

    /// <summary>Puts <paramref name="name"/> back as if it had never been set: its fallback, and nothing in the file.</summary>
    public void Reset(string name)
    {
        _dispatcher.VerifyAccess();
        if (!IsSet(name)) return;
        var entry = _entries[name];
        entry.Raw = null;
        entry.Value?.Reset();
        _changes.Value = _changes.Peek() + 1;
    }

    /// <summary>Writes what changed now, if anything did, and waits until the file has it: for the app's end.</summary>
    public void Flush() => _save.Flush();

    /// <summary>Flushes, then stops following the values.</summary>
    public void Dispose()
    {
        _save.Dispose();
        foreach (var entry in _entries.Values) entry.Value?.Dispose();
    }

    private void Read(string path)
    {
        byte[] content;
        try
        {
            content = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject()) _entries[property.Name] = new Entry { Raw = property.Value.Clone() };
                return;
            }
        }
        catch (JsonException)
        {
        }
        SetAside = AtomicFile.SetAside(path);
    }

    private byte[] Serialize()
    {
        _ = _changes.Value;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, s_writerOptions))
        {
            writer.WriteStartObject();
            foreach (var (name, entry) in _entries)
            {
                if (entry.Value is { IsSet: true } value)
                {
                    writer.WritePropertyName(name);
                    value.Write(writer);
                }
                else if (entry.Raw is { } raw)
                {
                    writer.WritePropertyName(name);
                    raw.WriteTo(writer);
                }
            }
            writer.WriteEndObject();
        }
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    private void Changed() => _changes.Value = _changes.Peek() + 1;

    /// <summary>What is under a name: as the file had it, and once asked for, the app's value.</summary>
    private sealed class Entry
    {
        public JsonElement? Raw;
        public Typed? Value;
    }

    private abstract class Typed : IDisposable
    {
        public bool IsSet { get; protected set; }

        public abstract void Write(Utf8JsonWriter writer);

        public abstract void Reset();

        public abstract void Dispose();
    }

    private sealed class Typed<T>(KeyValueStore store, Signal<T> signal, T fallback, Action<Utf8JsonWriter, T> write, bool isSet) : Typed
    {
        private IDisposable? _follow;
        private bool _resetting;

        public Signal<T> Signal { get; } = signal;

        public void Follow()
        {
            IsSet = isSet;
            _follow = Reactive.Reactive.Follow(() => Signal.Value, _ =>
            {
                if (_resetting) return;
                IsSet = true;
                store.Changed();
            }, initially: false);
        }

        public override void Write(Utf8JsonWriter writer) => write(writer, Signal.Peek());

        public override void Reset()
        {
            _resetting = true;
            try
            {
                Signal.Value = fallback;
            }
            finally
            {
                _resetting = false;
            }
            IsSet = false;
        }

        public override void Dispose() => _follow?.Dispose();
    }
}
