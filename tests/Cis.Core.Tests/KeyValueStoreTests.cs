using System.Text.Json;
using Cis.Reactive;
using Cis.Storage;
using Cis.Threading;

namespace Cis.Core.Tests;

/// <summary>Settings kept in a file under names (<see cref="KeyValueStore"/>).</summary>
public sealed class KeyValueStoreTests : IDisposable
{
    private enum Look
    {
        System,
        Light,
        Dark,
    }

    private readonly record struct Place(int X, int Y);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cis-store-{Guid.NewGuid():N}");
    private readonly ManualClock _clock = new();
    private readonly Dispatcher _dispatcher;
    private readonly List<Exception> _failures = [];

    public KeyValueStoreTests() => _dispatcher = new Dispatcher(() => { }, _clock);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private string File => Path.Combine(_folder, "settings.json");

    private KeyValueStore Open() => new(_dispatcher, File, _failures.Add);

    private void Write(string json)
    {
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, json);
    }

    private static Signal<Place> GetPlace(KeyValueStore store) => store.Get("place", new Place(1, 2),
        json => new Place(json.GetProperty("x").GetInt32(), json.GetProperty("y").GetInt32()),
        (writer, place) =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("x", place.X);
            writer.WriteNumber("y", place.Y);
            writer.WriteEndObject();
        });

    [Fact]
    public void Values_of_each_type_come_back_as_they_were_set()
    {
        var when = new DateTimeOffset(2026, 12, 25, 3, 4, 5, TimeSpan.FromHours(8));
        using (var store = Open())
        {
            store.Get("sidebar", true).Value = false;
            store.Get("count", 1).Value = int.MinValue;
            store.Get("bytes", 1L).Value = long.MaxValue;
            store.Get("size", 13.0).Value = 14.5;
            store.Get("name", "").Value = "\u8bfb\u8005 \"A\" & B";
            store.Get("look", Look.System).Value = Look.Dark;
            store.Get("seen", default(DateTimeOffset)).Value = when;
            GetPlace(store).Value = new Place(3, 4);
        }
        using var again = Open();
        Assert.False(again.Get("sidebar", true).Value);
        Assert.Equal(int.MinValue, again.Get("count", 1).Value);
        Assert.Equal(long.MaxValue, again.Get("bytes", 1L).Value);
        Assert.Equal(14.5, again.Get("size", 13.0).Value);
        Assert.Equal("\u8bfb\u8005 \"A\" & B", again.Get("name", "").Value);
        Assert.Equal(Look.Dark, again.Get("look", Look.System).Value);
        Assert.Equal(when, again.Get("seen", default(DateTimeOffset)).Value);
        Assert.Equal(new Place(3, 4), GetPlace(again).Value);
        // Text is written as it reads, for the person who opens the file.
        Assert.Contains("\u8bfb\u8005", System.IO.File.ReadAllText(File));
        Assert.Empty(_failures);
    }

    [Fact]
    public void Only_what_was_set_is_written_and_what_the_app_never_asked_for_stays()
    {
        Write("""{ "newer": { "a": [1, 2] }, "count": 5, }""");
        using (var store = Open())
        {
            _ = store.Get("sidebar", true);
            Assert.Equal(5, store.Get("count", 1).Value);
            Assert.False(store.IsSet("sidebar"));
            Assert.True(store.IsSet("count"));
            Assert.True(store.IsSet("newer"));
            Assert.False(store.IsPending);
            store.Get("size", 13.0).Value = 12;
            Assert.True(store.IsPending);
        }
        using var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(File));
        Assert.Equal(["newer", "count", "size"], document.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(2, document.RootElement.GetProperty("newer").GetProperty("a").GetArrayLength());
    }

    [Theory]
    [InlineData("\"five\"")]
    [InlineData("null")]
    [InlineData("5.5")]
    [InlineData("99999999999")]
    [InlineData("{}")]
    public void A_value_of_another_type_reads_as_the_fallback_and_stays_until_it_is_set(string json)
    {
        Write($$"""{ "count": {{json}} }""");
        using (var store = Open())
        {
            var count = store.Get("count", 1);
            Assert.Equal(1, count.Value);
            Assert.False(store.IsSet("count"));
            store.Get("other", 0).Value = 1;
        }
        using (var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(File))) Assert.Equal(json, document.RootElement.GetProperty("count").GetRawText());
        using (var store = Open()) store.Get("count", 1).Value = 2;
        using var again = Open();
        Assert.Equal(2, again.Get("count", 1).Value);
    }

    [Fact]
    public void An_enums_number_or_unknown_name_and_a_custom_value_missing_a_part_read_as_the_fallback()
    {
        Write("""{ "look": "7", "place": { "x": 1 } }""");
        using var store = Open();
        Assert.Equal(Look.Light, store.Get("look", Look.Light).Value);
        Assert.Equal(new Place(1, 2), GetPlace(store).Value);
    }

    [Fact]
    public void A_change_reaches_the_file_after_the_delay_wherever_its_signal_was_asked_for()
    {
        using var store = Open();
        Signal<int> count = null!;
        var component = new Owner();
        component.Run(() => count = store.Get("count", 1));
        // Gone with the component that asked first, the store would stop following it.
        component.Dispose();
        Assert.Same(count, store.Get("count", 1));

        count.Value = 7;
        Assert.False(System.IO.File.Exists(File));
        _clock.Advance(KeyValueStore.DefaultDelay);
        _dispatcher.RunPending();
        store.Flush();
        Assert.Contains("\"count\": 7", System.IO.File.ReadAllText(File));
        Assert.False(store.IsPending);
    }

    [Fact]
    public void Reset_puts_the_fallback_back_and_takes_the_name_out_of_the_file()
    {
        Write("""{ "count": 5, "newer": 1 }""");
        using (var store = Open())
        {
            var count = store.Get("count", 1);
            store.Reset("count");
            Assert.Equal(1, count.Value);
            Assert.False(store.IsSet("count"));
            store.Reset("newer");
            store.Reset("never");
        }
        Assert.Equal("{}", System.IO.File.ReadAllText(File).Trim());
    }

    [Fact]
    public void One_name_has_one_type()
    {
        using var store = Open();
        _ = store.Get("count", 1);
        Assert.Throws<InvalidOperationException>(() => store.Get("count", "1"));
        Assert.Throws<ArgumentException>(() => store.Get("", 1));
    }

    [Theory]
    [InlineData("{ \"count\": ")]
    [InlineData("[1]")]
    [InlineData("")]
    public void A_file_that_isnt_a_json_object_is_set_aside_and_the_store_starts_empty(string content)
    {
        Write(content);
        using (var store = Open())
        {
            Assert.NotNull(store.SetAside);
            Assert.Equal(content, System.IO.File.ReadAllText(store.SetAside));
            Assert.Equal(1, store.Get("count", 1).Value);
            store.Get("count", 1).Value = 2;
        }
        using var again = Open();
        Assert.Null(again.SetAside);
        Assert.Equal(2, again.Get("count", 1).Value);
    }

    [Fact]
    public void A_write_that_fails_is_told_and_the_change_is_written_later()
    {
        // The folder's name is taken by a file.
        System.IO.File.WriteAllText(_folder, "");
        try
        {
            using var store = Open();
            store.Get("count", 1).Value = 2;
            store.Flush();
            Assert.Single(_failures);
            Assert.True(store.IsPending);
            System.IO.File.Delete(_folder);
            store.Flush();
            Assert.False(store.IsPending);
            Assert.True(System.IO.File.Exists(File));
        }
        finally
        {
            if (System.IO.File.Exists(_folder)) System.IO.File.Delete(_folder);
        }
    }
}
