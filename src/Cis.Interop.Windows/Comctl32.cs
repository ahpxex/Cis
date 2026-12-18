using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The common controls' task dialog (<c>TaskDialogIndirect</c>), the system's message box with buttons of the app's
/// own words and a check box under the message; and the activation context that makes version 6 of the common
/// controls (the only one with it) the one a thread loads.
/// </summary>
/// <remarks>
/// <c>TaskDialogIndirect</c> is only in version 6 of <c>comctl32.dll</c>, which a process loads only where a manifest
/// asks for it: an app's own (Cis's, <c>build/Cis.app.manifest</c>, has it), or an activation context made from one
/// and activated on the thread (<see cref="ActivationContext"/>), as an app run by the <c>dotnet</c> host has no such
/// manifest. So it is called through the function's address, found where the thread loads the library from.
/// </remarks>
internal static unsafe partial class Comctl32
{
    // TASKDIALOG_FLAGS.
    public const int TDF_ALLOW_DIALOG_CANCELLATION = 0x0008;
    public const int TDF_POSITION_RELATIVE_TO_WINDOW = 0x1000;

    // The system's icons (MAKEINTRESOURCEW of -1 to -3).
    public const ushort TD_WARNING_ICON = 0xFFFF;
    public const ushort TD_ERROR_ICON = 0xFFFE;
    public const ushort TD_INFORMATION_ICON = 0xFFFD;

    // Notifications to the callback, and messages to the dialog.
    public const uint TDN_CREATED = 0;
    public const uint TDN_BUTTON_CLICKED = 2;
    public const uint TDN_DESTROYED = 5;
    public const uint TDM_CLICK_BUTTON = User32.WM_USER + 102;
    public const uint TDM_CLICK_VERIFICATION = User32.WM_USER + 113;

    /// <summary>The id of a button that cancels (<c>IDCANCEL</c>): Escape and the title bar's close button press it.</summary>
    public const int IDCANCEL = 2;

    /// <summary>A button of the task dialog: its id, which the dialog answers, and its text.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TASKDIALOG_BUTTON
    {
        public int nButtonID;
        public char* pszButtonText;
    }

    /// <summary>What the task dialog shows (<c>TASKDIALOGCONFIG</c>, packed to single bytes as <c>commctrl.h</c> has it).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TASKDIALOGCONFIG
    {
        public uint cbSize;
        public nint hwndParent;
        public nint hInstance;
        public int dwFlags;
        public int dwCommonButtons;
        public char* pszWindowTitle;
        public nint pszMainIcon;
        public char* pszMainInstruction;
        public char* pszContent;
        public uint cButtons;
        public TASKDIALOG_BUTTON* pButtons;
        public int nDefaultButton;
        public uint cRadioButtons;
        public TASKDIALOG_BUTTON* pRadioButtons;
        public int nDefaultRadioButton;
        public char* pszVerificationText;
        public char* pszExpandedInformation;
        public char* pszExpandedControlText;
        public char* pszCollapsedControlText;
        public nint pszFooterIcon;
        public char* pszFooter;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint, int> pfCallback;
        public nint lpCallbackData;
        public uint cxWidth;
    }

    /// <summary>
    /// <c>TaskDialogIndirect</c> from the <c>comctl32.dll</c> the calling thread loads (version 6 where its activation
    /// context asks for it); null where that one hasn't it (an older version).
    /// </summary>
    public static delegate* unmanaged[Stdcall]<TASKDIALOGCONFIG*, int*, int*, int*, int> TaskDialogIndirect()
    {
        fixed (char* name = "comctl32.dll")
        {
            var module = Kernel32.LoadLibraryW(name);
            if (module == 0) return null;
            return (delegate* unmanaged[Stdcall]<TASKDIALOGCONFIG*, int*, int*, int*, int>)Kernel32.GetProcAddress(module, "TaskDialogIndirect"u8);
        }
    }
}

/// <summary>
/// An activation context made from a manifest in a module's resources (<c>CreateActCtxW</c>), activated on a thread
/// while it shows the system's controls: one asking for version 6 of the common controls makes it the one the thread
/// loads.
/// </summary>
internal sealed unsafe partial class ActivationContext : IDisposable
{
    private const uint ACTCTX_FLAG_RESOURCE_NAME_VALID = 0x008;

    private nint _context;

    private ActivationContext(nint context) => _context = context;

    /// <summary>The context of the manifest resource <paramref name="resource"/> of the module at <paramref name="modulePath"/>; null where it can't be made.</summary>
    public static ActivationContext? FromResource(string modulePath, int resource)
    {
        fixed (char* source = modulePath)
        {
            var info = new ACTCTXW
            {
                cbSize = (uint)sizeof(ACTCTXW),
                dwFlags = ACTCTX_FLAG_RESOURCE_NAME_VALID,
                lpSource = source,
                lpResourceName = (char*)resource,
            };
            var context = CreateActCtxW(&info);
            return context == -1 ? null : new ActivationContext(context);
        }
    }

    /// <summary>Makes it the calling thread's until the cookie is given back (<see cref="Deactivate"/>); 0 if it couldn't.</summary>
    public nuint Activate()
    {
        nuint cookie;
        return _context != 0 && ActivateActCtx(_context, &cookie) != 0 ? cookie : 0;
    }

    /// <summary>Ends what <see cref="Activate"/> began, on the same thread.</summary>
    public static void Deactivate(nuint cookie)
    {
        if (cookie != 0) _ = DeactivateActCtx(0, cookie);
    }

    public void Dispose()
    {
        if (_context == 0) return;
        ReleaseActCtx(_context);
        _context = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ACTCTXW
    {
        public uint cbSize;
        public uint dwFlags;
        public char* lpSource;
        public ushort wProcessorArchitecture;
        public ushort wLangId;
        public char* lpAssemblyDirectory;
        public char* lpResourceName;
        public char* lpApplicationName;
        public nint hModule;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateActCtxW(ACTCTXW* context);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int ActivateActCtx(nint context, nuint* cookie);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int DeactivateActCtx(uint flags, nuint cookie);

    [LibraryImport("kernel32.dll")]
    private static partial void ReleaseActCtx(nint context);
}
