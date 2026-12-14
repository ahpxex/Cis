namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The privacy permissions and asking the user to authenticate, read from the system without asking anything: no
/// prompt shows, and nothing is added to the user's privacy settings. What the system's codes mean is checked against
/// the SDK's values.
/// </summary>
public sealed class PermissionTests
{
    [Theory]
    [InlineData(0, PermissionStatus.NotDetermined)]
    [InlineData(1, PermissionStatus.Restricted)]
    [InlineData(2, PermissionStatus.Denied)]
    [InlineData(3, PermissionStatus.Granted)]
    public void A_capture_devices_authorization_status_reads_as_the_permissions(int status, PermissionStatus expected) =>
        Assert.Equal(expected, MacPermissions.StatusOf(status));

    [Fact]
    public void Each_permission_is_read_from_the_system_without_asking()
    {
        foreach (var permission in Enum.GetValues<PermissionKind>())
            Assert.True(Enum.IsDefined(MacPermissions.Read(permission)), $"{permission} read as {MacPermissions.Read(permission)}.");
        // Screen recording and accessibility read only granted or not.
        Assert.NotEqual(PermissionStatus.Denied, MacPermissions.Read(PermissionKind.ScreenRecording));
        Assert.NotEqual(PermissionStatus.Denied, MacPermissions.Read(PermissionKind.Accessibility));
    }

    [Fact]
    public void Asking_for_the_camera_or_microphone_without_saying_why_is_refused_before_the_system_is_asked()
    {
        // The test host is no bundle with the usage descriptions: asking would make the system end it.
        var camera = Assert.Throws<InvalidOperationException>(() => MacPermissions.CheckDeclared(PermissionKind.Camera));
        Assert.Contains("NSCameraUsageDescription", camera.Message, StringComparison.Ordinal);
        var microphone = Assert.Throws<InvalidOperationException>(() => MacPermissions.CheckDeclared(PermissionKind.Microphone));
        Assert.Contains("NSMicrophoneUsageDescription", microphone.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1, AuthenticationResult.Failed)]
    [InlineData(-2, AuthenticationResult.Cancelled)]
    [InlineData(-3, AuthenticationResult.Cancelled)]
    [InlineData(-4, AuthenticationResult.Cancelled)]
    [InlineData(-9, AuthenticationResult.Cancelled)]
    [InlineData(-5, AuthenticationResult.Unavailable)]
    [InlineData(-6, AuthenticationResult.Unavailable)]
    [InlineData(-7, AuthenticationResult.Unavailable)]
    [InlineData(-8, AuthenticationResult.Unavailable)]
    [InlineData(-1004, AuthenticationResult.Unavailable)]
    [InlineData(-10, AuthenticationResult.Failed)]
    public void An_authentication_error_reads_as_what_it_means_for_the_app(int code, AuthenticationResult expected) =>
        Assert.Equal(expected, MacUserAuthentication.ResultOf(code));

    [Theory]
    [InlineData(0, Biometry.None)]
    [InlineData(1, Biometry.TouchId)]
    [InlineData(2, Biometry.FaceId)]
    [InlineData(4, Biometry.OpticId)]
    public void A_contexts_biometry_type_reads_as_the_sensor(int type, Biometry expected) =>
        Assert.Equal(expected, MacUserAuthentication.BiometryOf(type));

    [Fact]
    public void The_devices_biometry_and_password_are_read_without_asking()
    {
        var biometry = MacUserAuthentication.ReadBiometry();
        Assert.True(Enum.IsDefined(biometry));
        // Biometry enrolled means the device can authenticate at all.
        if (biometry != Biometry.None) Assert.True(MacUserAuthentication.ReadCanAuthenticate());
        TestContext.Current.SendDiagnosticMessage($"Biometry {biometry}, can authenticate {MacUserAuthentication.ReadCanAuthenticate()}.");
    }
}
