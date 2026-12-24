using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// The human interface devices the app can speak to itself (<see cref="IPlatform.Hid"/>): macro pads, foot switches,
/// scales, lamps. <see cref="Devices"/> is tracked, so a view listing them follows as the user connects one; keyboards,
/// pointers and security keys are listed and never opened (<see cref="HidDevice.IsProtected"/>). Used on the UI thread.
/// </summary>
public sealed class HidCenter
{
    private readonly Application _app;
    // Bumped as the devices change, and as the app launches: what reads Devices reruns then.
    private readonly Signal<int> _reads = new(0);
    private bool _isListening;

    internal HidCenter(Application app) => _app = app;

    private IHidDevices? Platform => _app.LaunchedPlatform?.Hid;

    /// <summary>Whether the platform lets apps speak to such devices; false before the app launched. Tracked.</summary>
    public bool IsAvailable
    {
        get
        {
            _ = _reads.Value;
            return Platform is not null;
        }
    }

    /// <summary>The devices connected now. Tracked; empty before the app launched and where the platform has none to give.</summary>
    public IReadOnlyList<HidDevice> Devices
    {
        get
        {
            _ = _reads.Value;
            if (Platform is not { } hid) return [];
            // The system isn't watched for devices until the app wants to know of them.
            if (!_isListening)
            {
                _isListening = true;
                hid.Changed += ReadAgain;
            }
            return hid.Devices;
        }
    }

    /// <inheritdoc cref="IHidDevices.OpenAsync"/>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="NotSupportedException">The platform doesn't let apps speak to such devices.</exception>
    public Task<HidConnection> OpenAsync(HidDevice device, HidReportHandler reportReceived, Action<HidConnection>? ended = null)
    {
        if (_app.LaunchedPlatform is not { } platform) throw new InvalidOperationException("The app hasn't launched yet.");
        return (platform.Hid ?? throw new NotSupportedException("The platform doesn't let apps speak to human interface devices.")).OpenAsync(device, reportReceived, ended);
    }

    /// <summary>The app launched: what read <see cref="Devices"/> before reads them now.</summary>
    internal void ReadAgain() => _reads.Value = _reads.Peek() + 1;

    /// <summary>The app's run ended: the platform's devices are its own again.</summary>
    internal void Stop()
    {
        if (_isListening && Platform is { } hid) hid.Changed -= ReadAgain;
        _isListening = false;
    }
}
