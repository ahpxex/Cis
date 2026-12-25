using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Bringing windows forward with the tokens others hand the app, and asking for the user's attention, through
/// xdg-activation (<c>xdg_activation_v1</c>).
/// </summary>
/// <remarks>
/// <para>
/// A Wayland compositor lets a window take the keyboard from another app only with a token that the app the user was
/// in made for it: a launcher passes one in <c>XDG_ACTIVATION_TOKEN</c>, a tray in <c>ProvideXdgActivationToken</c>, a
/// second instance of the app hands over its own. The platform keeps the newest (<see cref="KeepActivationToken"/>)
/// and spends it on the window the app shows or brings forward for what came with it
/// (<see cref="UseActivationToken"/>): the newest window that is mapped, or, while none is, the next to map. A token
/// is spent once; one not spent within <see cref="s_tokenLife"/> is dropped (the compositor would refuse it by then, and
/// a window opened much later must not take the keyboard with it), except the launch's, which the first window spends
/// however long the app takes to open it.
/// </para>
/// <para>
/// Asking for attention, the app makes a token of its own without an input event of the user's behind it and activates
/// one of its windows with it (the active one last, else the newest): compositors don't move the keyboard for such a
/// token but mark the window as wanting attention (GNOME says the app is ready, KDE and sway mark it urgent), which
/// ends as the user goes to it.
/// </para>
/// </remarks>
public sealed partial class LinuxPlatform
{
    /// <summary>How long a token handed over waits for a window to spend it on.</summary>
    private static readonly TimeSpan s_tokenLife = TimeSpan.FromSeconds(10);

    private string? _activationToken;
    private long _activationTokenExpires;
    private LinuxView? _lastActivatedView;

    /// <summary>The platform running now, if any.</summary>
    internal static LinuxPlatform? Current => Volatile.Read(ref s_current);

    /// <summary>The token kept to spend, for the tests.</summary>
    internal string? KeptActivationToken => _activationToken;

    /// <summary>Raised when a view is activated with a token, with it, for the tests.</summary>
    internal event Action<LinuxView, string>? ActivatedWithToken;

    /// <summary>Takes the token the launcher gave (<c>XDG_ACTIVATION_TOKEN</c>), which the first window spends, and takes it from the environment so the app's children don't spend it.</summary>
    private void KeepLaunchToken()
    {
        var token = Environment.GetEnvironmentVariable("XDG_ACTIVATION_TOKEN");
        if (string.IsNullOrEmpty(token)) return;
        Environment.SetEnvironmentVariable("XDG_ACTIVATION_TOKEN", null);
        _activationToken = token;
        _activationTokenExpires = long.MaxValue;
    }

    /// <summary>Keeps <paramref name="token"/>, handed to the app to bring a window forward with, as the newest (see the remarks).</summary>
    internal void KeepActivationToken(string token)
    {
        if (string.IsNullOrEmpty(token) || _stopping) return;
        _activationToken = token;
        _activationTokenExpires = Environment.TickCount64 + (long)s_tokenLife.TotalMilliseconds;
    }

    /// <summary>
    /// Spends the token kept on the newest mapped window, or keeps it for the next window to map while none is; with no
    /// token, does nothing (the compositor wouldn't let a window forward without one).
    /// </summary>
    internal void UseActivationToken()
    {
        if (TakeActivationToken() is not { } token) return;
        var view = NewestMappedView();
        if (view is null)
        {
            // Spent by the window the app is about to show.
            _activationToken = token.Token;
            _activationTokenExpires = token.Expires;
            return;
        }
        Activate(view, token.Token);
    }

    /// <summary>A view took its role and asked to be shown: it spends a token kept for the next window.</summary>
    internal void OnViewMapped(LinuxView view)
    {
        if (_stopping || Failed || TakeActivationToken() is not { } token) return;
        Activate(view, token.Token);
    }

    /// <summary>A view was activated or deactivated: the requests for attention end when the app comes forward.</summary>
    internal void OnViewActivationChanged(LinuxView view)
    {
        _gamepads?.SetInFront(IsInFront);
        if (!view.IsActivated) return;
        _lastActivatedView = view;
        _appTile?.OnAppActivated();
        _userAuthentication?.OnAppActivated();
    }

    /// <summary>
    /// Asks the compositor to mark a window of the app as wanting the user's attention (see the remarks): the newest
    /// mapped one, the last activated one before others.
    /// </summary>
    internal void RequestWindowAttention()
    {
        if (_wayland is not { Activation: not 0 } wayland) return;
        var view = _lastActivatedView is { IsMapped: true } last && _views.Contains(last) ? last : NewestMappedView();
        if (view is null) return;
        var proxy = XdgActivationV1.GetActivationToken(wayland.Activation);
        XdgActivationTokenV1.Listen(proxy, new AttentionToken(this, view));
        XdgActivationTokenV1.SetAppId(proxy, LinuxApp.Id);
        XdgActivationTokenV1.SetSurface(proxy, view.Surface);
        XdgActivationTokenV1.Commit(proxy);
    }

    /// <summary>
    /// Brings <paramref name="view"/> forward as the app asks (<see cref="IPlatformView.TryActivate"/>,
    /// <see cref="TryActivate"/>): with a token made for the user's latest input and the app's active window, which
    /// compositors honour while the user is in the app (the app asking right after a press or a key), and take as a
    /// request for attention otherwise, as for any app that isn't the one in use.
    /// </summary>
    internal void ActivateForApp(LinuxView view)
    {
        if (_wayland is not { Activation: not 0 } wayland) return;
        _ = Dispatcher.Observe(ActivateAsync(wayland, view));
    }

    private async Task ActivateAsync(WaylandConnection wayland, LinuxView view)
    {
        var token = await ActivationToken.RequestAsync(wayland, _views).ConfigureAwait(true);
        if (token is null || _stopping || view.IsClosed || !_views.Contains(view)) return;
        Activate(view, token);
    }

    private (string Token, long Expires)? TakeActivationToken()
    {
        var token = _activationToken;
        var expires = _activationTokenExpires;
        _activationToken = null;
        if (token is null || Environment.TickCount64 > expires) return null;
        return (token, expires);
    }

    private LinuxView? NewestMappedView()
    {
        for (var i = _views.Count - 1; i >= 0; i--)
        {
            // A popup window is never activated: it takes no keyboard.
            if (_views[i] is { IsMapped: true, Kind: not WindowKind.Popup } view) return view;
        }
        return null;
    }

    private void Activate(LinuxView view, string token)
    {
        if (_wayland is not { Activation: not 0 } wayland || !view.IsMapped) return;
        XdgActivationV1.Activate(wayland.Activation, token, view.Surface);
        ActivatedWithToken?.Invoke(view, token);
    }

    private void StopActivation()
    {
        _activationToken = null;
        _lastActivatedView = null;
    }

    /// <summary>The token made to ask for attention: spent on the window as it comes, unless the window closed or the app came forward meanwhile.</summary>
    private sealed class AttentionToken(LinuxPlatform platform, LinuxView view) : XdgActivationTokenV1.IEvents
    {
        public void Done(nint proxy, string? token)
        {
            XdgActivationTokenV1.Destroy(proxy);
            if (token is null || platform._stopping || platform.IsActive || !platform._views.Contains(view)) return;
            platform.Activate(view, token);
        }
    }
}
