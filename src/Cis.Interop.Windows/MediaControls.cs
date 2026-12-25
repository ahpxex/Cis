namespace Cis.Interop.Windows;

/// <summary>
/// What the system shows as playing, and its media keys, for a desktop window
/// (<c>Windows.Media.SystemMediaTransportControls</c>, windows.media.h and SystemMediaTransportControlsInterop.h). Slots
/// after <c>IInspectable</c>'s six as the headers order the methods.
/// </summary>
internal static class MediaControls
{
    public const string ControlsClass = "Windows.Media.SystemMediaTransportControls";

    public const string TimelineClass = "Windows.Media.SystemMediaTransportControlsTimelineProperties";

    public const string StreamReferenceClass = "Windows.Storage.Streams.RandomAccessStreamReference";

    // MediaPlaybackStatus.
    public const int StatusClosed = 0;
    public const int StatusStopped = 2;
    public const int StatusPlaying = 3;
    public const int StatusPaused = 4;

    /// <summary>MediaPlaybackType.Music: a title, an artist and an album.</summary>
    public const int TypeMusic = 1;

    // SystemMediaTransportControlsButton.
    public const int ButtonPlay = 0;
    public const int ButtonPause = 1;
    public const int ButtonStop = 2;
    public const int ButtonNext = 6;
    public const int ButtonPrevious = 7;
}

/// <summary>The controls of a desktop window (<c>ISystemMediaTransportControlsInterop</c>), the runtime class's factory.</summary>
internal unsafe struct ISystemMediaTransportControlsInterop
{
    public static readonly Guid IID = new(0xddb0472d, 0xc911, 0x4a1f, 0x86, 0xd9, 0xdc, 0x3d, 0x71, 0xa9, 0x5f, 0x5a);

    /// <summary>The controls of <paramref name="window"/>, a top-level one of this process, which the caller owns.</summary>
    public int GetForWindow(nint window, Guid* iid, void** controls) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsInterop*, nint, Guid*, void**, int>)Com.Slot(ref this, 6))(Com.This(ref this), window, iid, controls);
}

/// <summary>A window's media controls (<c>ISystemMediaTransportControls</c>).</summary>
internal unsafe struct ISystemMediaTransportControls
{
    public static readonly Guid IID = new(0x99fa3ff4, 0x1742, 0x42a6, 0x90, 0x2e, 0x08, 0x7d, 0x41, 0xf9, 0x65, 0xec);

    public int PutPlaybackStatus(int status) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, int, int>)Com.Slot(ref this, 7))(Com.This(ref this), status);

    /// <summary>What it shows, which the caller owns.</summary>
    public int GetDisplayUpdater(ISystemMediaTransportControlsDisplayUpdater** updater) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, ISystemMediaTransportControlsDisplayUpdater**, int>)Com.Slot(ref this, 8))(Com.This(ref this), updater);

    /// <summary>Whether the system shows them at all.</summary>
    public int PutIsEnabled(byte enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, byte, int>)Com.Slot(ref this, 11))(Com.This(ref this), enabled);

    public int PutIsPlayEnabled(byte enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, byte, int>)Com.Slot(ref this, 13))(Com.This(ref this), enabled);

    public int PutIsStopEnabled(byte enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, byte, int>)Com.Slot(ref this, 15))(Com.This(ref this), enabled);

    public int PutIsPauseEnabled(byte enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, byte, int>)Com.Slot(ref this, 17))(Com.This(ref this), enabled);

    public int PutIsPreviousEnabled(byte enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, byte, int>)Com.Slot(ref this, 25))(Com.This(ref this), enabled);

    public int PutIsNextEnabled(byte enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, byte, int>)Com.Slot(ref this, 27))(Com.This(ref this), enabled);

    /// <summary>Hears a button or key pressed (a <c>TypedEventHandler</c>), on a thread of the system's.</summary>
    public int AddButtonPressed(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, void*, long*, int>)Com.Slot(ref this, 32))(Com.This(ref this), handler, token);

    public int RemoveButtonPressed(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls*, long, int>)Com.Slot(ref this, 33))(Com.This(ref this), token);
}

/// <summary>Their position and rate (<c>ISystemMediaTransportControls2</c>).</summary>
internal unsafe struct ISystemMediaTransportControls2
{
    public static readonly Guid IID = new(0xea98d2f6, 0x7f3c, 0x4af2, 0xa5, 0x86, 0x72, 0x88, 0x98, 0x08, 0xef, 0xb1);

    public int PutPlaybackRate(double rate) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls2*, double, int>)Com.Slot(ref this, 11))(Com.This(ref this), rate);

    public int UpdateTimelineProperties(void* timeline) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls2*, void*, int>)Com.Slot(ref this, 12))(Com.This(ref this), timeline);

    /// <summary>Hears the user move the position, on a thread of the system's; without a handler the position can't be moved.</summary>
    public int AddPlaybackPositionChangeRequested(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls2*, void*, long*, int>)Com.Slot(ref this, 13))(Com.This(ref this), handler, token);

    public int RemovePlaybackPositionChangeRequested(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControls2*, long, int>)Com.Slot(ref this, 14))(Com.This(ref this), token);
}

/// <summary>What the controls show (<c>ISystemMediaTransportControlsDisplayUpdater</c>), once <see cref="Update"/> is called.</summary>
internal unsafe struct ISystemMediaTransportControlsDisplayUpdater
{
    public int PutType(int type) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsDisplayUpdater*, int, int>)Com.Slot(ref this, 7))(Com.This(ref this), type);

    /// <summary>The cover (an <c>IRandomAccessStreamReference</c>); null for none.</summary>
    public int PutThumbnail(void* stream) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsDisplayUpdater*, void*, int>)Com.Slot(ref this, 11))(Com.This(ref this), stream);

    /// <summary>A track's texts, which the caller owns.</summary>
    public int GetMusicProperties(IMusicDisplayProperties** properties) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsDisplayUpdater*, IMusicDisplayProperties**, int>)Com.Slot(ref this, 12))(Com.This(ref this), properties);

    public int ClearAll() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsDisplayUpdater*, int>)Com.Slot(ref this, 16))(Com.This(ref this));

    public int Update() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsDisplayUpdater*, int>)Com.Slot(ref this, 17))(Com.This(ref this));
}

/// <summary>A track's texts (<c>IMusicDisplayProperties</c>).</summary>
internal unsafe struct IMusicDisplayProperties
{
    public int PutTitle(nint text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMusicDisplayProperties*, nint, int>)Com.Slot(ref this, 7))(Com.This(ref this), text);

    public int PutArtist(nint text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMusicDisplayProperties*, nint, int>)Com.Slot(ref this, 11))(Com.This(ref this), text);
}

/// <summary>And its album (<c>IMusicDisplayProperties2</c>).</summary>
internal unsafe struct IMusicDisplayProperties2
{
    public static readonly Guid IID = new(0x00368462, 0x97d3, 0x44b9, 0xb0, 0x0f, 0x00, 0x8a, 0xfc, 0xef, 0xaf, 0x18);

    public int PutAlbumTitle(nint text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMusicDisplayProperties2*, nint, int>)Com.Slot(ref this, 7))(Com.This(ref this), text);
}

/// <summary>Where what plays is, in 100-nanosecond units (<c>ISystemMediaTransportControlsTimelineProperties</c>).</summary>
internal unsafe struct ISystemMediaTransportControlsTimelineProperties
{
    public static readonly Guid IID = new(0x5125316a, 0xc3a2, 0x475b, 0x85, 0x07, 0x93, 0x53, 0x4d, 0xc8, 0x8f, 0x15);

    public int PutStartTime(long time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsTimelineProperties*, long, int>)Com.Slot(ref this, 7))(Com.This(ref this), time);

    public int PutEndTime(long time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsTimelineProperties*, long, int>)Com.Slot(ref this, 9))(Com.This(ref this), time);

    public int PutMinSeekTime(long time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsTimelineProperties*, long, int>)Com.Slot(ref this, 11))(Com.This(ref this), time);

    public int PutMaxSeekTime(long time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsTimelineProperties*, long, int>)Com.Slot(ref this, 13))(Com.This(ref this), time);

    public int PutPosition(long time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsTimelineProperties*, long, int>)Com.Slot(ref this, 15))(Com.This(ref this), time);
}

/// <summary>A button pressed (<c>ISystemMediaTransportControlsButtonPressedEventArgs</c>).</summary>
internal unsafe struct ISystemMediaTransportControlsButtonPressedEventArgs
{
    public int GetButton(int* button) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISystemMediaTransportControlsButtonPressedEventArgs*, int*, int>)Com.Slot(ref this, 6))(Com.This(ref this), button);
}

/// <summary>A position asked for (<c>IPlaybackPositionChangeRequestedEventArgs</c>).</summary>
internal unsafe struct IPlaybackPositionChangeRequestedEventArgs
{
    public int GetRequestedPlaybackPosition(long* time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPlaybackPositionChangeRequestedEventArgs*, long*, int>)Com.Slot(ref this, 6))(Com.This(ref this), time);
}

/// <summary>Makes references to streams (<c>IRandomAccessStreamReferenceStatics</c>).</summary>
internal unsafe struct IRandomAccessStreamReferenceStatics
{
    public static readonly Guid IID = new(0x857309dc, 0x3fbf, 0x4e7d, 0x98, 0x6f, 0xef, 0x3b, 0x1a, 0x07, 0xa9, 0x64);

    /// <summary>A reference to <paramref name="stream"/>, which it holds; the caller owns it.</summary>
    public int CreateFromStream(void* stream, void** reference) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IRandomAccessStreamReferenceStatics*, void*, void**, int>)Com.Slot(ref this, 8))(Com.This(ref this), stream, reference);
}
