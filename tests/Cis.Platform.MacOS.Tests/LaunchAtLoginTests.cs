namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// What the app's login item's status (<c>SMAppServiceStatus</c>) means for the app; the service itself is asked only in
/// the app installed from its bundle, which these tests are not.
/// </summary>
public sealed class LaunchAtLoginTests
{
    [Theory]
    [InlineData(0, LaunchAtLoginStatus.Off)]
    [InlineData(1, LaunchAtLoginStatus.On)]
    [InlineData(2, LaunchAtLoginStatus.NeedsApproval)]
    [InlineData(3, LaunchAtLoginStatus.Off)]
    public void A_services_status_reads_as_whether_the_system_opens_the_app_at_login(int status, LaunchAtLoginStatus expected) =>
        Assert.Equal(expected, MacLaunchAtLogin.StatusOf(status));
}
