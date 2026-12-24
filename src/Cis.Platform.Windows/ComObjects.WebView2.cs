using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Cis.Platform.Windows;

// What WebView2 calls back, each an interface of its own with one method: an event's takes the sender and its
// arguments, a call's end its result code and what it made. The names are WebView2.h's without what they share
// (ICoreWebView2NavigationStartingEventHandler), but for the download's state, which it calls StateChanged.

/// <summary>Hears one of WebView2's events, whichever it was added for: every event's interface has the same one method.</summary>
[GeneratedComClass]
internal sealed unsafe partial class WebViewEvent(Action<nint> raised) :
    INavigationStartingHandler,
    IContentLoadingHandler,
    ISourceChangedHandler,
    IHistoryChangedHandler,
    INavigationCompletedHandler,
    IPermissionRequestedHandler,
    IProcessFailedHandler,
    IWebMessageReceivedHandler,
    INewWindowRequestedHandler,
    IDocumentTitleChangedHandler,
    IMoveFocusRequestedHandler,
    IFocusChangedHandler,
    IAcceleratorKeyPressedHandler,
    IDownloadStartingHandler,
    IDownloadStateChangedHandler,
    ILaunchingExternalUriSchemeHandler
{
    /// <summary>Hears the event with its arguments, which live as long as the call.</summary>
    public int Invoke(void* sender, void* args)
    {
        raised((nint)args);
        return 0;
    }
}

/// <summary>Hears that a call of WebView2's ended: its result code, and what it made, which lives as long as the call.</summary>
[GeneratedComClass]
internal sealed unsafe partial class WebViewCompletion(Action<int, nint> completed) :
    IEnvironmentCreatedHandler,
    IControllerCreatedHandler,
    IScriptAddedHandler,
    IProtocolMethodCalledHandler
{
    public int Invoke(int result, void* made)
    {
        completed(result, (nint)made);
        return 0;
    }
}

/// <summary>Hears that what a profile kept was cleared.</summary>
[GeneratedComClass]
internal sealed partial class WebViewDataCleared(Action<int> completed) : IBrowsingDataClearedHandler
{
    public int Invoke(int result)
    {
        completed(result);
        return 0;
    }
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("9adbe429-f36d-432b-9ddc-f8881fbd76e3")]
internal unsafe partial interface INavigationStartingHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("364471e7-f2be-4910-bdba-d72077d51c4b")]
internal unsafe partial interface IContentLoadingHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("3c067f9f-5388-4772-8b48-79f7ef1ab37c")]
internal unsafe partial interface ISourceChangedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("c79a420c-efd9-4058-9295-3e8b4bcab645")]
internal unsafe partial interface IHistoryChangedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("d33a35bf-1c49-4f98-93ab-006e0533fe1c")]
internal unsafe partial interface INavigationCompletedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("15e1c6a3-c72a-4df3-91d7-d097fbec6bfd")]
internal unsafe partial interface IPermissionRequestedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1")]
internal unsafe partial interface IProcessFailedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("57213f19-00e6-49fa-8e07-898ea01ecbd2")]
internal unsafe partial interface IWebMessageReceivedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("d4c185fe-c81c-4989-97af-2d3fa7ab5651")]
internal unsafe partial interface INewWindowRequestedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("f5f2b923-953e-4042-9f95-f3a118e1afd4")]
internal unsafe partial interface IDocumentTitleChangedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("69035451-6dc7-4cb8-9bce-b2bd70ad289f")]
internal unsafe partial interface IMoveFocusRequestedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("05ea24bd-6452-4926-9014-4b82b498135d")]
internal unsafe partial interface IFocusChangedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("b29c7e28-fa79-41a8-8e44-65811c76dcb2")]
internal unsafe partial interface IAcceleratorKeyPressedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("efedc989-c396-41ca-83f7-07f845a55724")]
internal unsafe partial interface IDownloadStartingHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("81336594-7ede-4ba9-bf71-acf0a95b58dd")]
internal unsafe partial interface IDownloadStateChangedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("74f712e0-8165-43a9-a13f-0cce597e75df")]
internal unsafe partial interface ILaunchingExternalUriSchemeHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d")]
internal unsafe partial interface IEnvironmentCreatedHandler
{
    [PreserveSig]
    int Invoke(int result, void* made);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c")]
internal unsafe partial interface IControllerCreatedHandler
{
    [PreserveSig]
    int Invoke(int result, void* made);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("b99369f3-9b11-47b5-bc6f-8e7895fcea17")]
internal unsafe partial interface IScriptAddedHandler
{
    [PreserveSig]
    int Invoke(int result, void* made);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("5c4889f0-5ef6-4c5a-952c-d8f1b92d0574")]
internal unsafe partial interface IProtocolMethodCalledHandler
{
    [PreserveSig]
    int Invoke(int result, void* made);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("e9710a06-1d1d-49b2-8234-226f35846ae5")]
internal partial interface IBrowsingDataClearedHandler
{
    [PreserveSig]
    int Invoke(int result);
}
