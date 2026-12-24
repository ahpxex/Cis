using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// What the app plays (<see cref="INowPlaying"/>) through the system's media controls
/// (<c>SystemMediaTransportControls</c>), which the media keys, the quick settings and the lock screen show and ask: those
/// of the platform's hidden window, as the app plays whichever of its windows are open.
/// </summary>
/// <remarks>
/// <para>
/// Windows asks that the position be told every few seconds while something plays: it is told again each
/// <see cref="s_tellEvery"/>. The user can move it only while the app hears that, so its handler comes and goes with
/// <see cref="MediaCommands.Seek"/>.
/// </para>
/// <para>
/// The cover is encoded as a PNG off the UI thread and shown once it is, if it still is the one to show.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinNowPlaying : SystemNowPlaying
{
    private static readonly TimeSpan s_tellEvery = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _tellPosition;
    private readonly Handler _handler;
    private ISystemMediaTransportControls* _controls;
    private ISystemMediaTransportControls2* _controls2;
    private ISystemMediaTransportControlsDisplayUpdater* _updater;
    private readonly long _pressedToken;
    private long _movedToken;
    private bool _hearsMoves;
    private Bitmap? _cover;

    /// <param name="dispatcher">The UI thread's queue.</param>
    /// <param name="window">A top-level window of the app's, visible or not, whose controls these are.</param>
    /// <exception cref="WindowsException">The system has no media controls.</exception>
    public WinNowPlaying(Dispatcher dispatcher, nint window)
        : base(dispatcher)
    {
        _tellPosition = dispatcher.CreateTimer(TellPosition);
        _handler = new Handler(this);
        ISystemMediaTransportControlsInterop* interop = null;
        try
        {
            interop = Toasts.Factory<ISystemMediaTransportControlsInterop>(MediaControls.ControlsClass, ISystemMediaTransportControlsInterop.IID);
            var iid = ISystemMediaTransportControls.IID;
            ISystemMediaTransportControls* controls = null;
            Com.ThrowIfFailed(interop->GetForWindow(window, &iid, (void**)&controls), "ISystemMediaTransportControlsInterop::GetForWindow");
            _controls = controls;
            _controls2 = Com.Query<ISystemMediaTransportControls, ISystemMediaTransportControls2>(controls, ISystemMediaTransportControls2.IID);
            ISystemMediaTransportControlsDisplayUpdater* updater = null;
            Com.ThrowIfFailed(controls->GetDisplayUpdater(&updater), "SystemMediaTransportControls.DisplayUpdater");
            _updater = updater;
            // Off until something is shown: they are on as they are made.
            _ = controls->PutIsEnabled(0);
            var pressed = ComObjects.InterfaceOf<IMediaButtonPressedHandler>(_handler);
            long token;
            var hr = controls->AddButtonPressed(pressed, &token);
            _ = ((IUnknown*)pressed)->Release();
            Com.ThrowIfFailed(hr, "SystemMediaTransportControls.ButtonPressed");
            _pressedToken = token;
        }
        catch
        {
            TakeDown();
            throw;
        }
        finally
        {
            Com.Release(ref interop);
        }
    }

    /// <summary>The controls, for the tests to read back; owned by this.</summary>
    internal ISystemMediaTransportControls* Controls => _controls;

    /// <summary>The run ends: nothing is shown, and nothing asked any more.</summary>
    public void TakeDown()
    {
        _tellPosition.Dispose();
        if (_controls is not null)
        {
            if (_updater is not null) Clear();
            if (_pressedToken != 0) _ = _controls->RemoveButtonPressed(_pressedToken);
            HearMoves(false);
        }
        Com.Release(ref _updater);
        Com.Release(ref _controls2);
        Com.Release(ref _controls);
    }

    /// <inheritdoc/>
    protected override void Update(NowPlayingInfo? info, MediaCommands commands)
    {
        if (_controls is null) return;
        if (info is null)
        {
            _tellPosition.Stop();
            Clear();
            return;
        }
        _ = _controls->PutIsEnabled(1);
        _ = _controls->PutIsPlayEnabled(Has(MediaCommands.Play));
        _ = _controls->PutIsPauseEnabled(Has(MediaCommands.Pause));
        _ = _controls->PutIsStopEnabled(Has(MediaCommands.Stop));
        _ = _controls->PutIsNextEnabled(Has(MediaCommands.Next));
        _ = _controls->PutIsPreviousEnabled(Has(MediaCommands.Previous));
        HearMoves(commands.HasFlag(MediaCommands.Seek));
        ShowTexts(info);
        if (!ReferenceEquals(info.Artwork, _cover))
        {
            _cover = info.Artwork;
            _ = _updater->PutThumbnail(null);
            if (_cover is { } cover) ShowCover(cover);
        }
        Com.ThrowIfFailed(_updater->Update(), "SystemMediaTransportControlsDisplayUpdater.Update");
        _ = _controls->PutPlaybackStatus(info.State switch
        {
            NowPlayingState.Playing => MediaControls.StatusPlaying,
            NowPlayingState.Paused => MediaControls.StatusPaused,
            _ => MediaControls.StatusStopped,
        });
        if (_controls2 is not null) _ = _controls2->PutPlaybackRate(info.Rate);
        TellPosition();

        byte Has(MediaCommands command) => (commands & command) != 0 ? (byte)1 : (byte)0;
    }

    private void Clear()
    {
        _cover = null;
        _ = _updater->ClearAll();
        _ = _updater->Update();
        _ = _controls->PutPlaybackStatus(MediaControls.StatusClosed);
        _ = _controls->PutIsEnabled(0);
    }

    private void ShowTexts(NowPlayingInfo info)
    {
        Com.ThrowIfFailed(_updater->PutType(MediaControls.TypeMusic), "SystemMediaTransportControlsDisplayUpdater.Type");
        IMusicDisplayProperties* music = null;
        Com.ThrowIfFailed(_updater->GetMusicProperties(&music), "SystemMediaTransportControlsDisplayUpdater.MusicProperties");
        var music2 = Com.Query<IMusicDisplayProperties, IMusicDisplayProperties2>(music, IMusicDisplayProperties2.IID);
        try
        {
            using var title = new HString(info.Title);
            using var artist = new HString(info.Artist);
            using var album = new HString(info.Album);
            _ = music->PutTitle(title.Handle);
            _ = music->PutArtist(artist.Handle);
            if (music2 is not null) _ = music2->PutAlbumTitle(album.Handle);
        }
        finally
        {
            Com.Release(ref music2);
            Com.Release(ref music);
        }
    }

    private void ShowCover(Bitmap cover) => _ = Dispatcher.Observe(Task.Run(() =>
    {
        var png = PngEncoder.Encode(cover, CompressionLevel.Fastest);
        Dispatcher.Post(() =>
        {
            if (_updater is not null && ReferenceEquals(cover, _cover)) ShowCover(png);
        });
    }));

    private void ShowCover(byte[] png)
    {
        IUnknown* stream = null;
        IUnknown* reference = null;
        IRandomAccessStreamReferenceStatics* statics = null;
        try
        {
            stream = Shcore.RandomAccessStreamOf(png);
            statics = Toasts.Factory<IRandomAccessStreamReferenceStatics>(MediaControls.StreamReferenceClass, IRandomAccessStreamReferenceStatics.IID);
            Com.ThrowIfFailed(statics->CreateFromStream(stream, (void**)&reference), "RandomAccessStreamReference.CreateFromStream");
            Com.ThrowIfFailed(_updater->PutThumbnail(reference), "SystemMediaTransportControlsDisplayUpdater.Thumbnail");
            Com.ThrowIfFailed(_updater->Update(), "SystemMediaTransportControlsDisplayUpdater.Update");
        }
        finally
        {
            Com.Release(ref reference);
            Com.Release(ref statics);
            Com.Release(ref stream);
        }
    }

    // Where it is by now, and again in a while as long as it plays.
    private void TellPosition()
    {
        if (_controls2 is null || Info is not { } info) return;
        var timeline = (ISystemMediaTransportControlsTimelineProperties*)Combase.Activate(MediaControls.TimelineClass, ISystemMediaTransportControlsTimelineProperties.IID);
        if (timeline is null) return;
        // One without an end has no length to show, and nowhere to move to.
        var end = info.Duration?.Ticks ?? 0;
        _ = timeline->PutStartTime(0);
        _ = timeline->PutEndTime(end);
        _ = timeline->PutMinSeekTime(0);
        _ = timeline->PutMaxSeekTime(end);
        _ = timeline->PutPosition(PositionNow.Ticks);
        _ = _controls2->UpdateTimelineProperties(timeline);
        Com.Release(ref timeline);
        if (info.State == NowPlayingState.Playing) _tellPosition.Start(s_tellEvery);
        else _tellPosition.Stop();
    }

    private void HearMoves(bool hears)
    {
        if (_controls2 is null || hears == _hearsMoves) return;
        if (hears)
        {
            var moved = ComObjects.InterfaceOf<IPlaybackPositionChangeHandler>(_handler);
            long token;
            var hr = _controls2->AddPlaybackPositionChangeRequested(moved, &token);
            _ = ((IUnknown*)moved)->Release();
            if (hr < 0) return;
            _movedToken = token;
        }
        else
        {
            _ = _controls2->RemovePlaybackPositionChangeRequested(_movedToken);
        }
        _hearsMoves = hears;
    }

    /// <summary>The system's button <paramref name="button"/> was pressed. Any thread.</summary>
    internal void Pressed(int button)
    {
        var command = button switch
        {
            MediaControls.ButtonPlay => MediaCommands.Play,
            MediaControls.ButtonPause => MediaCommands.Pause,
            MediaControls.ButtonStop => MediaCommands.Stop,
            MediaControls.ButtonNext => MediaCommands.Next,
            MediaControls.ButtonPrevious => MediaCommands.Previous,
            _ => MediaCommands.None,
        };
        if (command != MediaCommands.None) Ask(command);
    }

    /// <summary>The user moved the position to <paramref name="ticks"/>. Any thread.</summary>
    internal void Moved(long ticks) => Ask(MediaCommands.Seek, TimeSpan.FromTicks(ticks));

    [GeneratedComClass]
    private sealed partial class Handler(WinNowPlaying playing) : IMediaButtonPressedHandler, IPlaybackPositionChangeHandler, IAgileObject
    {
        public int Invoke(void* sender, ISystemMediaTransportControlsButtonPressedEventArgs* args)
        {
            int button;
            if (args->GetButton(&button) >= 0) playing.Pressed(button);
            return Ole32.NOERROR;
        }

        public int Invoke(void* sender, IPlaybackPositionChangeRequestedEventArgs* args)
        {
            long position;
            if (args->GetRequestedPlaybackPosition(&position) >= 0) playing.Moved(position);
            return Ole32.NOERROR;
        }
    }
}

/// <summary>A media button was pressed (<c>TypedEventHandler&lt;SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("0557e996-7b23-5bae-aa81-ea0d671143a4")]
internal unsafe partial interface IMediaButtonPressedHandler
{
    [PreserveSig]
    int Invoke(void* sender, ISystemMediaTransportControlsButtonPressedEventArgs* args);
}

/// <summary>The user moved the position (<c>TypedEventHandler&lt;SystemMediaTransportControls, PlaybackPositionChangeRequestedEventArgs&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("44e34f15-bdc0-50a7-ace4-39e91fb753f1")]
internal unsafe partial interface IPlaybackPositionChangeHandler
{
    [PreserveSig]
    int Invoke(void* sender, IPlaybackPositionChangeRequestedEventArgs* args);
}
