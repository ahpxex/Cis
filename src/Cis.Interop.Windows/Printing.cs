using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Printing: the system's print dialog (<c>PrintDlgW</c>, commdlg.h), the printer settings it answers with
/// (<c>DEVMODEW</c> and <c>DEVNAMES</c> in movable memory), the print schema's conversion of those settings to a print
/// ticket (prntvpt.h), and the print job a document is sent to as a package of pages (DocumentTarget.h), which
/// Direct2D's print control writes.
/// </summary>
internal static unsafe partial class Printing
{
    /// <summary>
    /// Shows the print dialog <paramref name="dialog"/> describes, modal to its owner, until the user answers; nonzero
    /// where they chose to print, zero where they cancelled or it failed (<see cref="CommDlgExtendedError"/> says which).
    /// </summary>
    [LibraryImport("comdlg32.dll")]
    public static partial int PrintDlgW(PRINTDLGW* dialog);

    // commdlg.h: PRINTDLG's Flags.
    public const uint PD_PAGENUMS = 0x00000002;
    public const uint PD_NOSELECTION = 0x00000004;
    public const uint PD_NOWARNING = 0x00000080;
    public const uint PD_RETURNDC = 0x00000100;
    public const uint PD_ENABLEPRINTHOOK = 0x00001000;
    public const uint PD_USEDEVMODECOPIESANDCOLLATE = 0x00040000;
    public const uint PD_HIDEPRINTTOFILE = 0x00100000;

    /// <summary>No printer is installed: the dialog has none to show (<c>PDERR_NODEFAULTPRN</c>, <see cref="CommDlgExtendedError"/>).</summary>
    public const int PDERR_NODEFAULTPRN = 0x1008;

    // wingdi.h: DEVMODEW's fields, as byte offsets from its start, and the flags saying which it sets.
    public const int DevModeSpecVersionOffset = 64;
    public const int DevModeSizeOffset = 68;
    public const int DevModeDriverExtraOffset = 70;
    public const int DevModeFieldsOffset = 72;
    public const int DevModeOrientationOffset = 76;
    public const int DevModeCopiesOffset = 86;
    public const int DevModeDuplexOffset = 94;
    public const int DevModeCollateOffset = 100;
    public const uint DM_ORIENTATION = 0x00000001;
    public const uint DM_COPIES = 0x00000100;
    public const uint DM_DUPLEX = 0x00001000;
    public const uint DM_COLLATE = 0x00008000;
    public const short DMORIENT_PORTRAIT = 1;
    public const short DMORIENT_LANDSCAPE = 2;
    public const short DMDUP_SIMPLEX = 1;
    public const short DMDUP_VERTICAL = 2;
    public const short DMDUP_HORIZONTAL = 3;
    public const short DMCOLLATE_TRUE = 1;

    /// <summary>The size of <c>DEVMODEW</c> without the driver's own bytes (its <c>dmSize</c>).</summary>
    public const ushort DevModeSize = 220;

    /// <summary>The version of <c>DEVMODEW</c> its fields are (<c>DM_SPECVERSION</c>).</summary>
    public const ushort DM_SPECVERSION = 0x0401;

    // wingdi.h: GetDeviceCaps's indexes.
    public const int HORZRES = 8;
    public const int VERTRES = 10;
    public const int LOGPIXELSX = 88;
    public const int LOGPIXELSY = 90;
    public const int PHYSICALWIDTH = 110;
    public const int PHYSICALHEIGHT = 111;
    public const int PHYSICALOFFSETX = 112;
    public const int PHYSICALOFFSETY = 113;

    [LibraryImport("gdi32.dll")]
    public static partial int GetDeviceCaps(nint hdc, int index);

    /// <summary>
    /// An information context for printer <paramref name="device"/> (driver <c>"WINSPOOL"</c>) with the settings
    /// <paramref name="devMode"/> holds: what its paper and margins are, nothing drawn; 0 where it can't be made. The
    /// caller deletes it (<see cref="Gdi32.DeleteDC"/>).
    /// </summary>
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateICW(string driver, string device, string? port, void* devMode);

    /// <summary>
    /// The user's default printer's name into <paramref name="name"/> (<paramref name="length"/> characters, set to
    /// what it takes); 0 where there is none or it didn't fit.
    /// </summary>
    [LibraryImport("winspool.drv")]
    public static partial int GetDefaultPrinterW(char* name, uint* length);

    // winspool.h: EnumPrinters's flags.
    public const uint PRINTER_ENUM_LOCAL = 0x00000002;
    public const uint PRINTER_ENUM_CONNECTIONS = 0x00000004;

    /// <summary>
    /// The printers of the kinds <paramref name="flags"/> say into <paramref name="printers"/>, at <paramref name="level"/>
    /// 4 as <see cref="PRINTER_INFO_4W"/>, which the computer knows without asking them; <paramref name="needed"/> is the
    /// bytes they take. Zero where they didn't fit.
    /// </summary>
    [LibraryImport("winspool.drv")]
    public static partial int EnumPrintersW(uint flags, char* name, uint level, byte* printers, uint size, uint* needed, uint* returned);

    /// <summary>What a printer can do: for <see cref="DC_DUPLEX"/>, 1 where it prints both sides; -1 where it can't be asked.</summary>
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DeviceCapabilitiesW(string device, string? port, ushort capability, char* output, void* devMode);

    // wingdi.h
    public const ushort DC_DUPLEX = 7;

    /// <summary>Opens printer <paramref name="name"/> for reading its settings; the caller closes it. Nonzero where it opened.</summary>
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int OpenPrinterW(string name, nint* printer, void* defaults);

    [LibraryImport("winspool.drv")]
    public static partial int ClosePrinter(nint printer);

    /// <summary>
    /// A printer's settings (<c>DEVMODEW</c>): with <paramref name="mode"/> 0, the size they take; with
    /// <see cref="DM_OUT_BUFFER"/>, its defaults written into <paramref name="output"/>, merged with <paramref name="input"/>'s
    /// where <see cref="DM_IN_BUFFER"/> is set, as its driver checks them. Negative where it failed.
    /// </summary>
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DocumentPropertiesW(nint window, nint printer, string name, void* output, void* input, uint mode);

    public const uint DM_OUT_BUFFER = 2;
    public const uint DM_IN_BUFFER = 8;

    /// <summary>Why the last common dialog failed (<c>PDERR_*</c> for the print dialog); 0 for no failure.</summary>
    [LibraryImport("comdlg32.dll")]
    public static partial uint CommDlgExtendedError();

    /// <summary>Opens the print schema for <paramref name="printer"/>, up to version <paramref name="maxVersion"/> (1); the caller closes it.</summary>
    [LibraryImport("prntvpt.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int PTOpenProvider(string printer, uint maxVersion, nint* provider);

    [LibraryImport("prntvpt.dll")]
    public static partial int PTCloseProvider(nint provider);

    /// <summary>Writes <paramref name="devMode"/>'s settings, for <paramref name="scope"/> (<see cref="PTJobScope"/>), as a print ticket into <paramref name="ticket"/>.</summary>
    [LibraryImport("prntvpt.dll")]
    public static partial int PTConvertDevModeToPrintTicket(nint provider, uint devModeSize, void* devMode, int scope, IStream* ticket);

    /// <summary>A ticket for the whole job, its documents and its pages (<c>kPTJobScope</c>).</summary>
    public const int PTJobScope = 2;

    /// <summary>The factory of print jobs' document packages (<c>CLSID_PrintDocumentPackageTargetFactory</c>).</summary>
    public static readonly Guid PrintDocumentPackageTargetFactoryCLSID = new(0x348EF17D, 0x6C81, 0x4982, 0x92, 0xB4, 0xEE, 0x18, 0x8A, 0x43, 0x86, 0x7A);

    /// <summary>The imaging component's factory (<c>CLSID_WICImagingFactory</c>, its <c>IID_IWICImagingFactory</c>), which Direct2D's print control encodes pixels with.</summary>
    public static readonly Guid WICImagingFactoryCLSID = new(0xCACAF262, 0x9370, 0x4615, 0xA1, 0x3B, 0x9F, 0x55, 0x39, 0xDA, 0x4C, 0x0A);

    public static readonly Guid IWICImagingFactoryIID = new(0xEC5EC8A9, 0xC395, 0x4314, 0x9C, 0x77, 0x54, 0xD7, 0xA9, 0x35, 0xFF, 0x70);

    /// <summary>
    /// A print job couldn't be made as the user cancelled what the printer asked first (<c>ERROR_PRINT_CANCELLED</c> as
    /// an HRESULT): Microsoft Print to PDF's Save As dialog.
    /// </summary>
    public const int HResultPrintCancelled = unchecked((int)0x8007003F);

    /// <summary>The user cancelled the operation (<c>ERROR_CANCELLED</c> as an HRESULT), as other printers that ask first say it.</summary>
    public const int HResultCancelled = unchecked((int)0x800704C7);

    // DocumentTarget.h: PrintDocumentPackageCompletion.
    public const int PrintDocumentPackageCompletion_InProgress = 0;
    public const int PrintDocumentPackageCompletion_Completed = 1;
    public const int PrintDocumentPackageCompletion_Canceled = 2;
    public const int PrintDocumentPackageCompletion_Failed = 3;
}

/// <summary>A printer's name and where it is (<c>PRINTER_INFO_4W</c>); the strings lie after the array they came in.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PRINTER_INFO_4W
{
    public char* pPrinterName;
    public char* pServerName;
    public uint Attributes;
}

/// <summary>The print dialog's description and answer (<c>PRINTDLGW</c>, naturally aligned on 64-bit Windows).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PRINTDLGW
{
    public uint lStructSize;
    public nint hwndOwner;

    /// <summary>The printer's settings (a <c>DEVMODEW</c> in movable memory): given, the dialog starts with them; answered, the caller frees them.</summary>
    public nint hDevMode;

    /// <summary>The printer's names (a <c>DEVNAMES</c> in movable memory): given, the dialog starts with that printer; answered, the caller frees them.</summary>
    public nint hDevNames;

    /// <summary>A device context for the printer, with <see cref="Printing.PD_RETURNDC"/>, which the caller deletes.</summary>
    public nint hDC;

    public uint Flags;

    /// <summary>The pages chosen, numbered from 1, with <see cref="Printing.PD_PAGENUMS"/> in <see cref="Flags"/>.</summary>
    public ushort nFromPage;

    public ushort nToPage;
    public ushort nMinPage;
    public ushort nMaxPage;
    public ushort nCopies;
    public nint hInstance;

    /// <summary>The app's value, which the hook finds in the dialog's <c>WM_INITDIALOG</c> (its lParam is this structure).</summary>
    public nint lCustData;

    /// <summary>
    /// The app's procedure the dialog calls with its messages first, with <see cref="Printing.PD_ENABLEPRINTHOOK"/>:
    /// <c>UINT_PTR (HWND, UINT, WPARAM, LPARAM)</c>, zero leaving a message to the dialog.
    /// </summary>
    public delegate* unmanaged<nint, uint, nuint, nint, nuint> lpfnPrintHook;

    public nint lpfnSetupHook;
    public char* lpPrintTemplateName;
    public char* lpSetupTemplateName;
    public nint hPrintTemplate;
    public nint hSetupTemplate;
}

/// <summary>A print job's progress (<c>PrintDocumentPackageStatus</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PrintDocumentPackageStatus
{
    public uint JobId;
    public int CurrentDocument;
    public int CurrentPage;
    public int CurrentPageTotal;

    /// <summary>Whether it is going, done, cancelled or failed (<c>PrintDocumentPackageCompletion_*</c>).</summary>
    public int Completion;

    /// <summary>Why it failed, where it did.</summary>
    public int PackageStatus;
}

/// <summary>Makes print jobs' document packages (<c>IPrintDocumentPackageTargetFactory</c>).</summary>
internal unsafe struct IPrintDocumentPackageTargetFactory
{
    public static readonly Guid IID = new(0xD2959BF7, 0xB31B, 0x4A3D, 0x96, 0x00, 0x71, 0x2E, 0xB1, 0x33, 0x5B, 0xA4);

    /// <summary>
    /// A print job named <paramref name="jobName"/> on <paramref name="printer"/>, with the settings
    /// <paramref name="ticket"/> holds, which the caller owns; its output goes to <paramref name="output"/> instead of
    /// the printer's port where that isn't null.
    /// </summary>
    public int CreateDocumentPackageTargetForPrintJob(char* printer, char* jobName, IStream* output, IStream* ticket, IPrintDocumentPackageTarget** target) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPrintDocumentPackageTargetFactory*, char*, char*, IStream*, IStream*, IPrintDocumentPackageTarget**, int>)Com.Slot(ref this, 3))(Com.This(ref this), printer, jobName, output, ticket, target);
}

/// <summary>A print job's document package (<c>IPrintDocumentPackageTarget</c>).</summary>
internal unsafe struct IPrintDocumentPackageTarget
{
    /// <summary>Stops the job: what was sent is thrown away.</summary>
    public int Cancel() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPrintDocumentPackageTarget*, int>)Com.Slot(ref this, 5))(Com.This(ref this));
}

/// <summary>An object's outgoing interfaces (<c>IConnectionPointContainer</c>), as a document package tells its progress through one.</summary>
internal unsafe struct IConnectionPointContainer
{
    public static readonly Guid IID = new(0xB196B284, 0xBAB4, 0x101A, 0xB6, 0x9C, 0x00, 0xAA, 0x00, 0x34, 0x1D, 0x07);

    /// <summary>The connection point of outgoing interface <paramref name="iid"/>, which the caller owns.</summary>
    public int FindConnectionPoint(Guid* iid, IConnectionPoint** point) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IConnectionPointContainer*, Guid*, IConnectionPoint**, int>)Com.Slot(ref this, 4))(Com.This(ref this), iid, point);
}

/// <summary>Where an object calls those listening to one of its outgoing interfaces (<c>IConnectionPoint</c>).</summary>
internal unsafe struct IConnectionPoint
{
    /// <summary>Has <paramref name="sink"/> called (the point holds it); <paramref name="cookie"/> ends that.</summary>
    public int Advise(void* sink, uint* cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IConnectionPoint*, void*, uint*, int>)Com.Slot(ref this, 5))(Com.This(ref this), sink, cookie);

    public int Unadvise(uint cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IConnectionPoint*, uint, int>)Com.Slot(ref this, 6))(Com.This(ref this), cookie);
}
