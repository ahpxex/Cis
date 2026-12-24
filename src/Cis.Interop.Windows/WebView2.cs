using System.Runtime.InteropServices;
using static Cis.Interop.Windows.Com;

namespace Cis.Interop.Windows;

/// <summary>
/// WebView2, the browser engine Windows shares among apps (the Evergreen runtime), called without the loader Microsoft
/// ships for apps to carry: its interfaces as <c>WebView2.h</c> of the Microsoft.Web.WebView2 package has them, only
/// the members used, each at its slot there. Published interfaces don't change; later members are in later interfaces.
/// </summary>
internal static unsafe partial class WebView2
{
    /// <summary>The runtime's client id at Edge's updater, by which it is found installed (documented, with <c>pv</c>, its version).</summary>
    public const string RuntimeClientId = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    // COREWEBVIEW2_NAVIGATION_KIND.
    public const int NavigationReload = 0;
    public const int NavigationBackOrForward = 1;

    // COREWEBVIEW2_MOVE_FOCUS_REASON.
    public const int FocusProgrammatic = 0;
    public const int FocusNext = 1;
    public const int FocusPrevious = 2;

    // COREWEBVIEW2_PROCESS_FAILED_KIND.
    public const int BrowserProcessExited = 0;
    public const int RenderProcessExited = 1;

    // COREWEBVIEW2_KEY_EVENT_KIND.
    public const int KeyDown = 0;
    public const int SystemKeyDown = 2;

    // COREWEBVIEW2_PERMISSION_KIND.
    public const int PermissionForSeveralDownloads = 7;

    // COREWEBVIEW2_PERMISSION_STATE.
    public const int PermissionAllow = 1;
    public const int PermissionDeny = 2;

    // COREWEBVIEW2_DOWNLOAD_STATE.
    public const int DownloadInterrupted = 1;
    public const int DownloadCompleted = 2;

    // COREWEBVIEW2_WEB_ERROR_STATUS.
    public const int ErrorConnectionAborted = 9;
    public const int ErrorOperationCanceled = 14;

    /// <summary>
    /// What the runtime's library makes an environment with, <c>CreateWebViewEnvironmentWithOptionsInternal</c>: whether
    /// to look for a running one first, the kind of runtime (0: installed), the user data folder, options and the
    /// completion handler.
    /// </summary>
    public static int CreateEnvironment(nint entry, string userDataFolder, void* handler)
    {
        fixed (char* folder = userDataFolder)
            return ((delegate* unmanaged[Stdcall]<byte, int, char*, void*, void*, int>)entry)(1, 0, folder, null, handler);
    }

    /// <summary>A string the engine gave, which is let go of; empty for none.</summary>
    public static string Take(char* text)
    {
        if (text is null) return "";
        var result = new string(text);
        Marshal.FreeCoTaskMem((nint)text);
        return result;
    }
}

/// <summary>The browser process of one user data folder: makes the controllers (<c>ICoreWebView2Environment</c>).</summary>
internal unsafe struct ICoreWebView2Environment
{
    public int CreateController(nint parent, void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Environment*, nint, void*, int>)Slot(ref this, 3))(This(ref this), parent, handler);
}

/// <summary>An environment that makes controllers with options (<c>ICoreWebView2Environment10</c>).</summary>
internal unsafe struct ICoreWebView2Environment10
{
    public static readonly Guid IID = new("ee0eb9df-6f12-46ce-b53f-3f47b9c928e0");

    public int CreateControllerOptions(ICoreWebView2ControllerOptions** options) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Environment10*, ICoreWebView2ControllerOptions**, int>)Slot(ref this, 20))(This(ref this), options);

    public int CreateControllerWithOptions(nint parent, ICoreWebView2ControllerOptions* options, void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Environment10*, nint, ICoreWebView2ControllerOptions*, void*, int>)Slot(ref this, 21))(This(ref this), parent, options, handler);
}

/// <summary>What a controller is made with (<c>ICoreWebView2ControllerOptions</c>).</summary>
internal unsafe struct ICoreWebView2ControllerOptions
{
    public int SetProfileName(char* name) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2ControllerOptions*, char*, int>)Slot(ref this, 4))(This(ref this), name);

    public int SetIsInPrivateMode(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2ControllerOptions*, int, int>)Slot(ref this, 6))(This(ref this), enabled);
}

/// <summary>A page's window: where it is, whether it shows, the keyboard (<c>ICoreWebView2Controller</c>).</summary>
internal unsafe struct ICoreWebView2Controller
{
    public int SetIsVisible(int visible) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, int, int>)Slot(ref this, 4))(This(ref this), visible);

    public int SetBounds(User32.RECT bounds) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, User32.RECT, int>)Slot(ref this, 6))(This(ref this), bounds);

    public int SetZoomFactor(double factor) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, double, int>)Slot(ref this, 8))(This(ref this), factor);

    public int MoveFocus(int reason) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, int, int>)Slot(ref this, 12))(This(ref this), reason);

    public int AddMoveFocusRequested(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, void*, long*, int>)Slot(ref this, 13))(This(ref this), handler, token);

    public int AddGotFocus(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, void*, long*, int>)Slot(ref this, 15))(This(ref this), handler, token);

    public int AddLostFocus(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, void*, long*, int>)Slot(ref this, 17))(This(ref this), handler, token);

    public int AddAcceleratorKeyPressed(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, void*, long*, int>)Slot(ref this, 19))(This(ref this), handler, token);

    public int NotifyParentWindowPositionChanged() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, int>)Slot(ref this, 23))(This(ref this));

    public int Close() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, int>)Slot(ref this, 24))(This(ref this));

    public int GetWebView(ICoreWebView2** webView) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Controller*, ICoreWebView2**, int>)Slot(ref this, 25))(This(ref this), webView);
}

/// <summary>A page (<c>ICoreWebView2</c>).</summary>
internal unsafe struct ICoreWebView2
{
    public int GetSettings(ICoreWebView2Settings** settings) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, ICoreWebView2Settings**, int>)Slot(ref this, 3))(This(ref this), settings);

    public int GetSource(char** uri) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, char**, int>)Slot(ref this, 4))(This(ref this), uri);

    public int Navigate(char* uri) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, char*, int>)Slot(ref this, 5))(This(ref this), uri);

    public int NavigateToString(char* html) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, char*, int>)Slot(ref this, 6))(This(ref this), html);

    public int AddNavigationStarting(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 7))(This(ref this), handler, token);

    public int AddContentLoading(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 9))(This(ref this), handler, token);

    public int AddSourceChanged(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 11))(This(ref this), handler, token);

    public int AddHistoryChanged(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 13))(This(ref this), handler, token);

    public int AddNavigationCompleted(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 15))(This(ref this), handler, token);

    public int AddPermissionRequested(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 23))(This(ref this), handler, token);

    public int AddProcessFailed(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 25))(This(ref this), handler, token);

    public int AddScriptToExecuteOnDocumentCreated(char* script, void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, char*, void*, int>)Slot(ref this, 27))(This(ref this), script, handler);

    public int Reload() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, int>)Slot(ref this, 31))(This(ref this));

    public int AddWebMessageReceived(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 34))(This(ref this), handler, token);

    public int CallDevToolsProtocolMethod(char* method, char* parameters, void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, char*, char*, void*, int>)Slot(ref this, 36))(This(ref this), method, parameters, handler);

    public int GetCanGoBack(int* can) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, int*, int>)Slot(ref this, 38))(This(ref this), can);

    public int GetCanGoForward(int* can) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, int*, int>)Slot(ref this, 39))(This(ref this), can);

    public int GoBack() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, int>)Slot(ref this, 40))(This(ref this));

    public int GoForward() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, int>)Slot(ref this, 41))(This(ref this));

    public int Stop() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, int>)Slot(ref this, 43))(This(ref this));

    public int AddNewWindowRequested(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 44))(This(ref this), handler, token);

    public int AddDocumentTitleChanged(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, void*, long*, int>)Slot(ref this, 46))(This(ref this), handler, token);

    public int GetDocumentTitle(char** title) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2*, char**, int>)Slot(ref this, 48))(This(ref this), title);
}

/// <summary>A page that tells of its downloads (<c>ICoreWebView2_4</c>).</summary>
internal unsafe struct ICoreWebView2_4
{
    public static readonly Guid IID = new("20d02d59-6df2-42dc-bd06-f98a694b1302");

    public int AddDownloadStarting(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2_4*, void*, long*, int>)Slot(ref this, 75))(This(ref this), handler, token);
}

/// <summary>A page that has its profile (<c>ICoreWebView2_13</c>).</summary>
internal unsafe struct ICoreWebView2_13
{
    public static readonly Guid IID = new("f75f09a8-667e-4983-88d6-c8773f315e84");

    public int GetProfile(IUnknown** profile) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2_13*, IUnknown**, int>)Slot(ref this, 105))(This(ref this), profile);
}

/// <summary>A page that asks before it opens another app (<c>ICoreWebView2_18</c>).</summary>
internal unsafe struct ICoreWebView2_18
{
    public static readonly Guid IID = new("7a626017-28be-49b2-b865-3ba2b3522d90");

    public int AddLaunchingExternalUriScheme(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2_18*, void*, long*, int>)Slot(ref this, 117))(This(ref this), handler, token);
}

/// <summary>What pages keep (<c>ICoreWebView2Profile2</c>).</summary>
internal unsafe struct ICoreWebView2Profile2
{
    public static readonly Guid IID = new("fa740d4b-5eae-4344-a8ad-74be31925397");

    public int ClearBrowsingDataAll(void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Profile2*, void*, int>)Slot(ref this, 12))(This(ref this), handler);
}

/// <summary>What pages keep, to be taken away with all of it (<c>ICoreWebView2Profile8</c>).</summary>
internal unsafe struct ICoreWebView2Profile8
{
    public static readonly Guid IID = new("fbf70c2f-eb1f-4383-85a0-163e92044011");

    public int Delete() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Profile8*, int>)Slot(ref this, 24))(This(ref this));
}

/// <summary>What a page's engine offers (<c>ICoreWebView2Settings</c>).</summary>
internal unsafe struct ICoreWebView2Settings
{
    public int SetIsWebMessageEnabled(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings*, int, int>)Slot(ref this, 6))(This(ref this), enabled);

    public int SetIsStatusBarEnabled(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings*, int, int>)Slot(ref this, 10))(This(ref this), enabled);

    public int SetAreDevToolsEnabled(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings*, int, int>)Slot(ref this, 12))(This(ref this), enabled);

    public int SetAreHostObjectsAllowed(int allowed) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings*, int, int>)Slot(ref this, 16))(This(ref this), allowed);

    public int SetIsZoomControlEnabled(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings*, int, int>)Slot(ref this, 18))(This(ref this), enabled);
}

/// <summary>Its settings, with the user agent (<c>ICoreWebView2Settings2</c>).</summary>
internal unsafe struct ICoreWebView2Settings2
{
    public static readonly Guid IID = new("ee9a0f68-f46c-4e32-ac23-ef8cac224d2a");

    public int SetUserAgent(char* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings2*, char*, int>)Slot(ref this, 22))(This(ref this), value);
}

/// <summary>Its settings, with the browser's own shortcuts (<c>ICoreWebView2Settings3</c>).</summary>
internal unsafe struct ICoreWebView2Settings3
{
    public static readonly Guid IID = new("fdb5ab74-af33-4854-84f0-0a631deb5eba");

    public int SetAreBrowserAcceleratorKeysEnabled(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings3*, int, int>)Slot(ref this, 24))(This(ref this), enabled);
}

/// <summary>Its settings, with what it fills in for the user (<c>ICoreWebView2Settings4</c>).</summary>
internal unsafe struct ICoreWebView2Settings4
{
    public static readonly Guid IID = new("cb56846c-4168-4d53-b04f-03b6d6796ff2");

    public int SetIsPasswordAutosaveEnabled(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings4*, int, int>)Slot(ref this, 26))(This(ref this), enabled);

    public int SetIsGeneralAutofillEnabled(int enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2Settings4*, int, int>)Slot(ref this, 28))(This(ref this), enabled);
}

/// <summary>A navigation about to start (<c>ICoreWebView2NavigationStartingEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2NavigationStartingEventArgs
{
    public int GetUri(char** uri) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationStartingEventArgs*, char**, int>)Slot(ref this, 3))(This(ref this), uri);

    public int GetIsUserInitiated(int* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationStartingEventArgs*, int*, int>)Slot(ref this, 4))(This(ref this), value);

    public int GetIsRedirected(int* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationStartingEventArgs*, int*, int>)Slot(ref this, 5))(This(ref this), value);

    public int SetCancel(int cancel) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationStartingEventArgs*, int, int>)Slot(ref this, 8))(This(ref this), cancel);

    public int GetNavigationId(ulong* id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationStartingEventArgs*, ulong*, int>)Slot(ref this, 9))(This(ref this), id);
}

/// <summary>A navigation with its kind (<c>ICoreWebView2NavigationStartingEventArgs3</c>).</summary>
internal unsafe struct ICoreWebView2NavigationStartingEventArgs3
{
    public static readonly Guid IID = new("ddffe494-4942-4bd2-ab73-35b8ff40e19f");

    public int GetNavigationKind(int* kind) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationStartingEventArgs3*, int*, int>)Slot(ref this, 12))(This(ref this), kind);
}

/// <summary>A page that starts to show (<c>ICoreWebView2ContentLoadingEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2ContentLoadingEventArgs
{
    public int GetNavigationId(ulong* id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2ContentLoadingEventArgs*, ulong*, int>)Slot(ref this, 4))(This(ref this), id);
}

/// <summary>A navigation that ended (<c>ICoreWebView2NavigationCompletedEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2NavigationCompletedEventArgs
{
    public int GetIsSuccess(int* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationCompletedEventArgs*, int*, int>)Slot(ref this, 3))(This(ref this), value);

    public int GetWebErrorStatus(int* status) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationCompletedEventArgs*, int*, int>)Slot(ref this, 4))(This(ref this), status);

    public int GetNavigationId(ulong* id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NavigationCompletedEventArgs*, ulong*, int>)Slot(ref this, 5))(This(ref this), id);
}

/// <summary>A message of a page's (<c>ICoreWebView2WebMessageReceivedEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2WebMessageReceivedEventArgs
{
    public int GetSource(char** uri) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2WebMessageReceivedEventArgs*, char**, int>)Slot(ref this, 3))(This(ref this), uri);

    public int TryGetString(char** message) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2WebMessageReceivedEventArgs*, char**, int>)Slot(ref this, 5))(This(ref this), message);
}

/// <summary>A window a page asks for (<c>ICoreWebView2NewWindowRequestedEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2NewWindowRequestedEventArgs
{
    public int GetUri(char** uri) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NewWindowRequestedEventArgs*, char**, int>)Slot(ref this, 3))(This(ref this), uri);

    public int SetHandled(int handled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NewWindowRequestedEventArgs*, int, int>)Slot(ref this, 6))(This(ref this), handled);

    public int GetIsUserInitiated(int* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2NewWindowRequestedEventArgs*, int*, int>)Slot(ref this, 8))(This(ref this), value);
}

/// <summary>A permission a page asks for (<c>ICoreWebView2PermissionRequestedEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2PermissionRequestedEventArgs
{
    public int GetPermissionKind(int* kind) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2PermissionRequestedEventArgs*, int*, int>)Slot(ref this, 4))(This(ref this), kind);

    public int SetState(int state) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2PermissionRequestedEventArgs*, int, int>)Slot(ref this, 7))(This(ref this), state);
}

/// <summary>A process of the engine's that ended (<c>ICoreWebView2ProcessFailedEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2ProcessFailedEventArgs
{
    public int GetProcessFailedKind(int* kind) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2ProcessFailedEventArgs*, int*, int>)Slot(ref this, 3))(This(ref this), kind);
}

/// <summary>A shortcut or function key pressed in a page (<c>ICoreWebView2AcceleratorKeyPressedEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2AcceleratorKeyPressedEventArgs
{
    public int GetKeyEventKind(int* kind) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2AcceleratorKeyPressedEventArgs*, int*, int>)Slot(ref this, 3))(This(ref this), kind);

    public int GetVirtualKey(uint* key) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2AcceleratorKeyPressedEventArgs*, uint*, int>)Slot(ref this, 4))(This(ref this), key);

    public int GetKeyEventLParam(int* lParam) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2AcceleratorKeyPressedEventArgs*, int*, int>)Slot(ref this, 5))(This(ref this), lParam);

    public int SetHandled(int handled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2AcceleratorKeyPressedEventArgs*, int, int>)Slot(ref this, 8))(This(ref this), handled);
}

/// <summary>Tab leaving a page (<c>ICoreWebView2MoveFocusRequestedEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2MoveFocusRequestedEventArgs
{
    public int GetReason(int* reason) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2MoveFocusRequestedEventArgs*, int*, int>)Slot(ref this, 3))(This(ref this), reason);

    public int SetHandled(int handled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2MoveFocusRequestedEventArgs*, int, int>)Slot(ref this, 5))(This(ref this), handled);
}

/// <summary>A download about to start (<c>ICoreWebView2DownloadStartingEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2DownloadStartingEventArgs
{
    public int GetDownloadOperation(ICoreWebView2DownloadOperation** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadStartingEventArgs*, ICoreWebView2DownloadOperation**, int>)Slot(ref this, 3))(This(ref this), operation);

    public int SetCancel(int cancel) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadStartingEventArgs*, int, int>)Slot(ref this, 5))(This(ref this), cancel);

    public int GetResultFilePath(char** path) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadStartingEventArgs*, char**, int>)Slot(ref this, 6))(This(ref this), path);

    public int SetResultFilePath(char* path) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadStartingEventArgs*, char*, int>)Slot(ref this, 7))(This(ref this), path);

    public int SetHandled(int handled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadStartingEventArgs*, int, int>)Slot(ref this, 9))(This(ref this), handled);
}

/// <summary>A download (<c>ICoreWebView2DownloadOperation</c>).</summary>
internal unsafe struct ICoreWebView2DownloadOperation
{
    public int AddStateChanged(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, void*, long*, int>)Slot(ref this, 7))(This(ref this), handler, token);

    public int RemoveStateChanged(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, long, int>)Slot(ref this, 8))(This(ref this), token);

    public int GetUri(char** uri) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, char**, int>)Slot(ref this, 9))(This(ref this), uri);

    public int GetMimeType(char** type) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, char**, int>)Slot(ref this, 11))(This(ref this), type);

    public int GetTotalBytesToReceive(long* total) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, long*, int>)Slot(ref this, 12))(This(ref this), total);

    public int GetState(int* state) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, int*, int>)Slot(ref this, 16))(This(ref this), state);

    public int GetInterruptReason(int* reason) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, int*, int>)Slot(ref this, 17))(This(ref this), reason);

    public int Cancel() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2DownloadOperation*, int>)Slot(ref this, 18))(This(ref this));
}

/// <summary>Another app a page opens (<c>ICoreWebView2LaunchingExternalUriSchemeEventArgs</c>).</summary>
internal unsafe struct ICoreWebView2LaunchingExternalUriSchemeEventArgs
{
    public int SetCancel(int cancel) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICoreWebView2LaunchingExternalUriSchemeEventArgs*, int, int>)Slot(ref this, 7))(This(ref this), cancel);
}
