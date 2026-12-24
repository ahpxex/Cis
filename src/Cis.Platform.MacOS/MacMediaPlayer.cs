using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// A media player (<see cref="IMediaPlayer"/>) on an <c>AVPlayer</c>: each source is an <c>AVPlayerItem</c> with an
/// <c>AVPlayerItemVideoOutput</c> giving 32BGRA pixel buffers, copied into <see cref="Video"/> as the frame drawing it
/// asks (<see cref="UpdateVideo"/>) or, while it doesn't play, as soon as the picture where it stands is decoded.
/// </summary>
/// <remarks>
/// <para>
/// The item's status, duration and presentation size are observed (key-value observing, which AVFoundation delivers on
/// the main thread), its end and failure through the notification center on the main queue, the output's pull delegate
/// on the main queue too; each is checked against the item open now, since one may come for an item just closed. What
/// changed is told in posted work, as the app's own calls tell theirs.
/// </para>
/// <para>
/// <see cref="UpdateVideo"/> allocates nothing: it asks the output for the item time of the display's present moment
/// (<c>itemTimeForHostTime:</c> with <c>CACurrentMediaTime</c>), and copies a pixel buffer only when the output has a
/// new one for it.
/// </para>
/// </remarks>
internal sealed unsafe class MacMediaPlayer : IMediaPlayer
{
    // AVPlayerItem.h: AVPlayerItemStatus.
    internal const nint ItemStatusUnknown = 0;
    internal const nint ItemStatusReadyToPlay = 1;
    internal const nint ItemStatusFailed = 2;

    // AVPlayer.h: AVPlayerActionAtItemEnd.
    private const nint ActionAtItemEndPause = 1;
    private const nint ActionAtItemEndNone = 2;

    // How many times the output is asked again for a picture it said was coming but didn't have yet.
    private const int MaxPictureRetries = 3;

    private static readonly string[] s_observedKeyPaths = ["status", "duration", "presentationSize"];

    private static readonly nint s_itemTimeForHostTime = Sel.Get("itemTimeForHostTime:");
    private static readonly nint s_hasNewPixelBuffer = Sel.Get("hasNewPixelBufferForItemTime:");
    private static readonly nint s_copyPixelBuffer = Sel.Get("copyPixelBufferForItemTime:itemTimeForDisplay:");
    private static readonly nint s_currentTime = Sel.Get("currentTime");

    private static readonly Lazy<ObjCClass> s_observerClass = new(RegisterObserver);

    private readonly MacPlatform _platform;
    private readonly nint _player;
    private readonly nint _observer;
    private nint _item;
    private nint _output;
    private nint _endObserver;
    private nint _failureObserver;
    private int _generation;
    private MediaState _state;
    private bool _playWhenReady;
    private float _rate = 1;
    private float _volume = 1;
    private bool _muted;
    private bool _looping;
    private int _pictureRetries;
    private bool _disposed;
    // Where the player stopped as it was paused, until it plays or seeks again: AVFoundation's clock can go on a few
    // microseconds past the pause (seen on a machine without audio hardware), and paused, it stays where it was.
    private TimeSpan? _pausedAt;

    public MacMediaPlayer(MacPlatform platform)
    {
        _platform = platform;
        using var pool = AutoreleasePool.Push();
        _ = Frameworks.AVFoundationHandle;
        _player = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVPlayer"), Sel.Get("alloc")), Sel.Get("init"));
        if (_player == 0) throw new InvalidOperationException("AVFoundation couldn't make a player.");
        Msg.SendVoid(_player, Sel.Get("setActionAtItemEnd:"), ActionAtItemEndPause);
        _observer = s_observerClass.Value.CreateInstance(this);
    }

    /// <inheritdoc/>
    public VideoSurface Video { get; } = new();

    /// <inheritdoc/>
    public Uri? Source { get; private set; }

    /// <inheritdoc/>
    public MediaState State => _state;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public TimeSpan? Duration { get; private set; }

    /// <inheritdoc/>
    public (int Width, int Height)? VideoSize { get; private set; }

    /// <inheritdoc/>
    public TimeSpan Position
    {
        get
        {
            if (_disposed || _item == 0) return TimeSpan.Zero;
            return _pausedAt ?? CurrentTime();
        }
    }

    /// <inheritdoc/>
    public float Rate
    {
        get => _rate;
        set
        {
            if (!(value is >= 0.25f and <= 4)) throw new ArgumentOutOfRangeException(nameof(value), value, "A rate is from 0.25 to 4.");
            CheckUsable();
            _rate = value;
            // setRate: on a paused player starts it: the rate goes to AVFoundation only while playing.
            if (_state == MediaState.Playing) Msg.SendVoid(_player, Sel.Get("setRate:"), value);
        }
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), value, "A volume is from 0 to 1.");
            CheckUsable();
            _volume = value;
            Msg.SendVoid(_player, Sel.Get("setVolume:"), value);
        }
    }

    /// <inheritdoc/>
    public bool IsMuted
    {
        get => _muted;
        set
        {
            CheckUsable();
            _muted = value;
            Msg.SendVoid(_player, Sel.Get("setMuted:"), value);
        }
    }

    /// <inheritdoc/>
    public AudioOutputDevice? AudioOutput
    {
        get;
        set
        {
            CheckUsable();
            field = value;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(_player, Sel.Get("setAudioOutputDeviceUniqueID:"), value is null ? 0 : NSString.Create(value.Id));
        }
    }

    /// <inheritdoc/>
    /// <remarks>The player takes no action at the item's end then (<c>AVPlayerActionAtItemEndNone</c>) and seeks back to its start.</remarks>
    public bool IsLooping
    {
        get => _looping;
        set
        {
            CheckUsable();
            _looping = value;
            Msg.SendVoid(_player, Sel.Get("setActionAtItemEnd:"), value ? ActionAtItemEndNone : ActionAtItemEndPause);
        }
    }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Open(Uri source)
    {
        ArgumentNullException.ThrowIfNull(source);
        CheckUsable();
        if (!source.IsAbsoluteUri || (!source.IsFile && source.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"A player opens files and HTTPS URLs, not '{source}'.", nameof(source));
        Release();
        using var pool = AutoreleasePool.Push();
        var url = source.IsFile
            ? Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(source.LocalPath))
            : Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(source.AbsoluteUri));
        if (url == 0) throw new ArgumentException($"'{source}' isn't a URL the system can open.", nameof(source));
        _item = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("AVPlayerItem"), Sel.Get("playerItemWithURL:"), url));

        var key = CoreMedia.CoreVideoConstant("kCVPixelBufferPixelFormatTypeKey");
        var format = Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithUnsignedInt:"), (nint)CoreMedia.PixelFormat32Bgra);
        var attributes = Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionaryWithObject:forKey:"), format, key);
        _output = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVPlayerItemVideoOutput"), Sel.Get("alloc")), Sel.Get("initWithPixelBufferAttributes:"), attributes);
        Msg.SendVoid(_output, Sel.Get("setDelegate:queue:"), _observer, MainQueue);
        Msg.SendVoid(_item, Sel.Get("addOutput:"), _output);
        foreach (var keyPath in s_observedKeyPaths)
            Msg.SendVoid(_item, Sel.Get("addObserver:forKeyPath:options:context:"), _observer, NSString.Create(keyPath), 0, 0);
        _endObserver = Observe("AVPlayerItemDidPlayToEndTimeNotification");
        _failureObserver = Observe("AVPlayerItemFailedToPlayToEndTimeNotification");

        Source = source;
        _state = MediaState.Loading;
        // The first picture shows as soon as it is decoded, before anything plays.
        Msg.SendVoid(_output, Sel.Get("requestNotificationOfMediaDataChangeWithAdvanceInterval:"), 0.0);
        Msg.SendVoid(_player, Sel.Get("replaceCurrentItemWithPlayerItem:"), _item);
        Raise();
    }

    /// <inheritdoc/>
    public void Close()
    {
        CheckUsable();
        Release();
        Raise();
    }

    /// <inheritdoc/>
    public void Play()
    {
        CheckUsable();
        switch (_state)
        {
            case MediaState.Loading:
                _playWhenReady = true;
                return;
            case MediaState.Ready or MediaState.Paused:
                break;
            case MediaState.Ended:
                Msg.SendVoid(_player, Sel.Get("seekToTime:"), CMTime.Zero);
                break;
            default:
                return;
        }
        _pausedAt = null;
        Msg.SendVoid(_player, Sel.Get("setRate:"), _rate);
        _state = MediaState.Playing;
        Raise();
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (_state == MediaState.Loading) _playWhenReady = false;
        if (_state != MediaState.Playing) return;
        Msg.SendVoid(_player, Sel.Get("pause"));
        _pausedAt = CurrentTime();
        _state = MediaState.Paused;
        // The picture where it stopped may be one the view hadn't pulled yet.
        AwaitPicture();
        Raise();
    }

    /// <inheritdoc/>
    public void Seek(TimeSpan position)
    {
        CheckUsable();
        if (_state is MediaState.Idle or MediaState.Loading or MediaState.Failed) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (Duration is { } duration && position > duration) position = duration;
        if (_state == MediaState.Ended) _state = MediaState.Paused;
        _pausedAt = null;
        var seek = new SeekRequest(this, _generation);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, byte, void>)&SeekFinished, seek);
        try
        {
            Msg.SendVoid(_player, Sel.Get("seekToTime:toleranceBefore:toleranceAfter:completionHandler:"), CMTime.From(position), CMTime.Zero, CMTime.Zero, block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        if (_state != MediaState.Playing) AwaitPicture();
    }

    /// <inheritdoc/>
    public bool UpdateVideo()
    {
        if (_disposed || _output == 0) return false;
        var itemTime = Msg.SendTime(_output, s_itemTimeForHostTime, CoreAnimation.CACurrentMediaTime());
        if (!itemTime.IsNumeric || !Msg.SendBool(_output, s_hasNewPixelBuffer, itemTime)) return false;
        CMTime shown;
        var buffer = Msg.Send(_output, s_copyPixelBuffer, itemTime, &shown);
        if (buffer == 0) return false;
        try
        {
            return MacVideo.Write(Video, buffer, shown.ToTimeSpan() ?? itemTime.ToTimeSpan() ?? TimeSpan.Zero);
        }
        finally
        {
            CoreMedia.CVBufferRelease(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        Release();
        _disposed = true;
        s_observerClass.Value.ClearPeer(_observer);
        ObjCRuntime.objc_release(_observer);
        ObjCRuntime.objc_release(_player);
    }

    /// <summary>
    /// The state after the item's status changed to <paramref name="itemStatus"/> while the player was in
    /// <paramref name="state"/>: loading ends ready, or playing when the app asked to play meanwhile; a failed item fails
    /// the player whatever it was doing.
    /// </summary>
    internal static MediaState StateAfter(nint itemStatus, MediaState state, bool playWhenReady) => itemStatus switch
    {
        ItemStatusFailed when state != MediaState.Idle => MediaState.Failed,
        ItemStatusReadyToPlay when state == MediaState.Loading => playWhenReady ? MediaState.Playing : MediaState.Ready,
        _ => state,
    };

    // Where AVFoundation's clock has the player now, kept within the media.
    private TimeSpan CurrentTime()
    {
        var position = Msg.SendTime(_player, s_currentTime).ToTimeSpan() ?? TimeSpan.Zero;
        return position < TimeSpan.Zero ? TimeSpan.Zero : Duration is { } duration && position > duration ? duration : position;
    }

    private static nint MainQueue => NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_dispatch_main_q");

    // Observes the notification named by the AVFoundation constant for the item, on the main queue.
    private nint Observe(string name)
    {
        var center = Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));
        var queue = Msg.Send(ObjCRuntime.GetClass("NSOperationQueue"), Sel.Get("mainQueue"));
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Notified, new ItemNotification(this, _item, name));
        try
        {
            var token = Msg.Send(center, Sel.Get("addObserverForName:object:queue:usingBlock:"),
                Frameworks.ReadPointerConstant(Frameworks.AVFoundationHandle, name), _item, queue, block);
            return ObjCRuntime.objc_retain(token);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
    }

    // Lets the item go: its observers first, so nothing more is told of it.
    private void Release()
    {
        _generation++;
        if (_item != 0)
        {
            var center = Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));
            foreach (var token in (ReadOnlySpan<nint>)[_endObserver, _failureObserver])
            {
                Msg.SendVoid(center, Sel.Get("removeObserver:"), token);
                ObjCRuntime.objc_release(token);
            }
            using (AutoreleasePool.Push())
            {
                foreach (var keyPath in s_observedKeyPaths)
                    Msg.SendVoid(_item, Sel.Get("removeObserver:forKeyPath:context:"), _observer, NSString.Create(keyPath), 0);
            }
            Msg.SendVoid(_output, Sel.Get("setDelegate:queue:"), 0, 0);
            Msg.SendVoid(_player, Sel.Get("pause"));
            Msg.SendVoid(_player, Sel.Get("replaceCurrentItemWithPlayerItem:"), 0);
            ObjCRuntime.objc_release(_output);
            ObjCRuntime.objc_release(_item);
            _item = _output = _endObserver = _failureObserver = 0;
        }
        Source = null;
        Error = null;
        Duration = null;
        VideoSize = null;
        _state = MediaState.Idle;
        _playWhenReady = false;
        _pausedAt = null;
        Video.Clear();
    }

    // While nothing plays, the output tells the delegate when the picture where the player stands is decoded.
    private void AwaitPicture()
    {
        _pictureRetries = 0;
        if (_output != 0) Msg.SendVoid(_output, Sel.Get("requestNotificationOfMediaDataChangeWithAdvanceInterval:"), 0.0);
    }

    // The item's status, duration or size changed (on the main thread).
    private void ItemChanged(nint item)
    {
        if (_disposed || item != _item) return;
        var status = Msg.Send(_item, Sel.Get("status"));
        var state = StateAfter(status, _state, _playWhenReady);
        if (state == MediaState.Failed && _state != MediaState.Failed)
        {
            Fail(Msg.Send(_item, Sel.Get("error")));
            return;
        }
        if (state == MediaState.Playing && _state == MediaState.Loading) Msg.SendVoid(_player, Sel.Get("setRate:"), _rate);
        _state = state;
        if (status == ItemStatusReadyToPlay)
        {
            Duration = Msg.SendTime(_item, Sel.Get("duration")).ToTimeSpan();
            var size = Msg.SendSize(_item, Sel.Get("presentationSize"));
            VideoSize = size.Width > 0 && size.Height > 0 ? ((int)Math.Round(size.Width), (int)Math.Round(size.Height)) : null;
        }
        Raise();
    }

    private void Fail(nint error)
    {
        Msg.SendVoid(_player, Sel.Get("pause"));
        _state = MediaState.Failed;
        _playWhenReady = false;
        // AVFoundation tells a file that isn't there only as an unknown error (-11800, OSStatus -17913), with nothing
        // underneath it that says why; looked at as it fails, the missing file is the reason.
        Error = Source is { IsFile: true } source && !File.Exists(source.LocalPath)
            ? $"There's no file at {source.LocalPath}."
            : MacMedia.Describe(error, "The media couldn't be played.");
        Raise();
    }

    // The item played to its end, or failed on the way (on the main queue).
    private void ItemNotified(nint item, string name, nint notification)
    {
        if (_disposed || item != _item) return;
        if (name == "AVPlayerItemFailedToPlayToEndTimeNotification")
        {
            var info = Msg.Send(notification, Sel.Get("userInfo"));
            var key = Frameworks.ReadPointerConstant(Frameworks.AVFoundationHandle, "AVPlayerItemFailedToPlayToEndTimeErrorKey");
            Fail(info == 0 ? 0 : Msg.Send(info, Sel.Get("objectForKey:"), key));
            return;
        }
        if (_state != MediaState.Playing) return;
        if (_looping)
        {
            Msg.SendVoid(_player, Sel.Get("seekToTime:"), CMTime.Zero);
            return;
        }
        _state = MediaState.Ended;
        Raise();
    }

    // The output has the picture where the player stands (on the main queue): it is brought in now, as no frame may
    // ask for it while nothing plays, and the app told, so a view showing it draws it.
    private void PictureArrived()
    {
        if (_disposed || _output == 0) return;
        if (_state != MediaState.Playing && !UpdateVideo())
        {
            // Told a moment early: asked again, a few times, the next one comes once it is there.
            if (_pictureRetries++ < MaxPictureRetries)
                Msg.SendVoid(_output, Sel.Get("requestNotificationOfMediaDataChangeWithAdvanceInterval:"), 0.0);
            return;
        }
        Raise();
    }

    private void SeekDone(int generation)
    {
        if (_disposed || generation != _generation) return;
        if (_state != MediaState.Playing) UpdateVideo();
        RaiseNow();
    }

    // Told in posted work, as what the system tells comes.
    private void Raise()
    {
        var generation = _generation;
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed && generation == _generation) RaiseNow();
        });
    }

    private void RaiseNow() => Changed?.Invoke();

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }

    private sealed record SeekRequest(MacMediaPlayer Player, int Generation);

    private sealed record ItemNotification(MacMediaPlayer Player, nint Item, string Name);

    // ---- the observer ---------------------------------------------------------------------------------------

    private static ObjCClass RegisterObserver()
    {
        _ = Frameworks.AVFoundationHandle;
        return new ObjCClassBuilder("CisMediaPlayerObserver", "NSObject")
            .AddMethod("observeValueForKeyPath:ofObject:change:context:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&ObservedValueChanged, "v@:@@@^v")
            .AddProtocol("AVPlayerItemOutputPullDelegate")
            .AddMethod("outputMediaDataWillChange:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MediaDataWillChange, "v@:@")
            .Register();
    }

    private static MacMediaPlayer? Peer(nint self) =>
        s_observerClass.Value.GetPeer<MacMediaPlayer>(self) is { _platform.Failed: false } player ? player : null;

    [UnmanagedCallersOnly]
    private static void ObservedValueChanged(nint self, nint cmd, nint keyPath, nint obj, nint change, nint context)
    {
        try
        {
            if (Peer(self) is not { } player) return;
            // AVFoundation tells its observers on the main thread; were one to come on another, it goes there.
            if (player._platform.Dispatcher.CheckAccess()) player.ItemChanged(obj);
            else player._platform.Dispatcher.Post(() => player.ItemChanged(obj));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void MediaDataWillChange(nint self, nint cmd, nint output)
    {
        try
        {
            if (Peer(self) is { } player && output == player._output) player.PictureArrived();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Notified(nint block, nint notification)
    {
        try
        {
            var told = (ItemNotification)EscapingBlock.GetTarget(block);
            if (told.Player._platform.Failed) return;
            told.Player.ItemNotified(told.Item, told.Name, notification);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void SeekFinished(nint block, byte finished)
    {
        try
        {
            // Called on a queue of AVFoundation's: what it tells goes to the UI thread. A seek a later one cut short
            // tells nothing; the later one does.
            var seek = (SeekRequest)EscapingBlock.GetTarget(block);
            if (finished == 0 || seek.Player._platform.Failed) return;
            seek.Player._platform.Dispatcher.Post(() => seek.Player.SeekDone(seek.Generation));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
