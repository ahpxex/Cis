using System.Text;
using Cis.Reactive;
using Cis.Storage;
using Cis.Testing;
using Cis.Threading;

namespace Cis.Core.Tests;

/// <summary>
/// What apps build their state and services on: acting once a value settles (<see cref="Debounce{T}"/>), following a
/// value (<see cref="Reactive.Reactive.Follow"/>), keeping a file in step (<see cref="AutoSave"/>, <see cref="AtomicFile"/>),
/// and bringing work done elsewhere back to the UI thread (<see cref="Dispatcher.Complete{TResult}(Task{TResult})"/>,
/// <see cref="Dispatcher.Observe{T}(T)"/>).
/// </summary>
public sealed class AppStateHelperTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cis-state-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // ---- Debounce ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_debounce_acts_once_the_value_has_stayed_the_same_for_the_delay_and_not_on_where_it_started()
    {
        var clock = new ManualClock();
        var dispatcher = new Dispatcher(() => { }, clock);
        var query = new Signal<string>("");
        var acted = new List<(TimeSpan, string)>();
        using var debounce = new Debounce<string>(dispatcher, TimeSpan.FromMilliseconds(300), () => query.Value.Trim(),
            q => acted.Add((clock.Now, q)));
        Assert.False(debounce.IsPending);

        void Wait(int ms)
        {
            clock.Advance(TimeSpan.FromMilliseconds(ms));
            dispatcher.RunPending();
        }
        query.Value = "w";
        Wait(200);
        query.Value = "wh";
        Wait(200);
        query.Value = "wha";
        // Each change puts it off: three hundred milliseconds after the last.
        Wait(299);
        Assert.Empty(acted);
        Wait(1);
        Assert.Equal([(TimeSpan.FromMilliseconds(700), "wha")], acted);

        // Typed and typed back: no change from what it acted on.
        query.Value = "what";
        query.Value = " wha ";
        Assert.False(debounce.IsPending);
        Wait(1000);
        Assert.Single(acted);

        // Flushed: acted on now.
        query.Value = "whale";
        debounce.Flush();
        Assert.Equal("whale", acted[^1].Item2);
        Assert.False(debounce.IsPending);
    }

    [Fact]
    public void A_debounce_acts_as_an_event_handler_and_stops_with_its_owner()
    {
        var clock = new ManualClock();
        var dispatcher = new Dispatcher(() => { }, clock);
        var value = new Signal<int>(0);
        var other = new Signal<int>(0);
        var owner = new Owner();
        var acted = 0;
        _ = owner.Run(() => new Debounce<int>(dispatcher, TimeSpan.Zero, () => value.Value, _ =>
        {
            acted++;
            // Read in the act: subscribes nothing.
            _ = other.Value;
        }));
        value.Value = 1;
        clock.Advance(TimeSpan.Zero);
        dispatcher.RunPending();
        Assert.Equal(1, acted);
        Assert.Equal(0, other.ObserverCount);
        owner.Dispose();
        Assert.Equal(0, value.ObserverCount);
        value.Value = 2;
        clock.Advance(TimeSpan.FromSeconds(1));
        dispatcher.RunPending();
        Assert.Equal(1, acted);
    }

    [Fact]
    public void A_debounce_following_a_change_every_frame_allocates_nothing()
    {
        var clock = new ManualClock();
        var dispatcher = new Dispatcher(() => { }, clock);
        var offset = new Signal<int>(0);
        var saved = 0;
        using var debounce = new Debounce<int>(dispatcher, TimeSpan.FromSeconds(1), () => offset.Value, o => saved = o);
        void Turn()
        {
            for (var i = 0; i < 30; i++)
            {
                offset.Value++;
                clock.Advance(TimeSpan.FromMilliseconds(16));
                dispatcher.RunPending();
            }
            clock.Advance(TimeSpan.FromSeconds(1));
            dispatcher.RunPending();
        }
        Turn();
        Assert.Equal(offset.Peek(), saved);
        Assert.Equal(0, Allocations.Measure(Turn));
    }

    // ---- Follow -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Following_a_value_acts_on_each_change_detached_and_skips_the_first_if_asked()
    {
        var settings = new Signal<int>(1);
        var unrelated = new Signal<int>(0);
        var all = new List<int>();
        var moves = new List<int>();
        using var everything = Reactive.Reactive.Follow(() => settings.Value, v =>
        {
            all.Add(v);
            _ = unrelated.Value;
        });
        using var changes = Reactive.Reactive.Follow(() => settings.Value % 10, moves.Add, initially: false);
        settings.Value = 2;
        settings.Value = 12; // the same last digit: no change for the second
        Assert.Equal([1, 2, 12], all);
        Assert.Equal([2], moves);
        Assert.Equal(0, unrelated.ObserverCount);
    }

    // ---- AutoSave -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Auto_saving_serializes_only_when_a_write_is_due_and_writes_off_the_ui_thread()
    {
        var clock = new ManualClock();
        var dispatcher = new Dispatcher(() => { }, clock);
        var title = new Signal<string>("milk");
        var path = Path.Combine(_folder, "nested", "state.txt");
        var serialized = 0;
        using var save = new AutoSave(dispatcher, path, () =>
        {
            serialized++;
            return Encoding.UTF8.GetBytes(title.Value);
        }, TimeSpan.FromMilliseconds(500), e => throw new InvalidOperationException("No failure expected.", e));
        // The state it starts with isn't written back.
        Assert.False(save.IsPending);
        Assert.Equal(1, serialized);

        // Typing: each key notes a write is due, and serializes nothing.
        foreach (var t in new[] { "milk.", "milk..", "milk...", "oat milk" })
        {
            title.Value = t;
            clock.Advance(TimeSpan.FromMilliseconds(100));
            dispatcher.RunPending();
        }
        Assert.Equal(1, serialized);
        Assert.True(save.IsPending);
        Assert.False(File.Exists(path));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        dispatcher.RunPending();
        // Half a second after the first change, with everything changed by then.
        Assert.Equal(2, serialized);
        Wait(dispatcher, () => !save.IsPending);
        Assert.Equal("oat milk", File.ReadAllText(path));
        Assert.False(File.Exists(Path.Combine(_folder, "nested", $".state.txt.{Environment.ProcessId}.tmp")));

        // Flushed: written now, waited for.
        title.Value = "oat milk (2)";
        save.Flush();
        Assert.False(save.IsPending);
        Assert.Equal("oat milk (2)", File.ReadAllText(path));
    }

    [Fact]
    public void A_failed_save_is_told_on_the_ui_thread_and_written_with_the_flush()
    {
        var clock = new ManualClock();
        var dispatcher = new Dispatcher(() => { }, clock);
        var value = new Signal<int>(0);
        Directory.CreateDirectory(_folder);
        // A file where the folder should be: the write can't make it.
        var blocker = Path.Combine(_folder, "blocked");
        File.WriteAllText(blocker, "");
        var path = Path.Combine(blocker, "state.txt");
        var failures = new List<int>();
        var save = new AutoSave(dispatcher, path, () => Encoding.UTF8.GetBytes($"{value.Value}"), TimeSpan.Zero,
            _ => failures.Add(Environment.CurrentManagedThreadId));
        value.Value = 1;
        clock.Advance(TimeSpan.Zero);
        dispatcher.RunPending();
        Wait(dispatcher, () => failures.Count > 0);
        Assert.Equal([Environment.CurrentManagedThreadId], failures);
        Assert.True(save.IsPending);

        // The folder is there now: the flush writes what failed.
        File.Delete(blocker);
        save.Dispose();
        Assert.Equal("1", File.ReadAllText(path));
        Assert.Single(failures);
        // Gone, it no longer follows the state.
        File.Delete(path);
        value.Value = 2;
        clock.Advance(TimeSpan.FromSeconds(1));
        dispatcher.RunPending();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void An_atomic_write_replaces_the_whole_file_and_setting_aside_keeps_the_unreadable_one()
    {
        var path = Path.Combine(_folder, "file.json");
        AtomicFile.Write(path, "first, and long"u8);
        AtomicFile.Write(path, "second"u8);
        Assert.Equal("second", File.ReadAllText(path));
        var aside = AtomicFile.SetAside(path);
        Assert.False(File.Exists(path));
        Assert.Equal("second", File.ReadAllText(aside));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_file_the_user_chose_is_written_over_itself_where_its_folder_takes_no_new_file()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The folder is closed with Unix permissions.");
            return;
        }
        var path = Path.Combine(_folder, "Reminders.json");
        // The chosen file's folder isn't made.
        Assert.Throws<DirectoryNotFoundException>(() => AtomicFile.WriteChosen(path, "lost"u8));
        Directory.CreateDirectory(_folder);
        AtomicFile.WriteChosen(path, "first, and long"u8);
        Assert.Equal("first, and long", File.ReadAllText(path));
        var open = File.GetUnixFileMode(_folder);
        File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            // The all-or-nothing write needs a file beside it, which the folder refuses.
            Assert.Throws<UnauthorizedAccessException>(() => AtomicFile.Write(path, "refused"u8));
            Assert.Equal("first, and long", File.ReadAllText(path));
            AtomicFile.WriteChosen(path, "second"u8);
            Assert.Equal("second", File.ReadAllText(path));
            Assert.Equal([path], Directory.GetFiles(_folder));
        }
        finally
        {
            File.SetUnixFileMode(_folder, open);
        }
    }

    // ---- Work done elsewhere ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Work_done_elsewhere_completes_on_the_dispatcher_thread_with_its_result_applied_there()
    {
        var dispatcher = new Dispatcher(() => { });
        var ui = Environment.CurrentManagedThreadId;
        int? appliedOn = null;
        var done = dispatcher.Complete(Task.Run(() => 21, TestContext.Current.CancellationToken), n =>
        {
            appliedOn = Environment.CurrentManagedThreadId;
            return n * 2;
        });
        Wait(dispatcher, () => done.IsCompleted);
        Assert.Equal(42, await done);
        Assert.Equal(ui, appliedOn);

        var failed = dispatcher.Complete(Task.Run(() => throw new IOException("gone"), TestContext.Current.CancellationToken));
        Wait(dispatcher, () => failed.IsCompleted);
        Assert.IsType<IOException>(failed.Exception!.InnerException);
    }

    [Fact]
    public void A_task_nobody_waits_on_fails_on_the_dispatcher_unless_it_was_cancelled()
    {
        var dispatcher = new Dispatcher(() => { });
        var thrown = new List<Exception>();
        dispatcher.UnhandledException += (_, e) =>
        {
            thrown.Add(e.Exception);
            e.Handled = true;
        };
        _ = dispatcher.Observe(Task.Run(() => throw new InvalidOperationException("bug"), TestContext.Current.CancellationToken));
        _ = dispatcher.Observe(Task.FromCanceled(new CancellationToken(canceled: true)));
        _ = dispatcher.Observe(Task.CompletedTask);
        Wait(dispatcher, () => thrown.Count > 0);
        Thread.Sleep(50);
        dispatcher.RunPending();
        Assert.IsType<InvalidOperationException>(Assert.Single(thrown));
    }

    /// <summary>Runs the dispatcher's posted work until <paramref name="condition"/> holds, as its loop would.</summary>
    private static void Wait(Dispatcher dispatcher, Func<bool> condition)
    {
        var scale = double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), out var s) ? s : 1;
        var limit = DateTime.UtcNow + (TimeSpan.FromSeconds(10) * scale);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, "Timed out waiting.");
            if (dispatcher.RunPending() == 0) Thread.Sleep(1);
        }
    }
}
