namespace Cis.Interop.Windows;

/// <summary>
/// The share sheet of a desktop window (<c>IDataTransferManagerInterop</c>, ShObjIdl_core.h) and the Windows Runtime
/// types it takes (<c>Windows.ApplicationModel.DataTransfer</c>, <c>Windows.Storage</c>, <c>Windows.Foundation.Uri</c>),
/// whose generic interfaces' ids (on the delegates and collections the platform implements) are as the SDK's headers
/// give them (windows.applicationmodel.datatransfer.h, windows.storage.h). Slots after <c>IInspectable</c>'s six as the headers order the methods; a delegate is an
/// <c>IUnknown</c> with one method, <c>Invoke</c>.
/// </summary>
internal static class Sharing
{
    /// <summary>The runtime class whose activation factory is the share sheet's interop interface.</summary>
    public const string DataTransferManagerClass = "Windows.ApplicationModel.DataTransfer.DataTransferManager";

    public const string UriClass = "Windows.Foundation.Uri";

    public const string StorageFileClass = "Windows.Storage.StorageFile";

    public const string StorageFolderClass = "Windows.Storage.StorageFolder";

    /// <summary>An operation finished (<c>AsyncStatus.Completed</c>); the others are started, canceled and failed.</summary>
    public const int AsyncStatusCompleted = 1;
}

/// <summary>A desktop window's share sheet (<c>IDataTransferManagerInterop</c>).</summary>
internal unsafe struct IDataTransferManagerInterop
{
    public static readonly Guid IID = new(0x3A3DCD6C, 0x3EAB, 0x43DC, 0xBC, 0xDE, 0x45, 0x67, 0x1C, 0xE8, 0x00, 0xC8);

    /// <summary>The window's data transfer manager, as <paramref name="iid"/>, which the caller owns.</summary>
    public int GetForWindow(nint window, Guid* iid, void** manager) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataTransferManagerInterop*, nint, Guid*, void**, int>)Com.Slot(ref this, 3))(Com.This(ref this), window, iid, manager);

    /// <summary>Shows the share sheet for the window, which asks the manager's <c>DataRequested</c> handlers what to share.</summary>
    public int ShowShareUIForWindow(nint window) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataTransferManagerInterop*, nint, int>)Com.Slot(ref this, 4))(Com.This(ref this), window);
}

/// <summary>A window's data transfer manager (<c>IDataTransferManager</c>): its events, each added with a token to remove it by.</summary>
internal unsafe struct IDataTransferManager
{
    public static readonly Guid IID = new(0xA5CAEE9B, 0x8708, 0x49D1, 0x8D, 0x36, 0x67, 0xD2, 0x5A, 0x8D, 0xA0, 0x0C);

    public int AddDataRequested(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataTransferManager*, void*, long*, int>)Com.Slot(ref this, 6))(Com.This(ref this), handler, token);

    public int RemoveDataRequested(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataTransferManager*, long, int>)Com.Slot(ref this, 7))(Com.This(ref this), token);

    public int AddTargetApplicationChosen(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataTransferManager*, void*, long*, int>)Com.Slot(ref this, 8))(Com.This(ref this), handler, token);

    public int RemoveTargetApplicationChosen(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataTransferManager*, long, int>)Com.Slot(ref this, 9))(Com.This(ref this), token);
}

/// <summary>The share sheet asking for what to share (<c>IDataRequestedEventArgs</c>).</summary>
internal unsafe struct IDataRequestedEventArgs
{
    public int GetRequest(IDataRequest** request) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataRequestedEventArgs*, IDataRequest**, int>)Com.Slot(ref this, 6))(Com.This(ref this), request);
}

/// <summary>What the share sheet asks for (<c>IDataRequest</c>): its package, filled in by the handler.</summary>
internal unsafe struct IDataRequest
{
    public int GetData(IDataPackage** package) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataRequest*, IDataPackage**, int>)Com.Slot(ref this, 6))(Com.This(ref this), package);

    /// <summary>Tells the user, in the share sheet, why there is nothing to share.</summary>
    public int FailWithDisplayText(nint text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataRequest*, nint, int>)Com.Slot(ref this, 9))(Com.This(ref this), text);
}

/// <summary>What is shared (<c>IDataPackage</c>).</summary>
internal unsafe struct IDataPackage
{
    public static readonly Guid IID = new(0x61EBF5C7, 0xEFEA, 0x4346, 0x95, 0x54, 0x98, 0x1D, 0x7E, 0x19, 0x8F, 0xFE);

    /// <summary>Its properties (the title the share sheet shows, required), which the caller owns.</summary>
    public int GetProperties(IDataPackagePropertySet** properties) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataPackage*, IDataPackagePropertySet**, int>)Com.Slot(ref this, 7))(Com.This(ref this), properties);

    public int SetText(nint text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataPackage*, nint, int>)Com.Slot(ref this, 16))(Com.This(ref this), text);

    /// <summary>Files and folders (an <c>IIterable&lt;IStorageItem&gt;</c>) the receiver may read but not change.</summary>
    public int SetStorageItemsReadOnly(void* items) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataPackage*, void*, int>)Com.Slot(ref this, 22))(Com.This(ref this), items);
}

/// <summary>The package's links (<c>IDataPackage2</c>).</summary>
internal unsafe struct IDataPackage2
{
    public static readonly Guid IID = new(0x041C1FE9, 0x2409, 0x45E1, 0xA5, 0x38, 0x4C, 0x53, 0xEE, 0xEE, 0x04, 0xA7);

    /// <summary>A link to a web page (a <c>Windows.Foundation.Uri</c>).</summary>
    public int SetWebLink(void* uri) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataPackage2*, void*, int>)Com.Slot(ref this, 7))(Com.This(ref this), uri);
}

/// <summary>The package hears the share done (<c>IDataPackage3</c>, Windows 10 1607 on).</summary>
internal unsafe struct IDataPackage3
{
    public static readonly Guid IID = new(0x88F31F5D, 0x787B, 0x4D32, 0x96, 0x5A, 0xA9, 0x83, 0x81, 0x05, 0xA0, 0x56);

    /// <summary>Hears the share done: the target took the package (a <c>TypedEventHandler&lt;DataPackage, ShareCompletedEventArgs&gt;</c>).</summary>
    public int AddShareCompleted(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataPackage3*, void*, long*, int>)Com.Slot(ref this, 6))(Com.This(ref this), handler, token);
}

/// <summary>The package hears the share given up (<c>IDataPackage4</c>, Windows 10 2004 on).</summary>
internal unsafe struct IDataPackage4
{
    public static readonly Guid IID = new(0x13A24EC8, 0x9382, 0x536F, 0x85, 0x2A, 0x30, 0x45, 0xE1, 0xB2, 0x9A, 0x3B);

    /// <summary>Hears the sheet dismissed without a target (a <c>TypedEventHandler&lt;DataPackage, object&gt;</c>).</summary>
    public int AddShareCanceled(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataPackage4*, void*, long*, int>)Com.Slot(ref this, 6))(Com.This(ref this), handler, token);
}

/// <summary>Where a share went (<c>IShareCompletedEventArgs</c>).</summary>
internal unsafe struct IShareCompletedEventArgs
{
    /// <summary>The target (an <c>IShareTargetInfo</c>), which the caller owns.</summary>
    public int GetShareTarget(IShareTargetInfo** target) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShareCompletedEventArgs*, IShareTargetInfo**, int>)Com.Slot(ref this, 6))(Com.This(ref this), target);
}

/// <summary>A share's target (<c>IShareTargetInfo</c>): an app, or a provider the sharing app added.</summary>
internal unsafe struct IShareTargetInfo
{
    /// <summary>The app's user model ID, an HSTRING the caller deletes (empty for a provider).</summary>
    public int GetAppUserModelId(nint* id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShareTargetInfo*, nint*, int>)Com.Slot(ref this, 6))(Com.This(ref this), id);
}

/// <summary>A package's properties (<c>IDataPackagePropertySet</c>).</summary>
internal unsafe struct IDataPackagePropertySet
{
    public int PutTitle(nint title) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataPackagePropertySet*, nint, int>)Com.Slot(ref this, 7))(Com.This(ref this), title);
}

/// <summary>Which app the user shared to (<c>ITargetApplicationChosenEventArgs</c>).</summary>
internal unsafe struct ITargetApplicationChosenEventArgs
{
    /// <summary>The app's name as the share sheet shows it, an HSTRING the caller deletes.</summary>
    public int GetApplicationName(nint* name) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITargetApplicationChosenEventArgs*, nint*, int>)Com.Slot(ref this, 6))(Com.This(ref this), name);
}

/// <summary>Makes URIs (<c>IUriRuntimeClassFactory</c>).</summary>
internal unsafe struct IUriRuntimeClassFactory
{
    public static readonly Guid IID = new(0x44A9796F, 0x723E, 0x4FDF, 0xA2, 0x18, 0x03, 0x3E, 0x75, 0xB0, 0xC0, 0x84);

    /// <summary>The URI <paramref name="uri"/> spells (an <c>IUriRuntimeClass</c>), which the caller owns.</summary>
    public int CreateUri(nint uri, void** instance) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUriRuntimeClassFactory*, nint, void**, int>)Com.Slot(ref this, 6))(Com.This(ref this), uri, instance);
}

/// <summary>Finds files (<c>IStorageFileStatics</c>).</summary>
internal unsafe struct IStorageFileStatics
{
    public static readonly Guid IID = new(0x5984C710, 0xDAF2, 0x43C8, 0x8B, 0xB4, 0xA4, 0xD3, 0xEA, 0xCF, 0xD0, 0x3F);

    /// <summary>The file at a full path, found asynchronously (<c>IAsyncOperation&lt;StorageFile&gt;</c>), which the caller owns.</summary>
    public int GetFileFromPathAsync(nint path, IAsyncOperationOfStorageItem** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IStorageFileStatics*, nint, IAsyncOperationOfStorageItem**, int>)Com.Slot(ref this, 6))(Com.This(ref this), path, operation);
}

/// <summary>Finds folders (<c>IStorageFolderStatics</c>).</summary>
internal unsafe struct IStorageFolderStatics
{
    public static readonly Guid IID = new(0x08F327FF, 0x85D5, 0x48B9, 0xAE, 0xE9, 0x28, 0x51, 0x1E, 0x33, 0x9F, 0x9F);

    /// <summary>The folder at a full path, found asynchronously (<c>IAsyncOperation&lt;StorageFolder&gt;</c>), which the caller owns.</summary>
    public int GetFolderFromPathAsync(nint path, IAsyncOperationOfStorageItem** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IStorageFolderStatics*, nint, IAsyncOperationOfStorageItem**, int>)Com.Slot(ref this, 6))(Com.This(ref this), path, operation);
}

/// <summary>
/// An operation finding a file or a folder (<c>IAsyncOperation&lt;StorageFile&gt;</c> or
/// <c>IAsyncOperation&lt;StorageFolder&gt;</c>, which differ only in their ids and their result's type).
/// </summary>
internal unsafe struct IAsyncOperationOfStorageItem
{
    /// <summary>The handler called once, as the operation ends (at once if it has); set only once.</summary>
    public int PutCompleted(void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfStorageItem*, void*, int>)Com.Slot(ref this, 6))(Com.This(ref this), handler);

    /// <summary>The file or folder found (its default interface), which the caller owns; the failure if it failed.</summary>
    public int GetResults(void** item) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfStorageItem*, void**, int>)Com.Slot(ref this, 8))(Com.This(ref this), item);
}

/// <summary>A file or a folder of the Windows Runtime (<c>IStorageItem</c>).</summary>
internal struct IStorageItem
{
    public static readonly Guid IID = new(0x4207A996, 0xCA2F, 0x42F7, 0xBD, 0xE8, 0x8B, 0x10, 0x45, 0x7A, 0x7F, 0x30);
}
