using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// What the app plays (<see cref="INowPlaying"/>) in Control Center and on the lock screen, through MediaPlayer's
/// <c>MPNowPlayingInfoCenter</c>; its buttons, the keyboard's media keys and a headset's come back as the shared
/// <c>MPRemoteCommandCenter</c>'s commands, which are enabled as the app offers them.
/// </summary>
/// <remarks>
/// The system counts the position on from what it was told by the rate, so nothing is told as time goes by. The commands'
/// handlers are added with the first thing shown and removed when the run ends (<see cref="TakeDown"/>): an app that shows
/// nothing never becomes the one the media keys go to.
/// </remarks>
internal sealed unsafe class MacNowPlaying(MacPlatform platform) : SystemNowPlaying(platform.Dispatcher)
{
    // MPNowPlayingInfoCenter.h: MPNowPlayingPlaybackState.
    private const nint StatePlaying = 1;
    private const nint StatePaused = 2;
    private const nint StateStopped = 3;

    // MPRemoteCommand.h: MPRemoteCommandHandlerStatus.
    private const nint StatusSuccess = 0;
    private const nint StatusNoActionableItem = 110;

    /// <summary>How far the skip buttons some headsets have move.</summary>
    private static readonly TimeSpan s_skip = TimeSpan.FromSeconds(15);

    // The command center's properties, and what each asks for; the toggle asks for either.
    private static readonly (string Name, MediaCommands Command)[] s_commands =
    [
        ("playCommand", MediaCommands.Play),
        ("pauseCommand", MediaCommands.Pause),
        ("togglePlayPauseCommand", MediaCommands.Play | MediaCommands.Pause),
        ("stopCommand", MediaCommands.Stop),
        ("nextTrackCommand", MediaCommands.Next),
        ("previousTrackCommand", MediaCommands.Previous),
        ("changePlaybackPositionCommand", MediaCommands.Seek),
        ("skipForwardCommand", MediaCommands.Seek),
        ("skipBackwardCommand", MediaCommands.Seek),
    ];

    // The handlers' tokens, in the order of s_commands, while they are added.
    private nint[]? _targets;
    private Bitmap? _artworkShown;
    private nint _artwork;

    private static nint InfoCenter
    {
        get
        {
            _ = Frameworks.MediaPlayerHandle;
            return Msg.Send(ObjCRuntime.GetClass("MPNowPlayingInfoCenter"), Sel.Get("defaultCenter"));
        }
    }

    private static nint CommandCenter => Msg.Send(ObjCRuntime.GetClass("MPRemoteCommandCenter"), Sel.Get("sharedCommandCenter"));

    /// <inheritdoc/>
    protected override void Update(NowPlayingInfo? info, MediaCommands commands)
    {
        using var pool = AutoreleasePool.Push();
        var center = InfoCenter;
        if (info is null)
        {
            Msg.SendVoid(center, Sel.Get("setNowPlayingInfo:"), 0);
            Msg.SendVoid(center, Sel.Get("setPlaybackState:"), StateStopped);
            SetArtwork(null);
        }
        else
        {
            AddHandlers();
            Msg.SendVoid(center, Sel.Get("setNowPlayingInfo:"), Describe(info));
            Msg.SendVoid(center, Sel.Get("setPlaybackState:"), info.State switch
            {
                NowPlayingState.Playing => StatePlaying,
                NowPlayingState.Paused => StatePaused,
                _ => StateStopped,
            });
        }
        if (_targets is null) return;
        var remote = CommandCenter;
        foreach (var (name, command) in s_commands)
            Msg.SendVoid(Msg.Send(remote, Sel.Get(name)), Sel.Get("setEnabled:"), (commands & command) != 0);
    }

    /// <summary>Takes down what is shown and the commands' handlers, as the run ends.</summary>
    internal void TakeDown()
    {
        if (Info is not null) Show(null);
        if (_targets is not { } targets) return;
        _targets = null;
        using var pool = AutoreleasePool.Push();
        var remote = CommandCenter;
        for (var i = 0; i < targets.Length; i++)
        {
            Msg.SendVoid(Msg.Send(remote, Sel.Get(s_commands[i].Name)), Sel.Get("removeTarget:"), targets[i]);
            ObjCRuntime.objc_release(targets[i]);
        }
    }

    // The dictionary the info center takes, autoreleased.
    private nint Describe(NowPlayingInfo info)
    {
        var media = Frameworks.MediaPlayerHandle;
        var described = Msg.Send(ObjCRuntime.GetClass("NSMutableDictionary"), Sel.Get("dictionary"));
        Set("MPMediaItemPropertyTitle", NSString.Create(info.Title));
        if (info.Artist is { } artist) Set("MPMediaItemPropertyArtist", NSString.Create(artist));
        if (info.Album is { } album) Set("MPMediaItemPropertyAlbumTitle", NSString.Create(album));
        if (info.Duration is { } duration) Set("MPMediaItemPropertyPlaybackDuration", Number(duration.TotalSeconds));
        else Set("MPNowPlayingInfoPropertyIsLiveStream", Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithBool:"), true));
        Set("MPNowPlayingInfoPropertyElapsedPlaybackTime", Number(info.Position.TotalSeconds));
        Set("MPNowPlayingInfoPropertyPlaybackRate", Number(info.State == NowPlayingState.Playing ? info.Rate : 0));
        Set("MPNowPlayingInfoPropertyDefaultPlaybackRate", Number(1));
        SetArtwork(info.Artwork);
        if (_artwork != 0) Set("MPMediaItemPropertyArtwork", _artwork);
        return described;

        void Set(string key, nint value) =>
            Msg.SendVoid(described, Sel.Get("setObject:forKey:"), value, Frameworks.ReadPointerConstant(media, key));

        static nint Number(double value) => Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithDouble:"), value);
    }

    // The same picture shown again keeps the object made of it.
    private void SetArtwork(Bitmap? artwork)
    {
        if (ReferenceEquals(artwork, _artworkShown)) return;
        if (_artwork != 0) ObjCRuntime.objc_release(_artwork);
        _artwork = 0;
        _artworkShown = artwork;
        if (artwork is null) return;
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, CGSize, nint>)&ArtworkAsked, artwork);
        try
        {
            _artwork = Msg.Send(Msg.Send(ObjCRuntime.GetClass("MPMediaItemArtwork"), Sel.Get("alloc")), Sel.Get("initWithBoundsSize:requestHandler:"),
                new CGSize(artwork.Width, artwork.Height), block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
    }

    private void AddHandlers()
    {
        if (_targets is not null) return;
        _targets = new nint[s_commands.Length];
        var remote = CommandCenter;
        for (var i = 0; i < s_commands.Length; i++)
        {
            var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint>)&Commanded, new Handler(this, s_commands[i].Name));
            try
            {
                var command = Msg.Send(remote, Sel.Get(s_commands[i].Name));
                _targets[i] = ObjCRuntime.objc_retain(Msg.Send(command, Sel.Get("addTargetWithHandler:"), block));
            }
            finally
            {
                EscapingBlock.Release(block);
            }
        }
    }

    /// <summary>
    /// What the system's <paramref name="command"/> (a property of the command center) asks of the app. Any thread.
    /// <paramref name="position"/> is where it asks to go, or how far a skip goes, in seconds.
    /// </summary>
    internal void Handle(string command, double position = 0)
    {
        switch (command)
        {
            case "togglePlayPauseCommand":
                AskToToggle();
                break;
            case "changePlaybackPositionCommand":
                Ask(MediaCommands.Seek, TimeSpan.FromSeconds(position));
                break;
            case "skipForwardCommand" or "skipBackwardCommand":
                var by = position > 0 ? TimeSpan.FromSeconds(position) : s_skip;
                AskToMove(command == "skipForwardCommand" ? by : -by);
                break;
            default:
                foreach (var (name, asked) in s_commands)
                {
                    if (name == command) Ask(asked);
                }
                break;
        }
    }

    private sealed record Handler(MacNowPlaying Playing, string Command);

    [UnmanagedCallersOnly]
    private static nint Commanded(nint block, nint asked)
    {
        try
        {
            var handler = (Handler)EscapingBlock.GetTarget(block);
            if (handler.Playing._targets is null) return StatusNoActionableItem;
            var position = handler.Command switch
            {
                "changePlaybackPositionCommand" => Msg.SendDouble(asked, Sel.Get("positionTime")),
                "skipForwardCommand" or "skipBackwardCommand" => Msg.SendDouble(asked, Sel.Get("interval")),
                _ => 0,
            };
            handler.Playing.Handle(handler.Command, position);
            return StatusSuccess;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return StatusNoActionableItem;
        }
    }

    // Asked on a thread of the system's, for a size: it scales what it is given.
    [UnmanagedCallersOnly]
    private static nint ArtworkAsked(nint block, CGSize size)
    {
        try
        {
            return ObjCRuntime.objc_autorelease(Images.CreateNSImage((Bitmap)EscapingBlock.GetTarget(block), 1));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }
}
