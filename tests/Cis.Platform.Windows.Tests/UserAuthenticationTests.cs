using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Windows Hello as the platform reads it: the enrolled factors make the biometry, the verifier's answers make the
/// results, the prompt's message names the app, and the availability check answers on this machine (without asking
/// anything: the prompt itself waits for a person, and for Windows Hello set up).
/// </summary>
public sealed class UserAuthenticationTests
{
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
    public void Windows_hello_says_whether_it_can_ask_and_the_biometry_follows()
    {
        var availability = WinUserAuthentication.ReadAvailability();
        Assert.NotNull(availability);
        Assert.InRange(availability.Value, UserConsent.Available, UserConsent.DeviceBusy);
        // The biometry the service reports for the user, which the platform offers only where Windows Hello can ask.
        _ = WinUserAuthentication.ReadBiometry();
    }
}
