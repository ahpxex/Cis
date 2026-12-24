namespace Cis.Interop.Windows;

/// <summary>
/// The system reading text into sound (<c>Windows.Media.SpeechSynthesis</c>, windows.media.speechsynthesis.h) and the
/// times of its words (<c>Windows.Media.Core</c>'s timed metadata). Slots after <c>IInspectable</c>'s six as the headers
/// order the methods.
/// </summary>
internal static class SpeechSynthesis
{
    public const string SynthesizerClass = "Windows.Media.SpeechSynthesis.SpeechSynthesizer";

    /// <summary>TimedMetadataKind.Speech: a track whose cues are the words read.</summary>
    public const int KindSpeech = 7;
}

/// <summary>Reads text (<c>ISpeechSynthesizer</c>).</summary>
internal unsafe struct ISpeechSynthesizer
{
    public static readonly Guid IID = new(0xce9f7c76, 0x97f4, 0x4ced, 0xad, 0x68, 0xd5, 0x1c, 0x45, 0x8e, 0x45, 0xc6);

    /// <summary>Reads <paramref name="text"/> into a stream (a WAV file's bytes), which the operation gives; the caller owns the operation.</summary>
    public int SynthesizeTextToStreamAsync(nint text, IAsyncOperationOfObject** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechSynthesizer*, nint, IAsyncOperationOfObject**, int>)Com.Slot(ref this, 6))(Com.This(ref this), text, operation);

    public int PutVoice(void* voice) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechSynthesizer*, void*, int>)Com.Slot(ref this, 8))(Com.This(ref this), voice);
}

/// <summary>Its options (<c>ISpeechSynthesizer2</c>).</summary>
internal unsafe struct ISpeechSynthesizer2
{
    public static readonly Guid IID = new(0xa7c5ecb2, 0x4339, 0x4d6a, 0xbb, 0xf8, 0xc7, 0xa4, 0xf1, 0x54, 0x4c, 0x2e);

    /// <summary>They are the synthesizer's; the caller owns the reference.</summary>
    public int GetOptions(ISpeechSynthesizerOptions** options) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechSynthesizer2*, ISpeechSynthesizerOptions**, int>)Com.Slot(ref this, 6))(Com.This(ref this), options);
}

/// <summary>What the stream has besides the sound (<c>ISpeechSynthesizerOptions</c>).</summary>
internal unsafe struct ISpeechSynthesizerOptions
{
    public int PutIncludeWordBoundaryMetadata(byte include) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechSynthesizerOptions*, byte, int>)Com.Slot(ref this, 7))(Com.This(ref this), include);
}

/// <summary>How it reads (<c>ISpeechSynthesizerOptions2</c>, Windows 10 1709 on).</summary>
internal unsafe struct ISpeechSynthesizerOptions2
{
    public static readonly Guid IID = new(0x1cbef60e, 0x119c, 0x4bed, 0xb1, 0x18, 0xd2, 0x50, 0xc3, 0xa2, 0x57, 0x93);

    /// <summary>From 0 to 1.</summary>
    public int PutAudioVolume(double volume) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechSynthesizerOptions2*, double, int>)Com.Slot(ref this, 7))(Com.This(ref this), volume);

    /// <summary>From 0.5 to 6 times the voice's speed.</summary>
    public int PutSpeakingRate(double rate) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechSynthesizerOptions2*, double, int>)Com.Slot(ref this, 9))(Com.This(ref this), rate);

    /// <summary>From 0 to 2, 1 the voice's own.</summary>
    public int PutAudioPitch(double pitch) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechSynthesizerOptions2*, double, int>)Com.Slot(ref this, 11))(Com.This(ref this), pitch);
}

/// <summary>The voices installed (<c>IInstalledVoicesStatic</c>).</summary>
internal unsafe struct IInstalledVoicesStatic
{
    public static readonly Guid IID = new(0x7d526ecc, 0x7533, 0x4c3f, 0x85, 0xbe, 0x88, 0x8c, 0x2b, 0xae, 0xeb, 0xdc);

    public int GetAllVoices(IVectorView** voices) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IInstalledVoicesStatic*, IVectorView**, int>)Com.Slot(ref this, 6))(Com.This(ref this), voices);

    public int GetDefaultVoice(IVoiceInformation** voice) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IInstalledVoicesStatic*, IVoiceInformation**, int>)Com.Slot(ref this, 7))(Com.This(ref this), voice);
}

/// <summary>A voice (<c>IVoiceInformation</c>), its texts the caller's to delete.</summary>
internal unsafe struct IVoiceInformation
{
    public int GetDisplayName(nint* text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IVoiceInformation*, nint*, int>)Com.Slot(ref this, 6))(Com.This(ref this), text);

    public int GetId(nint* text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IVoiceInformation*, nint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), text);

    public int GetLanguage(nint* text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IVoiceInformation*, nint*, int>)Com.Slot(ref this, 8))(Com.This(ref this), text);
}

/// <summary>An operation giving an object (<c>IAsyncOperation&lt;T&gt;</c>).</summary>
internal unsafe struct IAsyncOperationOfObject
{
    /// <summary>Hears it end, at once if it did already.</summary>
    public int PutCompleted(void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfObject*, void*, int>)Com.Slot(ref this, 6))(Com.This(ref this), handler);

    /// <summary>What it gave, which the caller owns; the failure where it failed.</summary>
    public int GetResults(void** result) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfObject*, void**, int>)Com.Slot(ref this, 8))(Com.This(ref this), result);
}

/// <summary>A stream's tracks of cues (<c>ITimedMetadataTrackProvider</c>).</summary>
internal unsafe struct ITimedMetadataTrackProvider
{
    public static readonly Guid IID = new(0x3b7f2024, 0xf74e, 0x4ade, 0x93, 0xc5, 0x21, 0x9d, 0xa0, 0x5b, 0x68, 0x56);

    public int GetTimedMetadataTracks(IVectorView** tracks) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITimedMetadataTrackProvider*, IVectorView**, int>)Com.Slot(ref this, 6))(Com.This(ref this), tracks);
}

/// <summary>A track of cues (<c>ITimedMetadataTrack</c>).</summary>
internal unsafe struct ITimedMetadataTrack
{
    public int GetCues(IVectorView** cues) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITimedMetadataTrack*, IVectorView**, int>)Com.Slot(ref this, 12))(Com.This(ref this), cues);

    public int GetTimedMetadataKind(int* kind) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITimedMetadataTrack*, int*, int>)Com.Slot(ref this, 14))(Com.This(ref this), kind);
}

/// <summary>A cue (<c>IMediaCue</c>), its time in 100-nanosecond units.</summary>
internal unsafe struct IMediaCue
{
    public int GetStartTime(long* time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IMediaCue*, long*, int>)Com.Slot(ref this, 7))(Com.This(ref this), time);
}

/// <summary>A cue of a piece of the text read (<c>ISpeechCue</c>), by where it starts and ends there.</summary>
internal unsafe struct ISpeechCue
{
    public static readonly Guid IID = new(0xaee254dc, 0x1725, 0x4bad, 0x80, 0x43, 0xa9, 0x84, 0x99, 0xb0, 0x17, 0xa2);

    public int GetStartPositionInInput(IReferenceOfInt** position) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechCue*, IReferenceOfInt**, int>)Com.Slot(ref this, 8))(Com.This(ref this), position);

    public int GetEndPositionInInput(IReferenceOfInt** position) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ISpeechCue*, IReferenceOfInt**, int>)Com.Slot(ref this, 10))(Com.This(ref this), position);
}

/// <summary>A number that may be missing, then null (<c>IReference&lt;Int32&gt;</c>).</summary>
internal unsafe struct IReferenceOfInt
{
    public int GetValue(int* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IReferenceOfInt*, int*, int>)Com.Slot(ref this, 6))(Com.This(ref this), value);
}
