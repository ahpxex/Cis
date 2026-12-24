using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;
using Path = System.IO.Path;

namespace Cis.Platform.Windows;

/// <summary>Where the page shows, its picture, the keyboard and automation's input in it, and its downloads.</summary>
internal sealed unsafe partial class WinWebView
{
    private WinView? _view;
    private Rect _bounds;
    private Rect _seen;
    private bool _shown;
    private bool _everShown;
    // Whether the engine's window has Windows' keyboard, and whether it was given by the app, which the next word of it is about.
    private bool _pageFocused;
    private bool _givingFocus;

    /// <summary>The window around the engine's.</summary>
    internal nint HostHandle => _host.Handle;

    /// <summary>The view it shows in or last showed in; null in none.</summary>
    internal WinView? Owner => _view;

    internal bool IsShown => _shown;

    // ---- where it shows --------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public void Show(IPlatformView view, Rect bounds, Rect clip)
    {
        ArgumentNullException.ThrowIfNull(view);
        Check();
        if (view is not WinView { IsClosed: false } owner) throw new ArgumentException("A web view shows in an open view of its own platform.", nameof(view));
        var seen = bounds.Intersect(clip);
        if (seen.IsEmpty) throw new ArgumentException("A web view shown shows something: hide one wholly clipped.", nameof(clip));
        if (_view == owner && _shown && bounds == _bounds && seen == _seen) return;
        if (_view != owner)
        {
            TakeOut();
            _view = owner;
            owner.AddWebView(this);
            _ = SetParent(_host.Handle, owner.Handle);
        }
        _bounds = bounds;
        _seen = seen;
        _shown = _everShown = true;
        ApplyPlace();
    }

    /// <inheritdoc/>
    public void Hide()
    {
        Check();
        if (!_shown) return;
        Unfocus();
        _shown = false;
        ApplyPlace();
    }

    /// <summary>The view it is in closes, or it goes to another: out of it, its page as it was.</summary>
    internal void TakeOut()
    {
        if (_view is not { } view) return;
        if (_shown && !view.IsClosed) Unfocus();
        _shown = false;
        ApplyPlace();
        _view = null;
        view.RemoveWebView(this);
        _ = SetParent(_host.Handle, _platform.HiddenWindow);
    }

    /// <summary>Places the host over what shows of the page, and the engine's window in it; or hides both.</summary>
    internal void ApplyPlace()
    {
        if (_view is not null && _shown)
        {
            var (host, page) = Places();
            _ = SetWindowPos(_host.Handle, HWND_TOP, host.Left, host.Top, host.Width, host.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            if (_controller is null) return;
            _ = _controller->SetBounds(page);
            _ = _controller->SetIsVisible(1);
            return;
        }
        if (_controller is not null) _ = _controller->SetIsVisible(0);
        _ = ShowWindow(_host.Handle, SW_HIDE);
    }

    // In device pixels: the host in the view, and the page in the host.
    private (RECT Host, RECT Page) Places()
    {
        var scale = _view!.Metrics.Scale;
        var seen = Pixels(_seen, scale);
        var page = Pixels(_bounds, scale);
        return (seen, new RECT { Left = page.Left - seen.Left, Top = page.Top - seen.Top, Right = page.Right - seen.Left, Bottom = page.Bottom - seen.Top });
    }

    private static RECT Pixels(Rect rect, float scale) => new()
    {
        Left = (int)MathF.Round(rect.X * scale),
        Top = (int)MathF.Round(rect.Y * scale),
        Right = (int)MathF.Round((rect.X + rect.Width) * scale),
        Bottom = (int)MathF.Round((rect.Y + rect.Height) * scale),
    };

    /// <summary>The view moved on the screen, or its scale changed: the engine places its own popups by it.</summary>
    internal void OnOwnerMoved()
    {
        if (!_shown) return;
        ApplyPlace();
        if (_controller is not null) _ = _controller->NotifyParentWindowPositionChanged();
    }

    /// <summary>Whether <paramref name="position"/>, in its view, is over what shows of the page.</summary>
    internal bool Covers(Point position) => _shown && _seen.Contains(position);

    /// <inheritdoc/>
    /// <remarks>
    /// The DevTools protocol's <c>Page.captureScreenshot</c>. The engine draws nothing while its window is hidden, so for the
    /// moment of it a hidden page's shows, cut to nothing.
    /// </remarks>
    public Task<Bitmap> CaptureAsync()
    {
        Check();
        if (!_everShown) return Task.FromException<Bitmap>(new InvalidOperationException("The page hasn't shown yet."));
        var source = new TaskCompletionSource<Bitmap>();
        WhenAttached(() =>
        {
            var unseen = !_shown;
            if (unseen)
            {
                _ = SetWindowRgn(_host.Handle, Gdi32.CreateRectRgn(0, 0, 0, 0), 0);
                _ = ShowWindow(_host.Handle, SW_SHOWNA);
                _ = _controller->SetIsVisible(1);
            }
            Call("Page.captureScreenshot", """{"format":"png"}""", json =>
            {
                if (unseen && !IsDisposed)
                {
                    // Hidden again, unless it shows by now.
                    if (!_shown) ApplyPlace();
                    _ = SetWindowRgn(_host.Handle, 0, 1);
                }
                Dispatcher.Post(() => CompletePicture(source, json));
            });
        });
        return source.Task;
    }

    private static void CompletePicture(TaskCompletionSource<Bitmap> source, string? json)
    {
        try
        {
            if (json is null) throw new InvalidOperationException("The engine gave no picture of the page.");
            using var answer = JsonDocument.Parse(json);
            source.TrySetResult(PngDecoder.Decode(answer.RootElement.GetProperty("data").GetBytesFromBase64()));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidDataException or InvalidOperationException)
        {
            source.TrySetException(ex as InvalidOperationException ?? new InvalidOperationException("The engine gave no picture of the page.", ex));
        }
    }

    // ---- the keyboard -------------------------------------------------------------------------------------------------

    /// <summary>Whether its window's keys go to the page.</summary>
    internal bool HasKeyboard => _shown && (_pageFocused || _view?.HeldPage == this);

    /// <inheritdoc/>
    public void Focus(WebFocus at)
    {
        Check();
        if (!_shown || _view is not { } view) return;
        if (at == WebFocus.Current && HasKeyboard) return;
        WhenAttached(() =>
        {
            if (!_shown || _view != view) return;
            if (!view.HasKeyboard)
            {
                // The view holds the keyboard for automation, without Windows': so does the page.
                view.HoldForPage(this);
                if (at != WebFocus.Current) Enter(at == WebFocus.First);
                return;
            }
            _givingFocus = !_pageFocused;
            _ = _controller->MoveFocus(at switch
            {
                WebFocus.First => WebView2.FocusNext,
                WebFocus.Last => WebView2.FocusPrevious,
                _ => WebView2.FocusProgrammatic,
            });
        });
    }

    /// <summary>Has the page act as one with the keyboard (its caret, <c>document.hasFocus</c>) while Windows gave it none.</summary>
    internal void ActAsFocused(bool focused) => Send("Emulation.setFocusEmulationEnabled", focused ? """{"enabled":true}""" : """{"enabled":false}""");

    // To its first or last stop, as Tab goes from none.
    private void Enter(bool forward) => Call("Runtime.evaluate", """{"expression":"document.activeElement?.blur()"}""", _ =>
    {
        SendKey(KeyEventKind.Down, Key.Tab, Key.Tab, forward ? KeyModifiers.None : KeyModifiers.Shift, 9, null);
        SendKey(KeyEventKind.Up, Key.Tab, Key.Tab, forward ? KeyModifiers.None : KeyModifiers.Shift, 9, null);
    });

    /// <inheritdoc/>
    public void Unfocus()
    {
        Check();
        if (_view is not { IsClosed: false } view) return;
        view.ForgetPage(this);
        _givingFocus = false;
        if (!_pageFocused) return;
        _pageFocused = false;
        _ = SetFocus(view.Handle);
    }

    private void OnFocusChanged(bool focused)
    {
        if (focused == _pageFocused) return;
        _pageFocused = focused;
        if (_view is not { IsClosed: false } view) return;
        var given = _givingFocus;
        if (focused) _givingFocus = false;
        view.OnPageKeyboard(this, focused);
        if (focused && !given && !IsDisposed) _handler.OnFocused();
    }

    private void OnMoveFocusRequested(nint raised)
    {
        var args = (ICoreWebView2MoveFocusRequestedEventArgs*)raised;
        int reason;
        _ = args->GetReason(&reason);
        _ = args->SetHandled(1);
        _handler.OnFocusLeaving(reason != WebView2.FocusPrevious);
    }

    /// <summary>A shortcut pressed in the page is the app's first, as one pressed in the window; what it leaves is the page's.</summary>
    private void OnAcceleratorKey(nint raised)
    {
        if (_view is not { IsClosed: false } view) return;
        var args = (ICoreWebView2AcceleratorKeyPressedEventArgs*)raised;
        int kind, lParam;
        uint virtualKey;
        _ = args->GetKeyEventKind(&kind);
        _ = args->GetVirtualKey(&virtualKey);
        _ = args->GetKeyEventLParam(&lParam);
        if (view.OnPageKey(kind is WebView2.KeyDown or WebView2.SystemKeyDown ? KeyEventKind.Down : KeyEventKind.Up, virtualKey, lParam)) _ = args->SetHandled(1);
    }

    // ---- automation's input ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Gives the page a mouse event of automation's (<see cref="IViewInput"/>), which the engine takes as the user's. A
    /// press gives it the keyboard, as the user's does.
    /// </summary>
    internal void SendMouse(PointerEventKind kind, Point position, PointerButtons button, PointerButtons held, KeyModifiers modifiers, int clickCount)
    {
        var (type, name) = kind switch
        {
            PointerEventKind.Down => ("mousePressed", NameOf(button)),
            PointerEventKind.Up => ("mouseReleased", NameOf(button)),
            _ => ("mouseMoved", held == PointerButtons.None ? "none" : NameOf(held)),
        };
        if (kind == PointerEventKind.Down)
        {
            Focus(WebFocus.Current);
            _handler.OnFocused();
            if (IsDisposed) return;
        }
        var at = InPage(position);
        var buttons = ((held & PointerButtons.Primary) != 0 ? 1 : 0) | ((held & PointerButtons.Secondary) != 0 ? 2 : 0);
        Send("Input.dispatchMouseEvent", string.Create(CultureInfo.InvariantCulture,
            $$"""{"type":"{{type}}","x":{{at.X}},"y":{{at.Y}},"button":"{{name}}","buttons":{{buttons}},"clickCount":{{(kind == PointerEventKind.Move ? 0 : clickCount)}},"modifiers":{{Modifiers(modifiers)}}}"""));
    }

    internal void SendScroll(Point position, Vector2 delta, KeyModifiers modifiers)
    {
        var at = InPage(position);
        Send("Input.dispatchMouseEvent", string.Create(CultureInfo.InvariantCulture,
            $$"""{"type":"mouseWheel","x":{{at.X}},"y":{{at.Y}},"deltaX":{{delta.X}},"deltaY":{{delta.Y}},"modifiers":{{Modifiers(modifiers)}}}"""));
    }

    internal void SendText(string text) => Send("Input.insertText", $"{{\"text\":{WebBridge.Quote(text)}}}");

    /// <summary>Gives the page a key of automation's, with the text it types; null for none.</summary>
    internal void SendKey(KeyEventKind kind, Key key, Key physical, KeyModifiers modifiers, int virtualKey, string? text)
    {
        var typed = key == Key.Enter ? "\r" : text;
        var type = kind == KeyEventKind.Up ? "keyUp" : typed is null ? "rawKeyDown" : "keyDown";
        Send("Input.dispatchKeyEvent", $$"""{"type":"{{type}}","key":{{WebBridge.Quote(NameOf(key, text))}},"code":"{{CodeOf(physical)}}","windowsVirtualKeyCode":{{virtualKey}},"modifiers":{{Modifiers(modifiers)}}{{(typed is null || kind == KeyEventKind.Up ? "" : $",\"text\":{WebBridge.Quote(typed)}")}}}""");
    }

    private void Send(string method, string parameters)
    {
        if (_controller is not null && !_starting) Call(method, parameters, static _ => { });
    }

    private Vector2 InPage(Point position) => new(position.X - _bounds.X, position.Y - _bounds.Y);

    private static string NameOf(PointerButtons button) => (button & PointerButtons.Primary) != 0 ? "left" : "right";

    // The protocol's bits: Alt 1, Ctrl 2, Meta 4, Shift 8.
    private static int Modifiers(KeyModifiers modifiers) =>
        ((modifiers & KeyModifiers.Alt) != 0 ? 1 : 0) | ((modifiers & KeyModifiers.Control) != 0 ? 2 : 0)
        | ((modifiers & KeyModifiers.Meta) != 0 ? 4 : 0) | ((modifiers & KeyModifiers.Shift) != 0 ? 8 : 0);

    // KeyboardEvent.code's name of a key's place, which Cis's are but for the letters.
    internal static string CodeOf(Key physical) => physical is >= Key.A and <= Key.Z ? $"Key{physical}" : physical.ToString();

    // KeyboardEvent.key's name of what a key means: what it types, or its name without its side.
    internal static string NameOf(Key key, string? text) => key switch
    {
        _ when text is not null => text,
        Key.ShiftLeft or Key.ShiftRight => "Shift",
        Key.ControlLeft or Key.ControlRight => "Control",
        Key.AltLeft or Key.AltRight => "Alt",
        Key.MetaLeft or Key.MetaRight => "Meta",
        Key.Space => " ",
        Key.NumpadEnter => "Enter",
        >= Key.A and <= Key.Z => key.ToString().ToLowerInvariant(),
        >= Key.Digit0 and <= Key.Digit9 => ((char)('0' + (key - Key.Digit0))).ToString(),
        _ => key.ToString(),
    };

    // ---- downloads --------------------------------------------------------------------------------------------------------

    /// <summary>A download the app gave a path, until it ends.</summary>
    private sealed class Download(nint operation, WebDownload file)
    {
        public nint Operation { get; } = operation;
        public WebDownload File { get; } = file;
        public long Token { get; set; }
    }

    /// <remarks>
    /// The engine writes the file beside the path under a name of its own, moves it there whole, and marks it as come from the
    /// web, as the browser's downloads are.
    /// </remarks>
    private void OnDownloadStarting(nint raised)
    {
        var args = (ICoreWebView2DownloadStartingEventArgs*)raised;
        // The engine's own list of downloads never shows.
        _ = args->SetHandled(1);
        ICoreWebView2DownloadOperation* operation = null;
        if (args->GetDownloadOperation(&operation) < 0 || operation is null)
        {
            _ = args->SetCancel(1);
            return;
        }
        char* uri = null, type = null, suggested = null;
        long total = -1;
        _ = operation->GetUri(&uri);
        _ = operation->GetMimeType(&type);
        _ = operation->GetTotalBytesToReceive(&total);
        _ = args->GetResultFilePath(&suggested);
        var address = WebView2.Take(uri);
        var contentType = WebView2.Take(type);
        // The engine's path is in the Downloads folder, its name one that isn't taken there: only the name counts here.
        var name = WebBridge.SafeFileName(Path.GetFileName(WebView2.Take(suggested)));
        var file = Uri.TryCreate(address, UriKind.Absolute, out var url)
            ? new WebDownload(url, name, contentType.Length == 0 ? null : contentType, total < 0 ? null : total)
            : null;
        var path = file is null ? null : _handler.OnDownload(file);
        if (path is not null && !Path.IsPathFullyQualified(path)) throw new ArgumentException($"A download goes to a full path, not '{path}'.");
        if (path is null || IsDisposed)
        {
            _ = args->SetCancel(1);
            Com.Release(ref operation);
            return;
        }
        if (Path.GetDirectoryName(path) is { } folder && !Directory.Exists(folder))
        {
            // The engine would make it.
            _ = args->SetCancel(1);
            Com.Release(ref operation);
            _handler.OnDownloadEnded(file!, $"The folder '{folder}' isn't there.");
            return;
        }
        fixed (char* text = path) _ = args->SetResultFilePath(text);
        // Kept by the reference got above, until it ends.
        var download = new Download((nint)operation, file!);
        _downloads.Add(download);
        var changed = ComObjects.InterfaceOf<IDownloadStateChangedHandler>(On(_ => OnDownloadChanged(download)));
        long token;
        _ = operation->AddStateChanged(changed, &token);
        download.Token = token;
        _ = ((IUnknown*)changed)->Release();
    }

    private void OnDownloadChanged(Download download)
    {
        if (!_downloads.Contains(download)) return;
        var operation = (ICoreWebView2DownloadOperation*)download.Operation;
        int state, reason;
        _ = operation->GetState(&state);
        _ = operation->GetInterruptReason(&reason);
        if (state is not (WebView2.DownloadCompleted or WebView2.DownloadInterrupted)) return;
        Forget(download, cancel: false);
        _handler.OnDownloadEnded(download.File, state == WebView2.DownloadCompleted ? null : DescribeInterruption(reason));
    }

    private void Forget(Download download, bool cancel)
    {
        _downloads.Remove(download);
        var operation = (ICoreWebView2DownloadOperation*)download.Operation;
        _ = operation->RemoveStateChanged(download.Token);
        if (cancel) _ = operation->Cancel();
        Com.Release(ref operation);
    }

    // COREWEBVIEW2_DOWNLOAD_INTERRUPT_REASON, which has the file's own reasons first, then the network's, then the server's.
    private static string DescribeInterruption(int reason) => reason switch
    {
        2 => "The file can't be written there.",
        3 => "The disk is full.",
        4 => "The file's name is too long.",
        5 => "The file is too large for the disk.",
        6 or 8 or 9 => "Windows doesn't allow the file: it may be harmful.",
        >= 1 and <= 11 => "The file couldn't be written.",
        >= 12 and <= 16 => "The connection was lost.",
        >= 17 and <= 25 => "The server didn't send the file.",
        _ => "The download was stopped.",
    };
}
