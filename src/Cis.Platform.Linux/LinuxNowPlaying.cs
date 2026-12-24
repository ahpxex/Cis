using System.Globalization;
using System.Text;
using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// What the app plays (<see cref="INowPlaying"/>) as an MPRIS player (<c>org.mpris.MediaPlayer2</c>) on the session bus,
/// which the desktops' media controls, their media keys and <c>playerctl</c> all go through: the app is on the bus as
/// one while something is shown, under <c>org.mpris.MediaPlayer2.</c> and its id.
/// </summary>
/// <remarks>
/// <para>
/// The connection is the player's own, opened with the first thing shown and closed once nothing is, which gives the
/// name up. A second instance of the app, whose name is taken, adds its process id, as the specification asks.
/// </para>
/// <para>
/// The desktop's processes read the cover from a file: a PNG in the user's cache folder, under a new name for each cover
/// as they remember pictures by their address, written off the UI thread and told of once whole, and removed once it
/// isn't shown.
/// </para>
/// </remarks>
internal sealed class LinuxNowPlaying : SystemNowPlaying, IDisposable
{
    public const string ObjectPath = "/org/mpris/MediaPlayer2";
    public const string RootInterface = "org.mpris.MediaPlayer2";
    public const string PlayerInterface = "org.mpris.MediaPlayer2.Player";

    /// <summary>How far the position may stray from where it should be by now before the players are told it was moved.</summary>
    private static readonly TimeSpan s_jump = TimeSpan.FromMilliseconds(500);

    private static readonly DBusInterfaceInfo s_root = new(RootInterface,
        methods: [new("Raise"), new("Quit")],
        properties:
        [
            new("CanQuit", "b"), new("CanRaise", "b"), new("HasTrackList", "b"), new("Identity", "s"), new("DesktopEntry", "s"),
            new("SupportedUriSchemes", "as"), new("SupportedMimeTypes", "as"),
        ]);

    private static readonly DBusInterfaceInfo s_player = new(PlayerInterface,
        methods:
        [
            new("Next"), new("Previous"), new("Pause"), new("PlayPause"), new("Stop"), new("Play"),
            new("Seek", [new("Offset", "x")]), new("SetPosition", [new("TrackId", "o"), new("Position", "x")]), new("OpenUri", [new("Uri", "s")]),
        ],
        signals: [new("Seeked", [new("Position", "x")])],
        properties:
        [
            new("PlaybackStatus", "s"), new("Rate", "d"), new("MinimumRate", "d"), new("MaximumRate", "d"), new("Volume", "d"),
            new("Metadata", "a{sv}"), new("Position", "x"),
            new("CanGoNext", "b"), new("CanGoPrevious", "b"), new("CanPlay", "b"), new("CanPause", "b"), new("CanSeek", "b"), new("CanControl", "b"),
        ]);

    private readonly LinuxPlatform _platform;
    private readonly string _coverFolder;
    // The connection the player is on, while something is shown; null while it is being opened, too.
    private DBusConnection? _connection;
    private bool _opening;
    private NowPlayingInfo? _shown;
    private MediaCommands _offered;
    private long _shownAt;
    private int _track;
    private Bitmap? _coverOf;
    private string? _cover;
    private int _covers;
    private bool _disposed;

    /// <param name="platform">The platform, for its buses.</param>
    /// <param name="cacheFolder">Where the covers go, in a folder of the app's (<see cref="XdgDirectories.CacheHome"/>).</param>
    public LinuxNowPlaying(LinuxPlatform platform, string cacheFolder)
        : base(platform.Dispatcher)
    {
        _platform = platform;
        _coverFolder = System.IO.Path.Join(cacheFolder, LinuxApp.Id, "now-playing");
    }

    /// <summary>
    /// The bus name for the app <paramref name="id"/>: its parts as they may stand in one (letters, digits, <c>_</c> and
    /// <c>-</c>, a digit not first), which for a reverse-DNS name is the id itself, as a Flatpak is let own.
    /// </summary>
    internal static string BusNameOf(string id)
    {
        var name = new StringBuilder(RootInterface);
        foreach (var part in id.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            name.Append('.');
            if (char.IsAsciiDigit(part[0])) name.Append('_');
            foreach (var c in part) name.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        }
        return name.ToString();
    }

    /// <inheritdoc/>
    protected override void Update(NowPlayingInfo? info, MediaCommands commands)
    {
        if (info is null)
        {
            _shown = null;
            _offered = MediaCommands.None;
            SetCover(null);
            Close();
            return;
        }
        var last = _shown;
        // Where the players take it to be: told if it is elsewhere, as nothing else says a position changed.
        var expected = last is null ? info.Position
            : last.State == NowPlayingState.Playing ? last.Position + (Dispatcher.Time.GetElapsedTime(_shownAt) * last.Rate)
            : last.Position;
        var sameTrack = last is not null && last.Title == info.Title && last.Artist == info.Artist && last.Album == info.Album && last.Duration == info.Duration;
        if (!sameTrack) _track++;
        _shown = info;
        _offered = commands;
        _shownAt = Dispatcher.Time.GetTimestamp();
        SetCover(info.Artwork);
        if (_connection is null)
        {
            if (!_opening) _ = OpenAsync();
            return;
        }
        EmitPlayer();
        if (sameTrack && (info.Position - expected).Duration() > s_jump) EmitSeeked(_connection, info.Position);
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (Info is not null) Show(null);
        _disposed = true;
    }

    private async Task OpenAsync()
    {
        _opening = true;
        DBusConnection? connection = null;
        try
        {
            connection = await _platform.ConnectSessionBusAsync().ConfigureAwait(true);
            connection.RegisterObject(ObjectPath, DBusObject.Of(new Root(), new Player(this)));
            var name = BusNameOf(LinuxApp.Id);
            if (await connection.RequestNameAsync(name).ConfigureAwait(true) != DBusRequestNameReply.PrimaryOwner)
                _ = await connection.RequestNameAsync(string.Create(CultureInfo.InvariantCulture, $"{name}.instance{Environment.ProcessId}")).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            connection?.Dispose();
            connection = null;
            if (!_disposed) Console.Error.WriteLine($"cis: What plays can't be shown by the desktop: {e.Message}");
        }
        _opening = false;
        if (_shown is null || _disposed)
        {
            connection?.Dispose();
            return;
        }
        _connection = connection;
        // What changed since the players could first read it.
        if (connection is not null) EmitPlayer();
    }

    private void Close()
    {
        _connection?.Dispose();
        _connection = null;
    }

    private void EmitPlayer()
    {
        if (_connection is not { IsConnected: true } connection) return;
        connection.EmitPropertiesChanged(ObjectPath, PlayerInterface,
        [
            new("PlaybackStatus", Value("PlaybackStatus")),
            new("Metadata", Value("Metadata")),
            new("Rate", Value("Rate")),
            new("MinimumRate", Value("MinimumRate")),
            new("MaximumRate", Value("MaximumRate")),
            new("CanGoNext", Value("CanGoNext")),
            new("CanGoPrevious", Value("CanGoPrevious")),
            new("CanPlay", Value("CanPlay")),
            new("CanPause", Value("CanPause")),
            new("CanSeek", Value("CanSeek")),
        ]);
    }

    private static void EmitSeeked(DBusConnection connection, TimeSpan position)
    {
        if (!connection.IsConnected) return;
        var signal = DBusMessageWriter.Signal(ObjectPath, PlayerInterface, "Seeked", "x");
        signal.WriteInt64(Microseconds(position));
        connection.Send(signal);
    }

    private string TrackId => string.Create(CultureInfo.InvariantCulture, $"{ObjectPath}/Track/{_track}");

    private static long Microseconds(TimeSpan time) => time.Ticks / TimeSpan.TicksPerMicrosecond;

    private static TimeSpan FromMicroseconds(long time) => TimeSpan.FromTicks(Math.Clamp(time, long.MinValue / 100, long.MaxValue / 100) * TimeSpan.TicksPerMicrosecond);

    /// <summary>The value of a property of the player's.</summary>
    private DBusValue Value(string property) => property switch
    {
        "PlaybackStatus" => DBusValue.String(_shown?.State switch
        {
            NowPlayingState.Playing => "Playing",
            NowPlayingState.Paused => "Paused",
            _ => "Stopped",
        }),
        // It plays at the app's rate, which a player can't change: the range is that rate.
        "Rate" or "MinimumRate" or "MaximumRate" => DBusValue.Double(_shown?.Rate ?? 1),
        "Volume" => DBusValue.Double(1),
        "Metadata" => Metadata(),
        "Position" => DBusValue.Int64(Microseconds(PositionNow)),
        "CanGoNext" => Can(MediaCommands.Next),
        "CanGoPrevious" => Can(MediaCommands.Previous),
        "CanPlay" => Can(MediaCommands.Play),
        "CanPause" => Can(MediaCommands.Pause),
        "CanSeek" => Can(MediaCommands.Seek),
        "CanControl" => DBusValue.Boolean(true),
        _ => throw new DBusException(DBusErrors.UnknownProperty, $"{PlayerInterface}.{property} has no value."),
    };

    private DBusValue Can(MediaCommands command) => DBusValue.Boolean((_offered & command) != 0);

    private DBusValue Metadata()
    {
        if (_shown is not { } shown) return DBusValue.Dictionary();
        var entries = new List<KeyValuePair<string, DBusValue>>
        {
            new("mpris:trackid", DBusValue.ObjectPath(TrackId)),
            new("xesam:title", DBusValue.String(shown.Title)),
        };
        if (shown.Artist.Length > 0) entries.Add(new("xesam:artist", DBusValue.StringArray(shown.Artist)));
        if (shown.Album.Length > 0) entries.Add(new("xesam:album", DBusValue.String(shown.Album)));
        if (shown.Duration is { } duration) entries.Add(new("mpris:length", DBusValue.Int64(Microseconds(duration))));
        if (_cover is { } cover) entries.Add(new("mpris:artUrl", DBusValue.String(new Uri(cover).AbsoluteUri)));
        return DBusValue.Dictionary([.. entries]);
    }

    // ---- the cover -------------------------------------------------------------------------------------------------

    private void SetCover(Bitmap? cover)
    {
        if (ReferenceEquals(cover, _coverOf)) return;
        _coverOf = cover;
        if (_cover is { } old) Delete(old);
        _cover = null;
        if (cover is not null) _ = WriteCoverAsync(cover, System.IO.Path.Join(_coverFolder, string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{++_covers}.png")), first: _covers == 1);
    }

    private async Task WriteCoverAsync(Bitmap cover, string path, bool first)
    {
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(_coverFolder);
                if (first) DeleteLeftCovers();
                File.WriteAllBytes(path, PngEncoder.Encode(cover));
            }).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Shown without its cover.
            return;
        }
        // Another is shown by now, or nothing.
        if (!ReferenceEquals(cover, _coverOf))
        {
            Delete(path);
            return;
        }
        _cover = path;
        EmitPlayer();
    }

    // Those of a run that ended without taking its own away: named by a process that is no more.
    private void DeleteLeftCovers()
    {
        foreach (var file in Directory.EnumerateFiles(_coverFolder, "*.png"))
        {
            if (int.TryParse(System.IO.Path.GetFileName(file).Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var process) && !Directory.Exists($"/proc/{process}"))
                Delete(file);
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The next run removes it.
        }
    }

    /// <summary>The app as a media player: nothing beyond its name, as its windows and files are the desktop's to open.</summary>
    private sealed class Root() : DBusInterface(s_root)
    {
        // Raise and Quit do nothing, as the specification asks where the player can't.
        public override bool HandleCall(DBusMethodCall call)
        {
            call.ReplyEmpty();
            return true;
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer) => writer.WriteValue(property.Name switch
        {
            "Identity" => DBusValue.String(LinuxApp.Name),
            "DesktopEntry" => DBusValue.String(LinuxApp.Id),
            "SupportedUriSchemes" or "SupportedMimeTypes" => DBusValue.StringArray(),
            _ => DBusValue.Boolean(false),
        });
    }

    private sealed class Player(LinuxNowPlaying playing) : DBusInterface(s_player)
    {
        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer) => writer.WriteValue(playing.Value(property.Name));

        public override bool HandleCall(DBusMethodCall call)
        {
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "Next":
                    playing.Ask(MediaCommands.Next);
                    break;
                case "Previous":
                    playing.Ask(MediaCommands.Previous);
                    break;
                case "Play":
                    playing.Ask(MediaCommands.Play);
                    break;
                case "Pause":
                    playing.Ask(MediaCommands.Pause);
                    break;
                case "PlayPause":
                    playing.AskToToggle();
                    break;
                case "Stop":
                    playing.Ask(MediaCommands.Stop);
                    break;
                case "Seek":
                    playing.AskToMove(FromMicroseconds(reader.ReadInt64()));
                    break;
                case "SetPosition":
                    // One about a track shown before, or out of the track, is ignored, as the specification asks.
                    var track = reader.ReadObjectPath();
                    var position = FromMicroseconds(reader.ReadInt64());
                    if (track == playing.TrackId && position >= TimeSpan.Zero && !(position > playing._shown?.Duration)) playing.Ask(MediaCommands.Seek, position);
                    break;
                case "OpenUri":
                    throw new DBusException(DBusErrors.NotSupported, "The app opens nothing for a media controller.");
                default:
                    return false;
            }
            call.ReplyEmpty();
            return true;
        }
    }
}
