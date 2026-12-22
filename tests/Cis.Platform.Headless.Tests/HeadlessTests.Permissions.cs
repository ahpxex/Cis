namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public async Task The_camera_is_asked_for_once_in_a_prompt_the_request_waits_on_and_only_when_the_app_says_why()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions
        {
            UsageDescriptions = [PermissionKind.Camera],
            PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.Microphone] = PermissionStatus.Restricted },
        });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var permissions = platform.Permissions!;
        Assert.Equal(PermissionStatus.NotDetermined, permissions.Status(PermissionKind.Camera));
        Assert.Equal(PermissionStatus.Restricted, permissions.Status(PermissionKind.Microphone));

        var asked = permissions.RequestAsync(PermissionKind.Camera);
        Assert.Same(asked, permissions.RequestAsync(PermissionKind.Camera));
        Assert.Equal([PermissionKind.Camera], permissions.Asking);
        Assert.False(asked.IsCompleted);
        permissions.Answer(PermissionKind.Camera, allow: false);
        Assert.False(asked.IsCompleted);
        platform.RunPending();
        Assert.Equal(PermissionStatus.Denied, await asked);
        Assert.Empty(permissions.Asking);

        // Said once: asked again, it answers at once, without a prompt.
        var again = permissions.RequestAsync(PermissionKind.Camera);
        Assert.Equal(PermissionStatus.Denied, await again);
        Assert.Equal([PermissionKind.Camera], permissions.Prompts);
        Assert.Throws<InvalidOperationException>(() => permissions.Answer(PermissionKind.Camera, allow: true));

        // The user allows it in the settings the app opened.
        permissions.OpenSettings(PermissionKind.Camera);
        Assert.Equal([PermissionKind.Camera], permissions.SettingsOpened);
        permissions.SetStatus(PermissionKind.Camera, PermissionStatus.Granted);
        Assert.Equal(PermissionStatus.Granted, permissions.Status(PermissionKind.Camera));

        // The microphone isn't declared: refused before the system is asked.
        Assert.Throws<InvalidOperationException>(() => { _ = permissions.RequestAsync(PermissionKind.Microphone); });
    }

    [Fact]
    public async Task Screen_recording_and_accessibility_are_granted_in_the_settings_the_prompt_leads_to()
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var permissions = platform.Permissions!;
        var asked = permissions.RequestAsync(PermissionKind.ScreenRecording);
        Assert.Equal(PermissionStatus.NotDetermined, await asked);
        Assert.Equal(PermissionStatus.NotDetermined, await permissions.RequestAsync(PermissionKind.Accessibility));
        Assert.Equal([PermissionKind.ScreenRecording, PermissionKind.Accessibility], permissions.Prompts);
        Assert.Empty(permissions.Asking);
        permissions.SetStatus(PermissionKind.Accessibility, PermissionStatus.Granted);
        Assert.Equal(PermissionStatus.Granted, await permissions.RequestAsync(PermissionKind.Accessibility));
        Assert.Null(((IPlatform)new HeadlessPlatform(new HeadlessOptions { HasPermissions = false })).Permissions);
    }

    [Fact]
    public async Task The_user_is_asked_to_authenticate_with_a_reason_and_the_answer_comes_in_posted_work()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { Biometry = Biometry.TouchId });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var authentication = platform.UserAuthentication!;
        Assert.Equal(Biometry.TouchId, authentication.Biometry);
        Assert.True(authentication.CanAuthenticate);

        var first = authentication.AuthenticateAsync("reset your settings");
        Assert.Equal(("reset your settings", false), authentication.Asking);
        // Asked again while the prompt is up: the earlier one is cancelled.
        var second = authentication.AuthenticateAsync("unlock your journal", biometricsOnly: true);
        Assert.Equal(("unlock your journal", true), authentication.Asking);
        authentication.Answer(AuthenticationResult.Succeeded);
        Assert.Null(authentication.Asking);
        platform.RunPending();
        Assert.Equal(AuthenticationResult.Cancelled, await first);
        Assert.Equal(AuthenticationResult.Succeeded, await second);
        Assert.Equal(2, authentication.Requests);
        Assert.Throws<InvalidOperationException>(() => authentication.Answer(AuthenticationResult.Failed));
        Assert.Throws<ArgumentException>(() => { _ = authentication.AuthenticateAsync(""); });

        // A password only: biometry alone can't be asked; nothing set: nothing can.
        var password = new HeadlessPlatform();
        password.Launch(new RecordingApplication { ViewCount = 0 });
        Assert.Equal(Biometry.None, password.UserAuthentication!.Biometry);
        Assert.Equal(AuthenticationResult.Unavailable, await password.UserAuthentication.AuthenticateAsync("unlock", biometricsOnly: true));
        var nothing = new HeadlessPlatform(new HeadlessOptions { HasDevicePassword = false });
        nothing.Launch(new RecordingApplication { ViewCount = 0 });
        Assert.False(nothing.UserAuthentication!.CanAuthenticate);
        Assert.Equal(AuthenticationResult.Unavailable, await nothing.UserAuthentication.AuthenticateAsync("unlock"));
        Assert.Null(nothing.UserAuthentication.Asking);
    }

    [Fact]
    public void The_device_changing_tells_the_app_once_what_it_can_ask_with_changed()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { HasDevicePassword = false });
        var authentication = platform.UserAuthentication!;
        // Before the launch only the state changes.
        authentication.SetDevice(hasDevicePassword: true, Biometry.None);
        Assert.True(authentication.CanAuthenticate);
        var app = new RecordingApplication { ViewCount = 0 };
        platform.Launch(app);

        // Touch ID set up.
        authentication.SetDevice(hasDevicePassword: true, Biometry.TouchId);
        Assert.Equal(Biometry.TouchId, authentication.Biometry);
        // The same again, and a password removed while a finger is still enrolled (it can still ask), change nothing told.
        authentication.SetDevice(hasDevicePassword: true, Biometry.TouchId);
        authentication.SetDevice(hasDevicePassword: false, Biometry.TouchId);
        Assert.True(authentication.CanAuthenticate);
        // Both removed.
        authentication.SetDevice(hasDevicePassword: false, Biometry.None);
        Assert.False(authentication.CanAuthenticate);
        Assert.Equal(Biometry.None, authentication.Biometry);
        Assert.Equal(["launched", "system UserAuthenticationChanged", "system UserAuthenticationChanged"], app.Calls);
        Assert.Equal([SystemEvent.UserAuthenticationChanged, SystemEvent.UserAuthenticationChanged], platform.SystemEvents);
    }
}
