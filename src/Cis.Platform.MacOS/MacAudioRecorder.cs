using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Records the default microphone into an MPEG-4 audio file (<see cref="IAudioRecorder"/>) with an
/// <c>AVAudioRecorder</c>: AAC, 44.1 kHz, mono, high quality; one recorder object per recording.
/// </summary>
/// <remarks>
/// <para>
/// The microphone's permission is checked before the recorder is made (<see cref="MacMedia.Authorize"/>): nothing here
/// asks the user. <see cref="Level"/> reads the recorder's meters, <see cref="Duration"/> its current time while it
/// records and what it had when paused or stopped.
/// </para>
/// <para>
/// The recorder tells its delegate of an encoding error, or of a recording that ended without being stopped (the
/// microphone went away), on the main thread; in posted work, if that recording is still the one made, it stops, its
/// file is removed, and the app is told. The delegate is cleared before a recording the app stops ends, so that end
/// isn't news, and the file is complete once <see cref="Stop"/> returns.
/// </para>
/// </remarks>
internal sealed unsafe class MacAudioRecorder : IAudioRecorder
{
    // CoreAudioBaseTypes.h: kAudioFormatMPEG4AAC = 'aac '.
    internal const uint FormatMpeg4Aac = 0x61616320;

    // AVAudioSettings.h: AVAudioQualityHigh.
    internal const nint QualityHigh = 0x60;

    internal const double SampleRate = 44_100;

    private static readonly Lazy<ObjCClass> s_delegateClass = new(RegisterDelegate);

    private readonly MacPlatform _platform;
    private readonly Func<PermissionKind, PermissionStatus> _readPermission;
    private nint _recorder;
    private nint _delegate;
    private TimeSpan _recorded;
    private bool _disposed;

    public MacAudioRecorder(MacPlatform platform, Func<PermissionKind, PermissionStatus> readPermission)
    {
        _platform = platform;
        _readPermission = readPermission;
    }

    /// <inheritdoc/>
    public RecorderState State { get; private set; }

    /// <inheritdoc/>
    public string? Path { get; private set; }

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public TimeSpan Duration => State == RecorderState.Recording && _recorder != 0
        ? TimeSpan.FromSeconds(Msg.SendDouble(_recorder, Sel.Get("currentTime")))
        : _recorded;

    /// <inheritdoc/>
    public AudioLevel Level
    {
        get
        {
            if (State != RecorderState.Recording || _recorder == 0) return AudioLevel.Silence;
            Msg.SendVoid(_recorder, Sel.Get("updateMeters"));
            return Meter(Msg.SendFloat(_recorder, Sel.Get("averagePowerForChannel:"), 0), Msg.SendFloat(_recorder, Sel.Get("peakPowerForChannel:"), 0));
        }
    }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Start(string path)
    {
        CheckUsable();
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A recording goes to a full path.", nameof(path));
        if (State != RecorderState.Stopped) throw new InvalidOperationException("The recorder is recording already.");
        // Before the recorder is made: making one is what makes the system ask.
        MacMedia.Authorize(_readPermission(PermissionKind.Microphone), PermissionKind.Microphone);

        using var pool = AutoreleasePool.Push();
        var avfAudio = Frameworks.AVFAudioHandle;
        var url = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(path));
        var number = ObjCRuntime.GetClass("NSNumber");
        var keys = stackalloc nint[]
        {
            Frameworks.ReadPointerConstant(avfAudio, "AVFormatIDKey"),
            Frameworks.ReadPointerConstant(avfAudio, "AVSampleRateKey"),
            Frameworks.ReadPointerConstant(avfAudio, "AVNumberOfChannelsKey"),
            Frameworks.ReadPointerConstant(avfAudio, "AVEncoderAudioQualityKey"),
        };
        var values = stackalloc nint[]
        {
            Msg.Send(number, Sel.Get("numberWithUnsignedInt:"), (nint)FormatMpeg4Aac),
            Msg.Send(number, Sel.Get("numberWithDouble:"), SampleRate),
            Msg.Send(number, Sel.Get("numberWithInt:"), 1),
            Msg.Send(number, Sel.Get("numberWithInt:"), QualityHigh),
        };
        var settings = Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionaryWithObjects:forKeys:count:"), values, (nint)keys, 4);
        nint error = 0;
        var recorder = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVAudioRecorder"), Sel.Get("alloc")), Sel.Get("initWithURL:settings:error:"), url, settings, &error);
        if (recorder == 0) throw new InvalidOperationException(MacMedia.Describe(error, "The system can't record into that file."));
        var @delegate = s_delegateClass.Value.CreateInstance(this);
        Msg.SendVoid(recorder, Sel.Get("setDelegate:"), @delegate);
        Msg.SendVoid(recorder, Sel.Get("setMeteringEnabled:"), true);
        if (!Msg.SendBool(recorder, Sel.Get("prepareToRecord")) || !Msg.SendBool(recorder, Sel.Get("record")))
        {
            Release(recorder, @delegate, delete: true);
            throw new InvalidOperationException("The system can't record: there is no microphone, or it is in use.");
        }
        _recorder = recorder;
        _delegate = @delegate;
        Path = path;
        Error = null;
        _recorded = TimeSpan.Zero;
        State = RecorderState.Recording;
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (State != RecorderState.Recording) return;
        _recorded = Duration;
        Msg.SendVoid(_recorder, Sel.Get("pause"));
        State = RecorderState.Paused;
    }

    /// <inheritdoc/>
    public void Resume()
    {
        CheckUsable();
        if (State != RecorderState.Paused) return;
        if (!Msg.SendBool(_recorder, Sel.Get("record")))
        {
            Fail("The system couldn't go on recording.");
            return;
        }
        State = RecorderState.Recording;
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        if (State == RecorderState.Stopped) return;
        _recorded = Duration;
        State = RecorderState.Stopped;
        var (recorder, @delegate) = (_recorder, _delegate);
        _recorder = _delegate = 0;
        // Its delegate goes first: the recording's end is the app's, not news to tell.
        Release(recorder, @delegate, delete: false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        if (State != RecorderState.Stopped) Stop();
        _disposed = true;
    }

    /// <summary>A meter's average and peak powers as a level, kept within silence and full scale.</summary>
    internal static AudioLevel Meter(float average, float peak) => new(Clamp(average), Clamp(peak));

    private static float Clamp(float decibels) => float.IsNaN(decibels) ? AudioLevel.Silence.Average : Math.Clamp(decibels, AudioLevel.Silence.Average, 0);

    // The recorder told its delegate the recording failed: handled in posted work, for the recording still made then.
    private void Told(nint recorder, string reason) => _platform.Dispatcher.Post(() =>
    {
        if (!_disposed && _recorder == recorder) Fail(reason);
    });

    // The recording failed on the system's side: it stops, its file goes, and the app is told.
    private void Fail(string reason)
    {
        if (State == RecorderState.Stopped) return;
        _recorded = Duration;
        State = RecorderState.Stopped;
        Error = reason;
        var (recorder, @delegate) = (_recorder, _delegate);
        _recorder = _delegate = 0;
        Release(recorder, @delegate, delete: true);
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed) Changed?.Invoke();
        });
    }

    private static void Release(nint recorder, nint @delegate, bool delete)
    {
        if (@delegate != 0)
        {
            Msg.SendVoid(recorder, Sel.Get("setDelegate:"), 0);
            s_delegateClass.Value.ClearPeer(@delegate);
            ObjCRuntime.objc_release(@delegate);
        }
        if (recorder == 0) return;
        Msg.SendVoid(recorder, Sel.Get("stop"));
        if (delete) _ = Msg.SendBool(recorder, Sel.Get("deleteRecording"));
        ObjCRuntime.objc_release(recorder);
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }

    // ---- the delegate -----------------------------------------------------------------------------------------

    /// <summary>The delegate's class, registered the first time it is needed; for tests, which register it without a device.</summary>
    internal static ObjCClass DelegateClass => s_delegateClass.Value;

    private static ObjCClass RegisterDelegate()
    {
        _ = Frameworks.AVFAudioHandle;
        // AVFAudio's code doesn't name AVAudioRecorderDelegate, so the runtime has no such protocol (macOS 26): the
        // recorder asks its delegate whether it responds to each method, never whether it adopts the protocol.
        return new ObjCClassBuilder("CisAudioRecorderDelegate", "NSObject")
            .AddProtocolIfPresent("AVAudioRecorderDelegate")
            .AddMethod("audioRecorderDidFinishRecording:successfully:", (nint)(delegate* unmanaged<nint, nint, nint, byte, void>)&DidFinish, "v@:@c")
            .AddMethod("audioRecorderEncodeErrorDidOccur:error:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&EncodeError, "v@:@@")
            .Register();
    }

    // A recording that ended without the app stopping it: the system's end, a failure.
    [UnmanagedCallersOnly]
    private static void DidFinish(nint self, nint cmd, nint recorder, byte successfully)
    {
        try
        {
            if (s_delegateClass.Value.GetPeer<MacAudioRecorder>(self) is not { _platform.Failed: false } peer) return;
            peer.Told(recorder, successfully != 0 ? "The recording ended on its own." : "The recording stopped: the microphone went away.");
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void EncodeError(nint self, nint cmd, nint recorder, nint error)
    {
        try
        {
            if (s_delegateClass.Value.GetPeer<MacAudioRecorder>(self) is not { _platform.Failed: false } peer) return;
            peer.Told(recorder, MacMedia.Describe(error, "The recording couldn't be encoded."));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
