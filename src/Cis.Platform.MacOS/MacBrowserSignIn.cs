using System.Runtime.InteropServices;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// Signing in through the user's browser (<see cref="IBrowserSignIn"/>) with <c>ASWebAuthenticationSession</c>: macOS asks
/// whether the app may use the service, then opens the default browser's sign-in window over the app's.
/// </summary>
internal sealed unsafe class MacBrowserSignIn(MacPlatform platform) : IBrowserSignIn
{
    private static readonly Lazy<ObjCClass> s_anchor = new(RegisterAnchor);

    /// <inheritdoc/>
    public Task<Uri?> SignInAsync(IPlatformView? view, Uri url, string callbackScheme, bool isPrivate, CancellationToken cancellation = default)
    {
        WebBridge.Check(url);
        ArgumentException.ThrowIfNullOrEmpty(callbackScheme);
        if (!Uri.CheckSchemeName(callbackScheme)) throw new ArgumentException($"'{callbackScheme}' isn't a scheme.", nameof(callbackScheme));
        platform.Dispatcher.VerifyAccess();
        if (cancellation.IsCancellationRequested) return Task.FromCanceled<Uri?>(cancellation);
        Frameworks.EnsureAuthenticationServicesLoaded();
        using var pool = AutoreleasePool.Push();
        var app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        var window = view is MacView { IsClosed: false } over ? over.Window : Msg.Send(app, Sel.Get("mainWindow"));
        if (window == 0) return Task.FromException<Uri?>(new InvalidOperationException("Signing in shows over one of the app's windows, and none is open."));
        var nsUrl = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(url.AbsoluteUri));
        if (nsUrl == 0) throw new ArgumentException($"'{url}' isn't a URL the system reads.", nameof(url));

        var request = new Request(platform.Dispatcher, window);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, void>)&Ended, request);
        try
        {
            // The callback object replaces the scheme's plain name from macOS 14.4, and says the same.
            request.Session = Msg.Send(Msg.Send(ObjCRuntime.GetClass("ASWebAuthenticationSession"), Sel.Get("alloc")),
                Sel.Get("initWithURL:callbackURLScheme:completionHandler:"), nsUrl, NSString.Create(callbackScheme), block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        request.Anchor = s_anchor.Value.CreateInstance(request);
        Msg.SendVoid(request.Session, Sel.Get("setPresentationContextProvider:"), request.Anchor);
        Msg.SendVoid(request.Session, Sel.Get("setPrefersEphemeralWebBrowserSession:"), isPrivate);
        if (!Msg.SendBool(request.Session, Sel.Get("start")))
        {
            request.Fail(new InvalidOperationException("The system can't sign in now: another sign-in may be showing."));
            return request.Task;
        }
        // Cancelling the session doesn't call its block: the request ends here.
        if (cancellation.CanBeCanceled) request.Watch(cancellation);
        return request.Task;
    }

    /// <summary>A sign-in showing: it holds the session and the object that tells it where to show, until it ended.</summary>
    private sealed class Request(Dispatcher dispatcher, nint window)
    {
        private readonly TaskCompletionSource<Uri?> _source = new();
        private CancellationTokenRegistration _cancellation;
        private bool _ended;

        public nint Session { get; set; }

        public nint Anchor { get; set; }

        public nint Window { get; } = window;

        public Task<Uri?> Task => _source.Task;

        public void Watch(CancellationToken cancellation) => _cancellation = cancellation.Register(() => dispatcher.Post(() =>
        {
            if (_ended) return;
            Msg.SendVoid(Session, Sel.Get("cancel"));
            End();
            _source.TrySetCanceled(cancellation);
        }));

        public void Complete(Uri? url) => dispatcher.Post(() =>
        {
            if (_ended) return;
            End();
            _source.TrySetResult(url);
        });

        public void Fail(Exception exception) => dispatcher.Post(() =>
        {
            if (_ended) return;
            End();
            _source.TrySetException(exception);
        });

        private void End()
        {
            _ended = true;
            _cancellation.Dispose();
            s_anchor.Value.ClearPeer(Anchor);
            ObjCRuntime.objc_release(Session);
            ObjCRuntime.objc_release(Anchor);
        }
    }

    private static ObjCClass RegisterAnchor()
    {
        Frameworks.EnsureAuthenticationServicesLoaded();
        return new ObjCClassBuilder("CisSignInAnchor", "NSObject")
            .AddProtocolIfPresent("ASWebAuthenticationPresentationContextProviding")
            .AddMethod("presentationAnchorForWebAuthenticationSession:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&AnchorFor, "@@:@")
            .Register();
    }

    [UnmanagedCallersOnly]
    private static nint AnchorFor(nint self, nint cmd, nint session)
    {
        try
        {
            return s_anchor.Value.GetPeer<Request>(self)?.Window ?? 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    // ASWebAuthenticationSessionErrorCodeCanceledLogin.
    private const nint CanceledLogin = 1;

    // void (^)(NSURL *callbackURL, NSError *error).
    [UnmanagedCallersOnly]
    private static void Ended(nint block, nint url, nint error)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            var request = (Request)EscapingBlock.GetTarget(block);
            if (url != 0)
            {
                var text = NSString.ToManaged(Msg.Send(url, Sel.Get("absoluteString")));
                if (Uri.TryCreate(text, UriKind.Absolute, out var answer)) request.Complete(answer);
                else request.Fail(new InvalidOperationException("The service answered with a URL that can't be read."));
            }
            else if (error == 0 || Msg.Send(error, Sel.Get("code")) == CanceledLogin)
            {
                request.Complete(null);
            }
            else
            {
                request.Fail(new InvalidOperationException(NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")))));
            }
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
