using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// What sound can be played on (<see cref="IMedia.AudioOutputs"/>): the active render endpoints, the console role's
/// default first, and the watching of them.
/// </summary>
internal sealed unsafe partial class WinAudioDevices(Func<Dispatcher> dispatcher)
{
    private IMMDeviceEnumerator* _enumerator;
    private void* _client;
    private Action? _changed;
    private int _told;

    /// <summary>One came or went, or the default changed. Raised on the UI thread; watched for from the first handler on.</summary>
    public event Action? Changed
    {
        add
        {
            _changed += value;
            if (_changed is not null) Watch();
        }
        remove => _changed -= value;
    }

    /// <summary>The devices connected and turned on, the default first. Asks nothing.</summary>
    public static IReadOnlyList<AudioOutputDevice> Outputs
    {
        get
        {
            IMMDeviceEnumerator* enumerator = null;
            IMMDeviceCollection* devices = null;
            IMMDevice* first = null;
            try
            {
                enumerator = CreateEnumerator();
                var defaultId = enumerator->GetDefaultAudioEndpoint(CoreAudio.FlowRender, CoreAudio.RoleConsole, &first) >= 0 ? IdOf(first) : null;
                Com.ThrowIfFailed(enumerator->EnumAudioEndpoints(CoreAudio.FlowRender, CoreAudio.StateActive, &devices), "IMMDeviceEnumerator::EnumAudioEndpoints");
                uint count;
                Com.ThrowIfFailed(devices->GetCount(&count), "IMMDeviceCollection::GetCount");
                var outputs = new List<AudioOutputDevice>((int)count);
                for (var i = 0u; i < count; i++)
                {
                    IMMDevice* device = null;
                    if (devices->Item(i, &device) < 0) continue;
                    try
                    {
                        if (IdOf(device) is not { } id) continue;
                        var output = new AudioOutputDevice(id, NameOf(device) ?? id, id == defaultId);
                        if (output.IsDefault) outputs.Insert(0, output);
                        else outputs.Add(output);
                    }
                    finally
                    {
                        Com.Release(ref device);
                    }
                }
                return outputs;
            }
            finally
            {
                Com.Release(ref first);
                Com.Release(ref devices);
                Com.Release(ref enumerator);
            }
        }
    }

    /// <summary>The device enumerator, which the caller owns.</summary>
    public static IMMDeviceEnumerator* CreateEnumerator()
    {
        var clsid = CoreAudio.EnumeratorCLSID;
        var iid = IMMDeviceEnumerator.IID;
        IMMDeviceEnumerator* enumerator = null;
        Com.ThrowIfFailed(Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&enumerator), "CoCreateInstance(MMDeviceEnumerator)");
        return enumerator;
    }

    /// <summary>The run ends: the system tells of no more devices.</summary>
    public void Stop()
    {
        if (_enumerator is null) return;
        // Once it returned, no call runs.
        _ = _enumerator->UnregisterEndpointNotificationCallback(_client);
        _ = ((IUnknown*)_client)->Release();
        _client = null;
        Com.Release(ref _enumerator);
    }

    private void Watch()
    {
        if (_enumerator is not null) return;
        _enumerator = CreateEnumerator();
        _client = ComObjects.InterfaceOf<IMMNotificationClient>(new Listener(this));
        Com.ThrowIfFailed(_enumerator->RegisterEndpointNotificationCallback(_client), "IMMDeviceEnumerator::RegisterEndpointNotificationCallback");
    }

    // On a thread of the system's, several times for one change (a device plugged in is also the new default): told once.
    private void Tell()
    {
        if (Interlocked.Exchange(ref _told, 1) != 0) return;
        dispatcher().Post(() =>
        {
            Volatile.Write(ref _told, 0);
            if (_enumerator is not null) _changed?.Invoke();
        });
    }

    private static string? IdOf(IMMDevice* device)
    {
        char* id;
        if (device->GetId(&id) < 0) return null;
        try
        {
            return new string(id);
        }
        finally
        {
            Ole32.CoTaskMemFree(id);
        }
    }

    private static string? NameOf(IMMDevice* device)
    {
        IPropertyStore* properties = null;
        if (device->OpenPropertyStore(CoreAudio.StorageRead, &properties) < 0) return null;
        try
        {
            var key = CoreAudio.FriendlyName;
            Taskbar.PROPVARIANT value;
            if (properties->GetValue(&key, &value) < 0) return null;
            try
            {
                return value.vt == Taskbar.VT_LPWSTR && value.pwszVal is not null ? new string(value.pwszVal) : null;
            }
            finally
            {
                _ = Ole32.PropVariantClear(&value);
            }
        }
        finally
        {
            Com.Release(ref properties);
        }
    }

    [GeneratedComClass]
    private sealed partial class Listener(WinAudioDevices devices) : IMMNotificationClient, IAgileObject
    {
        public int OnDeviceStateChanged(char* id, uint state) => Told();

        public int OnDeviceAdded(char* id) => Told();

        public int OnDeviceRemoved(char* id) => Told();

        public int OnDefaultDeviceChanged(int flow, int role, char* id) =>
            flow == CoreAudio.FlowRender && role == CoreAudio.RoleConsole ? Told() : Ole32.NOERROR;

        // A name changed, or an enhancement: nothing the list tells apart is told by it alone.
        public int OnPropertyValueChanged(char* id, Taskbar.PROPERTYKEY key) => Ole32.NOERROR;

        private int Told()
        {
            devices.Tell();
            return Ole32.NOERROR;
        }
    }
}

/// <summary>
/// Sound the app makes (<see cref="IAudioOutput"/>) as a WASAPI stream in shared mode, forty milliseconds deep: a thread
/// of its own, scheduled as audio, asks the app for what the device has room for each time the device says it has.
/// </summary>
/// <remarks>
/// The system converts the app's format to the device's. A stream without a device chosen is made of the class of devices
/// that play (<see cref="CoreAudio.DefaultRender"/>), which the system moves to another default by itself; one on a device
/// ends with it.
/// </remarks>
internal sealed unsafe partial class WinAudioOutput : IAudioOutput
{
    // In 100-nanosecond units.
    private const long BufferDuration = 400_000;

    private readonly Dispatcher _dispatcher;
    private readonly AudioFill _fill;
    private readonly AudioOutputDevice? _device;
    private readonly Lock _gate = new();
    // Signaled by the device as it has room, and by the app as it starts, stops and closes.
    private readonly nint _signal;
    private readonly nint _opened;
    private readonly Thread _thread;
    private IAudioClient* _client;
    private IAudioRenderClient* _render;
    private uint _bufferFrames;
    private long _frames;
    private string? _notOpened;
    private volatile bool _playing;
    private volatile bool _closing;

    /// <exception cref="InvalidOperationException">There is no such device, or it can't be opened.</exception>
    public WinAudioOutput(Dispatcher dispatcher, AudioFormat format, AudioFill fill, AudioOutputDevice? device)
    {
        _dispatcher = dispatcher;
        _fill = fill;
        _device = device;
        Format = format;
        _signal = Kernel32.CreateEventW(null, 0, 0, null);
        _opened = Kernel32.CreateEventW(null, 1, 0, null);
        _thread = new Thread(Run) { IsBackground = true, Name = "Cis sound", Priority = ThreadPriority.Highest };
        _thread.Start();
        // A plain wait: .NET's would run other window messages meanwhile, as the UI thread is a single-threaded apartment.
        _ = Kernel32.WaitForSingleObjectEx(_opened, Kernel32.INFINITE, 0);
        _ = Kernel32.CloseHandle(_opened);
        if (_notOpened is null) return;
        _closing = true;
        _thread.Join();
        _ = Kernel32.CloseHandle(_signal);
        throw new InvalidOperationException(_notOpened);
    }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsPlaying => _playing;

    /// <inheritdoc/>
    public TimeSpan Filled => Format.TimeOf(Interlocked.Read(ref _frames));

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <inheritdoc/>
    public void Start()
    {
        CheckUsable();
        if (_playing || Error is not null) return;
        _playing = true;
        _ = Kernel32.SetEvent(_signal);
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        Pause();
    }

    public void Dispose()
    {
        if (_closing) return;
        _dispatcher.VerifyAccess();
        Pause();
        _closing = true;
        _ = Kernel32.SetEvent(_signal);
        _thread.Join();
        _ = Kernel32.CloseHandle(_signal);
    }

    private void Pause()
    {
        if (!_playing) return;
        // The app isn't asked once this has the gate.
        lock (_gate) _playing = false;
        _ = Kernel32.SetEvent(_signal);
    }

    // The stream's thread, on which everything of the device's is made, used and let go of.
    private void Run()
    {
        var com = SpellChecking.CoInitializeEx(null, SpellChecking.COINIT_MULTITHREADED) >= 0;
        nint task = 0;
        try
        {
            try
            {
                Open();
            }
            catch (WindowsException e)
            {
                _notOpened = _device is null ? $"There is nothing to play sound on, or it can't be opened: {e.Message}" : $"“{_device.Name}” isn't connected, or can't be opened: {e.Message}";
            }
            finally
            {
                _ = Kernel32.SetEvent(_opened);
            }
            if (_notOpened is not null) return;
            uint index = 0;
            task = CoreAudio.AvSetMmThreadCharacteristicsW("Pro Audio", &index);
            Play();
        }
        catch (Exception e)
        {
            WinPlatform.ReportFailure(e);
        }
        finally
        {
            if (task != 0) _ = CoreAudio.AvRevertMmThreadCharacteristics(task);
            Com.Release(ref _render);
            Com.Release(ref _client);
            if (com) SpellChecking.CoUninitialize();
        }
    }

    private void Open()
    {
        _client = _device is null ? ActivateDefault() : Activate(_device.Id);
        var format = new CoreAudio.WAVEFORMATEX
        {
            wFormatTag = CoreAudio.FormatIeeeFloat,
            nChannels = (ushort)Format.Channels,
            nSamplesPerSec = (uint)Format.SampleRate,
            nBlockAlign = (ushort)(Format.Channels * sizeof(float)),
            nAvgBytesPerSec = (uint)(Format.SampleRate * Format.Channels * sizeof(float)),
            wBitsPerSample = 32,
        };
        const uint Flags = CoreAudio.StreamEventCallback | CoreAudio.StreamAutoConvertPcm | CoreAudio.StreamDefaultQualityConversion;
        Com.ThrowIfFailed(_client->Initialize(CoreAudio.ShareModeShared, Flags, BufferDuration, 0, &format, null), "IAudioClient::Initialize");
        Com.ThrowIfFailed(_client->SetEventHandle(_signal), "IAudioClient::SetEventHandle");
        uint frames;
        Com.ThrowIfFailed(_client->GetBufferSize(&frames), "IAudioClient::GetBufferSize");
        _bufferFrames = frames;
        var iid = IAudioRenderClient.IID;
        IAudioRenderClient* render = null;
        Com.ThrowIfFailed(_client->GetService(&iid, (void**)&render), "IAudioClient::GetService(IAudioRenderClient)");
        _render = render;
    }

    private static IAudioClient* Activate(string id)
    {
        var enumerator = WinAudioDevices.CreateEnumerator();
        IMMDevice* device = null;
        try
        {
            fixed (char* text = id) Com.ThrowIfFailed(enumerator->GetDevice(text, &device), "IMMDeviceEnumerator::GetDevice");
            var iid = IAudioClient.IID;
            IAudioClient* client = null;
            Com.ThrowIfFailed(device->Activate(&iid, Ole32.CLSCTX_INPROC_SERVER, null, (void**)&client), "IMMDevice::Activate(IAudioClient)");
            return client;
        }
        finally
        {
            Com.Release(ref device);
            Com.Release(ref enumerator);
        }
    }

    private static IAudioClient* ActivateDefault()
    {
        using var activated = new ManualResetEventSlim();
        var completed = ComObjects.InterfaceOf<IActivateAudioInterfaceCompletionHandler>(new Activated(activated));
        IActivateAudioInterfaceAsyncOperation* operation = null;
        try
        {
            var iid = IAudioClient.IID;
            Com.ThrowIfFailed(CoreAudio.ActivateAudioInterfaceAsync(CoreAudio.DefaultRender, &iid, null, completed, &operation), "ActivateAudioInterfaceAsync");
            activated.Wait();
            int result;
            IUnknown* made = null;
            Com.ThrowIfFailed(operation->GetActivateResult(&result, (void**)&made), "IActivateAudioInterfaceAsyncOperation::GetActivateResult");
            if (result < 0 || made is null)
            {
                Com.Release(ref made);
                throw Com.Failure(result, "Activating the default audio device");
            }
            var client = Com.Query<IUnknown, IAudioClient>(made, iid);
            Com.Release(ref made);
            return client is not null ? client : throw Com.Failure(Ole32.E_NOINTERFACE, "Activating the default audio device");
        }
        finally
        {
            Com.Release(ref operation);
            _ = ((IUnknown*)completed)->Release();
        }
    }

    private void Play()
    {
        var running = false;
        while (true)
        {
            _ = Kernel32.WaitForSingleObjectEx(_signal, Kernel32.INFINITE, 0);
            if (_closing)
            {
                if (running) _ = _client->Stop();
                return;
            }
            var hr = 0;
            if (_playing)
            {
                hr = Fill();
                if (hr >= 0 && !running)
                {
                    hr = _client->Start();
                    running = true;
                }
            }
            else if (running)
            {
                hr = _client->Stop();
                running = false;
            }
            if (hr >= 0) continue;
            Ended(hr);
            return;
        }
    }

    // As much as the buffer has room for.
    private int Fill()
    {
        uint padding;
        var hr = _client->GetCurrentPadding(&padding);
        if (hr < 0) return hr;
        var frames = _bufferFrames - padding;
        if (frames == 0) return 0;
        lock (_gate)
        {
            if (!_playing) return 0;
            byte* data;
            hr = _render->GetBuffer(frames, &data);
            if (hr < 0) return hr;
            var samples = new Span<float>(data, (int)frames * Format.Channels);
            samples.Clear();
            _fill(samples);
            hr = _render->ReleaseBuffer(frames, 0);
            Interlocked.Add(ref _frames, frames);
            return hr;
        }
    }

    private void Ended(int hr)
    {
        var why = hr == CoreAudio.DeviceInvalidated ? $"{(_device is null ? "What the sound played on" : $"“{_device.Name}”")} went away." : Com.Failure(hr, "Playing the sound").Message;
        _dispatcher.Post(() =>
        {
            if (_closing || Error is not null) return;
            var played = _playing;
            Pause();
            Error = why;
            if (played) Stopped?.Invoke();
        });
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        _dispatcher.VerifyAccess();
    }

    [GeneratedComClass]
    private sealed partial class Activated(ManualResetEventSlim activated) : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation)
        {
            activated.Set();
            return Ole32.NOERROR;
        }
    }
}

/// <summary>
/// The microphone's samples (<see cref="IAudioInput"/>): a source reader over the console role's default capture device,
/// as a recording's (<see cref="WinAudioRecorder"/>), converting to the format asked; each read is answered on a thread of
/// Media Foundation's.
/// </summary>
internal sealed unsafe partial class WinAudioInput : IAudioInput
{
    private readonly Dispatcher _dispatcher;
    private readonly AudioHeard _heard;
    private readonly Lock _gate = new();
    private readonly MediaFoundationUse _foundation = new();
    private IMFSourceReader* _reader;
    private long _frames;
    private volatile bool _listening = true;
    private bool _disposed;

    /// <param name="openReader">Makes the reader with the attributes given, or gives 0 for the default microphone's.</param>
    /// <exception cref="InvalidOperationException">There is no microphone, or it can't be opened.</exception>
    public WinAudioInput(Dispatcher dispatcher, AudioFormat format, AudioHeard heard, Func<nint, nint> openReader)
    {
        _dispatcher = dispatcher;
        _heard = heard;
        Format = format;
        IMFAttributes* attributes = null;
        IMFMediaType* type = null;
        void* callback = null;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 1), "MFCreateAttributes");
            callback = ComObjects.InterfaceOf<ISourceReaderCallback>(new ReaderCallback(this));
            attributes->SetObject(MediaFoundation.SourceReaderAsyncCallback, callback);
            var reader = (IMFSourceReader*)openReader((nint)attributes);
            _reader = reader is not null ? reader : WinAudioRecorder.OpenMicrophone(attributes);
            _ = _reader->SetStreamSelection(MediaFoundation.AllStreams, 0);
            Com.ThrowIfFailed(_reader->SetStreamSelection(MediaFoundation.FirstAudioStream, 1), "IMFSourceReader::SetStreamSelection");
            type = CreateType(format);
            var hr = _reader->SetCurrentMediaType(MediaFoundation.FirstAudioStream, null, type);
            if (hr < 0) throw new InvalidOperationException($"The microphone's sound can't be converted to {format.SampleRate} Hz (0x{hr:X8}).");
            hr = ReadNext();
            if (hr < 0) throw new InvalidOperationException($"The microphone can't be read (0x{hr:X8}).");
        }
        catch (Exception e)
        {
            Close();
            if (e is WindowsException) throw new InvalidOperationException($"The microphone can't be opened: {e.Message}", e);
            throw;
        }
        finally
        {
            Com.Release(ref type);
            if (callback is not null) _ = ((IUnknown*)callback)->Release();
            Com.Release(ref attributes);
        }
    }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsListening => _listening;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    public void Dispose()
    {
        if (_disposed) return;
        _dispatcher.VerifyAccess();
        _disposed = true;
        Close();
    }

    // Once this has the gate, the app isn't told of samples any more. The reader goes outside it, as an answer may wait for it.
    private void Close()
    {
        lock (_gate) _listening = false;
        Com.Release(ref _reader);
        _foundation.Dispose();
    }

    private static IMFMediaType* CreateType(AudioFormat format)
    {
        IMFMediaType* type = null;
        Com.ThrowIfFailed(MediaFoundation.MFCreateMediaType(&type), "MFCreateMediaType");
        var attributes = type->Attributes;
        var frame = (uint)(format.Channels * sizeof(float));
        attributes->Set(MediaFoundation.MajorType, MediaFoundation.MediaTypeAudio);
        attributes->Set(MediaFoundation.Subtype, MediaFoundation.AudioFormatFloat);
        attributes->Set(MediaFoundation.AudioSamplesPerSecond, (uint)format.SampleRate);
        attributes->Set(MediaFoundation.AudioChannels, (uint)format.Channels);
        attributes->Set(MediaFoundation.AudioBitsPerSample, 32u);
        attributes->Set(MediaFoundation.AudioBlockAlignment, frame);
        attributes->Set(MediaFoundation.AudioAverageBytesPerSecond, (uint)format.SampleRate * frame);
        attributes->Set(MediaFoundation.AllSamplesIndependent, 1u);
        return type;
    }

    private int ReadNext() => _reader->ReadSample(MediaFoundation.FirstAudioStream, 0, null, null, null, null);

    // A read was answered (on Media Foundation's thread).
    private void ReadDone(int hr, uint flags, IMFSample* sample)
    {
        lock (_gate)
        {
            if (!_listening) return;
            if (hr >= 0 && (flags & MediaFoundation.ReaderFlagError) == 0 && (flags & MediaFoundation.ReaderFlagEndOfStream) == 0)
            {
                if (sample is not null) hr = Hear(sample);
                if (hr >= 0) hr = ReadNext();
                if (hr >= 0) return;
            }
            _listening = false;
        }
        var why = (flags & MediaFoundation.ReaderFlagEndOfStream) != 0 ? "The microphone went away." : $"The microphone couldn't be read (0x{hr:X8}).";
        _dispatcher.Post(() =>
        {
            if (_disposed) return;
            Close();
            Error = why;
            Stopped?.Invoke();
        });
    }

    private int Hear(IMFSample* sample)
    {
        IMFMediaBuffer* buffer = null;
        var hr = sample->ConvertToContiguousBuffer(&buffer);
        if (hr < 0) return hr;
        try
        {
            byte* data;
            uint length;
            hr = buffer->Lock(&data, null, &length);
            if (hr < 0) return hr;
            try
            {
                var frames = (int)(length / (uint)(Format.Channels * sizeof(float)));
                if (frames == 0) return 0;
                _heard(new ReadOnlySpan<float>(data, frames * Format.Channels), Format.TimeOf(_frames));
                _frames += frames;
                return 0;
            }
            finally
            {
                _ = buffer->Unlock();
            }
        }
        finally
        {
            Com.Release(ref buffer);
        }
    }

    [GeneratedComClass]
    private sealed partial class ReaderCallback(WinAudioInput input) : ISourceReaderCallback, IAgileObject
    {
        public int OnReadSample(int status, uint streamIndex, uint flags, long timestamp, void* sample)
        {
            input.ReadDone(status, flags, (IMFSample*)sample);
            return Ole32.NOERROR;
        }

        public int OnFlush(uint streamIndex) => Ole32.NOERROR;

        public int OnEvent(uint streamIndex, void* mediaEvent) => Ole32.NOERROR;
    }
}

/// <summary>Hears audio devices come, go and change (<c>IMMNotificationClient</c>), on a thread of the system's.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
internal unsafe partial interface IMMNotificationClient
{
    [PreserveSig]
    int OnDeviceStateChanged(char* id, uint state);

    [PreserveSig]
    int OnDeviceAdded(char* id);

    [PreserveSig]
    int OnDeviceRemoved(char* id);

    [PreserveSig]
    int OnDefaultDeviceChanged(int flow, int role, char* id);

    [PreserveSig]
    int OnPropertyValueChanged(char* id, Taskbar.PROPERTYKEY key);
}

/// <summary>Hears an audio interface made (<c>IActivateAudioInterfaceCompletionHandler</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
internal unsafe partial interface IActivateAudioInterfaceCompletionHandler
{
    [PreserveSig]
    int ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation);
}
