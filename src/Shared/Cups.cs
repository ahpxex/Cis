using System.Runtime.InteropServices;

namespace Cis.Platform.Printing;

/// <summary>
/// The printing system macOS and the Linux desktops share, through its client library (<c>cups.h</c>, version 2 of the
/// interface): the functions the printers and the jobs sent to them need. The library's name differs, and a Linux without
/// it prints nothing, so they are looked up in the library loaded.
/// </summary>
/// <remarks>
/// Every call talks to the scheduler and waits for its answer, so none is made on the UI thread. The library keeps its
/// connection, its server and its last error for each thread: a job's calls are made on one.
/// </remarks>
internal sealed unsafe class Cups
{
    // cups.h: cups_printer_e, the bits of an option printer-type.
    public const uint PrinterDuplex = 0x0010;
    public const uint PrinterFax = 0x40000;
    public const uint PrinterScanner = 0x2000000;

    /// <summary>http.h, <c>HTTP_STATUS_CONTINUE</c>: the scheduler takes (more of) the document.</summary>
    public const int HttpContinue = 100;

    /// <summary>ipp.h, <c>IPP_STATUS_ERROR_BAD_REQUEST</c>: the first of the statuses that are errors.</summary>
    public const int IppFirstError = 0x0400;

    private readonly delegate* unmanaged<nint, Destination**, int> _getDests;
    private readonly delegate* unmanaged<int, Destination*, void> _freeDests;
    private readonly delegate* unmanaged<nint, byte*, byte*, Destination*> _getNamedDest;
    private readonly delegate* unmanaged<byte*, byte*, int, Option**, int> _addOption;
    private readonly delegate* unmanaged<int, Option*, void> _freeOptions;
    private readonly delegate* unmanaged<nint, byte*, byte*, int, Option*, int> _createJob;
    private readonly delegate* unmanaged<nint, byte*, int, byte*, byte*, int, int> _startDocument;
    private readonly delegate* unmanaged<nint, byte*, nuint, int> _writeRequestData;
    private readonly delegate* unmanaged<nint, byte*, int> _finishDocument;
    private readonly delegate* unmanaged<nint, byte*, int, int, int> _cancelJob;
    private readonly delegate* unmanaged<byte*> _lastErrorString;
    private readonly delegate* unmanaged<byte*, void> _setServer;
    private readonly delegate* unmanaged<delegate* unmanaged<byte*, nint, byte*, byte*, nint, byte*>, nint, void> _setPasswordCallback;

    private Cups(nint library)
    {
        _getDests = (delegate* unmanaged<nint, Destination**, int>)NativeLibrary.GetExport(library, "cupsGetDests2");
        _freeDests = (delegate* unmanaged<int, Destination*, void>)NativeLibrary.GetExport(library, "cupsFreeDests");
        _getNamedDest = (delegate* unmanaged<nint, byte*, byte*, Destination*>)NativeLibrary.GetExport(library, "cupsGetNamedDest");
        _addOption = (delegate* unmanaged<byte*, byte*, int, Option**, int>)NativeLibrary.GetExport(library, "cupsAddOption");
        _freeOptions = (delegate* unmanaged<int, Option*, void>)NativeLibrary.GetExport(library, "cupsFreeOptions");
        _createJob = (delegate* unmanaged<nint, byte*, byte*, int, Option*, int>)NativeLibrary.GetExport(library, "cupsCreateJob");
        _startDocument = (delegate* unmanaged<nint, byte*, int, byte*, byte*, int, int>)NativeLibrary.GetExport(library, "cupsStartDocument");
        _writeRequestData = (delegate* unmanaged<nint, byte*, nuint, int>)NativeLibrary.GetExport(library, "cupsWriteRequestData");
        _finishDocument = (delegate* unmanaged<nint, byte*, int>)NativeLibrary.GetExport(library, "cupsFinishDocument");
        _cancelJob = (delegate* unmanaged<nint, byte*, int, int, int>)NativeLibrary.GetExport(library, "cupsCancelJob2");
        _lastErrorString = (delegate* unmanaged<byte*>)NativeLibrary.GetExport(library, "cupsLastErrorString");
        _setServer = (delegate* unmanaged<byte*, void>)NativeLibrary.GetExport(library, "cupsSetServer");
        _setPasswordCallback = (delegate* unmanaged<delegate* unmanaged<byte*, nint, byte*, byte*, nint, byte*>, nint, void>)NativeLibrary.GetExport(library, "cupsSetPasswordCB2");
    }

    /// <summary>The library <paramref name="name"/>, which stays loaded; null where it isn't installed, or is another version.</summary>
    public static Cups? Load(string name)
    {
        if (!NativeLibrary.TryLoad(name, out var library)) return null;
        try
        {
            return new Cups(library);
        }
        catch (EntryPointNotFoundException)
        {
            NativeLibrary.Free(library);
            return null;
        }
    }

    /// <summary>A name and its value (<c>cups_option_t</c>), UTF-8.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Option
    {
        public byte* Name;
        public byte* Value;
    }

    /// <summary>A printer, or a set of options kept for one under a name (<c>cups_dest_t</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Destination
    {
        public byte* Name;
        public byte* Instance;
        public int IsDefault;
        public int OptionCount;
        public Option* Options;

        /// <summary>The value of the option <paramref name="name"/>; null where there is none.</summary>
        public readonly string? Value(string name)
        {
            for (var i = 0; i < OptionCount; i++)
            {
                if (Marshal.PtrToStringUTF8((nint)Options[i].Name) == name) return Marshal.PtrToStringUTF8((nint)Options[i].Value);
            }
            return null;
        }
    }

    /// <summary>
    /// Has the calling thread's calls go to the scheduler <paramref name="server"/> names (a host, or a socket's path;
    /// null for the computer's own), and fail where it wants a password: unset, the library asks for one on the terminal.
    /// </summary>
    public void Connect(string? server)
    {
        if (server is not null)
        {
            fixed (byte* name = Utf8(server)) _setServer(name);
        }
        _setPasswordCallback(&NoPassword, 0);
    }

    [UnmanagedCallersOnly]
    private static byte* NoPassword(byte* prompt, nint http, byte* method, byte* resource, nint data) => null;

    /// <summary>The printers, <paramref name="count"/> in a block the caller frees (<see cref="FreeDestinations"/>).</summary>
    public Destination* GetDestinations(out int count)
    {
        Destination* destinations = null;
        count = _getDests(0, &destinations);
        return destinations;
    }

    public void FreeDestinations(int count, Destination* destinations) => _freeDests(count, destinations);

    /// <summary>The printer <paramref name="name"/> (the default one for null), a block of one the caller frees; null for none.</summary>
    public Destination* GetDestination(string? name, string? instance)
    {
        fixed (byte* named = Utf8(name))
        fixed (byte* kept = Utf8(instance))
        {
            return _getNamedDest(0, named, kept);
        }
    }

    /// <summary>Adds an option to the <paramref name="count"/> at <paramref name="options"/>, or sets it if it is there; how many there are then.</summary>
    public int AddOption(string name, string value, int count, Option** options)
    {
        fixed (byte* named = Utf8(name))
        fixed (byte* given = Utf8(value))
        {
            return _addOption(named, given, count, options);
        }
    }

    /// <summary>As the other, from an option there is.</summary>
    public int AddOption(Option option, int count, Option** options) => _addOption(option.Name, option.Value, count, options);

    public void FreeOptions(int count, Option* options) => _freeOptions(count, options);

    /// <summary>Makes a job on the printer <paramref name="name"/>, which waits for its document; its number, or 0 where it failed.</summary>
    public int CreateJob(byte* name, string title, int count, Option* options)
    {
        fixed (byte* titled = Utf8(title)) return _createJob(0, name, titled, count, options);
    }

    /// <summary>Sends <paramref name="document"/>, a PDF, as all of the job <paramref name="job"/>; whether the scheduler took it.</summary>
    public bool SendDocument(byte* name, int job, string title, ReadOnlySpan<byte> document)
    {
        const int Chunk = 64 * 1024;
        fixed (byte* titled = Utf8(title))
        fixed (byte* format = "application/pdf"u8)
        fixed (byte* bytes = document)
        {
            var status = _startDocument(0, name, job, titled, format, 1);
            for (var sent = 0; sent < document.Length && status == HttpContinue; sent += Chunk)
            {
                status = _writeRequestData(0, bytes + sent, (nuint)Math.Min(Chunk, document.Length - sent));
            }
            return status == HttpContinue && _finishDocument(0, name) < IppFirstError;
        }
    }

    /// <summary>Takes back the job <paramref name="job"/>, as if it hadn't been made.</summary>
    public void CancelJob(byte* name, int job) => _ = _cancelJob(0, name, job, 1);

    /// <summary>Why the calling thread's last call failed, as the library or the scheduler says it.</summary>
    public string LastError => Marshal.PtrToStringUTF8((nint)_lastErrorString()) is { Length: > 0 } reason ? reason : "The printing system gave no reason.";

    /// <summary>The string's bytes with a zero after them; null for null, which <c>fixed</c> makes a null pointer.</summary>
    private static byte[]? Utf8(string? text) => text is null ? null : [.. System.Text.Encoding.UTF8.GetBytes(text), 0];
}
