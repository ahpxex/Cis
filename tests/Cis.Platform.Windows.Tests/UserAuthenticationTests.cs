using System.Diagnostics;
using System.Globalization;
using Cis.Interop.Windows;
using Cis.Threading;
using Reading = Cis.Platform.Windows.WinUserAuthentication.Reading;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Windows Hello as the platform reads it: the enrolled factors make the biometry, the verifier's answers make the
/// results, the prompt's message names the app, and the availability check answers on this machine (without asking
/// anything: the prompt itself waits for a person, and for Windows Hello set up). What the properties say is read off
/// the UI thread, here by a stand-in the test answers, on a dispatcher of the test's thread: nothing is known (and the
/// user can't be asked) until the read answers, each read that changes what is known is told, asking waits for a read,
/// and a read under way is followed by another.
/// </summary>
public sealed class UserAuthenticationTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10 * (double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), CultureInfo.InvariantCulture, out var scale) && scale > 0 ? scale : 1));

    /// <summary>How long the real read may take: Windows Hello's service starts on demand, slowly on a cold machine.</summary>
    private static readonly TimeSpan s_helloPatience = s_timeout * 6;

    /// <summary>The test's thread as the UI thread: a dispatcher whose work runs as <see cref="Until"/> waits.</summary>
    private sealed class UiThread : IDisposable
    {
        private readonly SynchronizationContext? _previous = SynchronizationContext.Current;

        public UiThread()
        {
            Dispatcher = new Dispatcher(() => { });
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
        }

        public Dispatcher Dispatcher { get; }

        /// <summary>Runs the posted work until <paramref name="condition"/> holds.</summary>
        public void Until(Func<bool> condition, string what)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                _ = Dispatcher.RunPending();
                if (condition()) return;
                if (clock.Elapsed > s_timeout) Assert.Fail($"Waited {s_timeout.TotalSeconds:0} seconds for {what}.");
                Thread.Sleep(1);
            }
        }

        public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
    }

    /// <summary>Reads the test answers, in the order they were asked for, and how many times a change was told.</summary>
    private sealed class StandIn
    {
        public List<TaskCompletionSource<Reading>> Asked { get; } = [];

        public int Told { get; private set; }

        public void Changed() => Told++;

        public Task<Reading> Read()
        {
            var read = new TaskCompletionSource<Reading>(TaskCreationOptions.RunContinuationsAsynchronously);
            Asked.Add(read);
            return read.Task;
        }
    }

    /// <summary>The result of <paramref name="task"/>, which has to have completed already.</summary>
    private static T Answered<T>(Task<T> task)
    {
        Assert.True(task.IsCompletedSuccessfully, $"The task {task.Status}.");
        return task.GetAwaiter().GetResult();
    }

    [Fact]
    public void Nothing_is_known_until_the_first_read_answers_and_what_it_found_is_told()
    {
        using var ui = new UiThread();
        var reads = new StandIn();
        var authentication = WinUserAuthentication.Start(ui.Dispatcher, () => null, reads.Changed, reads.Read);
        Assert.Single(reads.Asked);
        Assert.False(authentication.Started.IsCompleted);
        Assert.False(authentication.CanAuthenticate);
        Assert.Equal(Biometry.None, authentication.Biometry);
        Assert.Equal(0, reads.Told);

        reads.Asked[0].SetResult(new Reading(UserConsent.Available, UserConsent.WINBIO_TYPE_FINGERPRINT));
        ui.Until(() => authentication.Started.IsCompleted, "the first read");
        Assert.True(authentication.CanAuthenticate);
        Assert.Equal(Biometry.WindowsHelloFingerprint, authentication.Biometry);
        Assert.Equal(1, authentication.Reads);
        Assert.Equal(1, reads.Told);

        // Read again, the same: nothing to tell.
        var again = authentication.Refresh();
        reads.Asked[1].SetResult(new Reading(UserConsent.Available, UserConsent.WINBIO_TYPE_FINGERPRINT));
        ui.Until(() => again.IsCompleted, "the second read");
        Assert.Equal(1, reads.Told);
    }

    [Fact]
    public void Where_windows_hello_isnt_set_up_the_first_read_changes_nothing_and_tells_nothing()
    {
        using var ui = new UiThread();
        var reads = new StandIn();
        var authentication = WinUserAuthentication.Start(ui.Dispatcher, () => null, reads.Changed, reads.Read);
        reads.Asked[0].SetResult(new Reading(UserConsent.NotConfiguredForUser, 0));
        ui.Until(() => authentication.Started.IsCompleted, "the first read");
        Assert.False(authentication.CanAuthenticate);
        Assert.Equal(0, reads.Told);
    }

    [Fact]
    public void A_read_under_way_is_followed_by_another_and_the_last_one_counts()
    {
        using var ui = new UiThread();
        var reads = new StandIn();
        var authentication = WinUserAuthentication.Start(ui.Dispatcher, () => null, reads.Changed, reads.Read);
        reads.Asked[0].SetResult(new Reading(UserConsent.Available, UserConsent.WINBIO_TYPE_FACIAL_FEATURES));
        ui.Until(() => authentication.Started.IsCompleted, "the first read");
        Assert.Equal(Biometry.WindowsHelloFace, authentication.Biometry);

        // Windows Hello turned off in Settings while the app was in the background: it becomes active twice in a row.
        var refreshed = authentication.Refresh();
        var again = authentication.Refresh();
        Assert.Same(refreshed, again);
        Assert.Equal(2, reads.Asked.Count);
        reads.Asked[1].SetResult(new Reading(UserConsent.Available, UserConsent.WINBIO_TYPE_FACIAL_FEATURES));
        ui.Until(() => reads.Asked.Count == 3, "the read asked for while one was under way");
        Assert.False(refreshed.IsCompleted);
        reads.Asked[2].SetResult(new Reading(UserConsent.NotConfiguredForUser, 0));
        ui.Until(() => refreshed.IsCompleted, "the reads");
        Assert.False(authentication.CanAuthenticate);
        Assert.Equal(Biometry.None, authentication.Biometry);
        Assert.Equal(3, authentication.Reads);
        // Told as the first read found the face, and as the last found it gone; the second changed nothing.
        Assert.Equal(2, reads.Told);
    }

    [Fact]
    public void Where_windows_hello_says_nothing_the_user_cant_be_asked_and_the_biometry_needs_it_to_ask()
    {
        using var ui = new UiThread();
        var reads = new StandIn();
        var authentication = WinUserAuthentication.Start(ui.Dispatcher, () => null, reads.Changed, reads.Read);
        reads.Asked[0].SetResult(new Reading(null, 0));
        ui.Until(() => authentication.Started.IsCompleted, "the first read");
        Assert.False(authentication.CanAuthenticate);

        // Fingers enrolled with the biometric service, but no PIN: Windows Hello can't ask, and offers no biometry.
        var second = authentication.Refresh();
        reads.Asked[1].SetResult(new Reading(UserConsent.NotConfiguredForUser, UserConsent.WINBIO_TYPE_FINGERPRINT));
        ui.Until(() => second.IsCompleted, "the second read");
        Assert.False(authentication.CanAuthenticate);
        Assert.Equal(Biometry.None, authentication.Biometry);
    }

    [Fact]
    public void Asking_reads_again_first_and_asks_only_where_windows_hello_can_and_a_window_is_shown()
    {
        using var ui = new UiThread();
        var reads = new StandIn();
        var owners = 0;
        var authentication = WinUserAuthentication.Start(ui.Dispatcher, () =>
        {
            owners++;
            return null;
        }, reads.Changed, reads.Read);

        // Biometry only: unavailable at once, nothing read.
        var biometryOnly = authentication.AuthenticateAsync("unlock your journal", biometricsOnly: true);
        Assert.Equal(AuthenticationResult.Unavailable, Answered(biometryOnly));
        Assert.Single(reads.Asked);

        // Asked before the first read answered: it waits for it, then for the read after it.
        var asked = authentication.AuthenticateAsync("unlock your journal");
        Assert.False(asked.IsCompleted);
        reads.Asked[0].SetResult(new Reading(UserConsent.Available, 0));
        ui.Until(() => reads.Asked.Count == 2, "the read asking makes");
        Assert.False(asked.IsCompleted);
        reads.Asked[1].SetResult(new Reading(UserConsent.NotConfiguredForUser, 0));
        ui.Until(() => asked.IsCompleted, "the answer");
        Assert.Equal(AuthenticationResult.Unavailable, Answered(asked));
        Assert.Equal(0, owners);

        // Windows Hello can ask, but the app shows no window for its prompt to sit over.
        var windowless = authentication.AuthenticateAsync("unlock your journal");
        reads.Asked[2].SetResult(new Reading(UserConsent.Available, 0));
        ui.Until(() => windowless.IsCompleted, "the answer");
        Assert.Equal(AuthenticationResult.Unavailable, Answered(windowless));
        Assert.Equal(1, owners);
        Assert.Throws<ArgumentException>(() => { _ = authentication.AuthenticateAsync(""); });
    }

    [Fact]
    public void Asking_waits_for_its_read_only_so_long_and_what_the_read_finds_later_still_counts()
    {
        using var ui = new UiThread();
        var reads = new StandIn();
        var window = (nint)1;
        var authentication = WinUserAuthentication.Start(ui.Dispatcher, () => window, reads.Changed, reads.Read, askPatience: TimeSpan.FromMilliseconds(50));
        reads.Asked[0].SetResult(new Reading(UserConsent.NotConfiguredForUser, 0));
        ui.Until(() => authentication.Started.IsCompleted, "the first read");

        // Windows Hello doesn't answer the read asking makes in time: the user can't be asked, and no prompt shows.
        var asked = authentication.AuthenticateAsync("unlock your journal");
        ui.Until(() => asked.IsCompleted, "the answer");
        Assert.Equal(AuthenticationResult.Unavailable, Answered(asked));
        Assert.Equal(2, reads.Asked.Count);

        // Its answer, when it comes, is what the properties say and is told.
        reads.Asked[1].SetResult(new Reading(UserConsent.Available, UserConsent.WINBIO_TYPE_FINGERPRINT));
        ui.Until(() => authentication.CanAuthenticate, "the late answer");
        Assert.Equal(Biometry.WindowsHelloFingerprint, authentication.Biometry);
        Assert.Equal(1, reads.Told);
    }

    [Fact]
    public void Once_the_run_ended_nothing_is_read_and_the_user_cant_be_asked()
    {
        using var ui = new UiThread();
        var reads = new StandIn();
        var authentication = WinUserAuthentication.Start(ui.Dispatcher, () => null, reads.Changed, reads.Read);
        reads.Asked[0].SetResult(new Reading(UserConsent.Available, UserConsent.WINBIO_TYPE_FINGERPRINT));
        ui.Until(() => authentication.Started.IsCompleted, "the first read");
        _ = authentication.Refresh();
        authentication.Dispose();
        Assert.False(authentication.CanAuthenticate);
        Assert.Equal(Biometry.None, authentication.Biometry);
        // The read under way answers after the end: it changes nothing, and none follows.
        reads.Asked[1].SetResult(new Reading(UserConsent.Available, UserConsent.WINBIO_TYPE_FINGERPRINT));
        _ = ui.Dispatcher.RunPending();
        Assert.Equal(1, reads.Told);
        Assert.True(authentication.Refresh().IsCompleted);
        Assert.Equal(2, reads.Asked.Count);
        Assert.False(authentication.CanAuthenticate);
        Assert.True(authentication.AuthenticateAsync("unlock your journal").IsCompletedSuccessfully);
    }

    [Fact]
    public void A_face_comes_before_a_fingerprint()
    {
        Assert.Equal(Biometry.None, WinUserAuthentication.BiometryOf(0));
        Assert.Equal(Biometry.WindowsHelloFingerprint, WinUserAuthentication.BiometryOf(UserConsent.WINBIO_TYPE_FINGERPRINT));
        Assert.Equal(Biometry.WindowsHelloFace, WinUserAuthentication.BiometryOf(UserConsent.WINBIO_TYPE_FACIAL_FEATURES));
        Assert.Equal(Biometry.WindowsHelloFace, WinUserAuthentication.BiometryOf(UserConsent.WINBIO_TYPE_FACIAL_FEATURES | UserConsent.WINBIO_TYPE_FINGERPRINT));
        Assert.Equal(Biometry.None, WinUserAuthentication.BiometryOf(0x10)); // A voice: not one Windows Hello signs in with.
    }

    [Fact]
    public void The_verifiers_answers_are_the_results()
    {
        Assert.Equal(AuthenticationResult.Succeeded, WinUserAuthentication.ResultOf(UserConsent.Verified));
        Assert.Equal(AuthenticationResult.Cancelled, WinUserAuthentication.ResultOf(UserConsent.Canceled));
        Assert.Equal(AuthenticationResult.Failed, WinUserAuthentication.ResultOf(UserConsent.RetriesExhausted));
        foreach (var unavailable in new[] { UserConsent.DeviceNotPresent, UserConsent.NotConfiguredForUser, UserConsent.DisabledByPolicy, UserConsent.DeviceBusy })
            Assert.Equal(AuthenticationResult.Unavailable, WinUserAuthentication.ResultOf(unavailable));
    }

    [Fact]
    public void The_prompt_says_the_reason_in_a_sentence_naming_the_app()
    {
        Assert.Equal("Cis Todo wants to reset all settings.", WinUserAuthentication.MessageOf("Cis Todo", "reset all settings"));
        Assert.Equal("Cis Todo wants to reset all settings.", WinUserAuthentication.MessageOf("Cis Todo", " reset all settings. "));
    }

    [Fact]
    public async Task Windows_hello_says_whether_it_can_ask_and_the_biometry_follows()
    {
        // The read waits for Windows Hello's service however long it takes to start: seconds on a cold CI machine.
        var reading = await WinUserAuthentication.ReadAsync().WaitAsync(s_helloPatience, TestContext.Current.CancellationToken);
        Assert.NotNull(reading.Availability);
        Assert.InRange(reading.Availability.Value, UserConsent.Available, UserConsent.DeviceBusy);
        // The factors are read only where Windows Hello can ask, which is all the biometry is offered for.
        if (reading.Availability != UserConsent.Available) Assert.Equal(0u, reading.Factors);
        // The biometry the service reports for the user, read on its own.
        _ = WinUserAuthentication.ReadBiometry();
    }
}
