using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// A window's share sheet (<see cref="IPlatformView.ShareAsync"/>): Windows' own, shown for the window through
/// <c>IDataTransferManagerInterop</c>, which asks the window's data transfer manager what to share as it opens.
/// </summary>
/// <remarks>
/// <para>
/// The content goes in the package the sheet asks for (<c>DataRequested</c>): text as text, the link as a web link, the
/// files and folders as storage items the receiver may read, found by their paths before the sheet opens (the Windows
/// Runtime finds them asynchronously). The sheet shows a title, which it requires: the file's name for one file, else the
/// text's first line, else the link, else the window's title. Windows places the sheet itself (centered on the window):
/// there is no anchor for a desktop window to give it.
/// </para>
/// <para>
/// The user choosing an app is told by <c>TargetApplicationChosen</c>, with the app's name as the sheet shows it. The
/// share is done as the package hears it: completed (<c>ShareCompleted</c>), when the task completes with that name (or
/// the target's application user model id where none was told), or canceled (<c>ShareCanceled</c>, the sheet dismissed:
/// its close button, a click outside, the window closing), when it completes with null. The package's <c>Destroyed</c>
/// isn't heard: on Windows 11 it wasn't raised once the sheet was done, chosen or dismissed. Closing the window completes
/// the task with null. The objects the system calls back are the COM source generator's, agile (<c>IAgileObject</c>), as
/// the package may raise its events on another thread: what they hear is posted to the UI thread.
/// </para>
/// <para>
/// Before Windows 10 2004 a package can't say it was canceled. There the share completes once the user chose an app, and
/// a sheet dismissed is not heard: the task stays under way until the window closes or another share starts, which takes
/// its place (completing it with the app chosen, if any) where a sheet that can say it was dismissed refuses a second share.
/// </para>
/// <para>
/// The sheet needs the process to run at medium integrity: an elevated process (or every process, where UAC is off) gets
/// the sheet saying it couldn't show the ways to share, though it still asks for the package.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinShareSheet
{
    private readonly Dispatcher _dispatcher;
    private readonly nint _window;
    private readonly string _windowTitle;
    private IDataTransferManager* _manager;
    private long _requestedToken;
    private long _chosenToken;
    private Session? _session;
    private bool _closed;

    internal WinShareSheet(Dispatcher dispatcher, nint window, string windowTitle)
    {
        _dispatcher = dispatcher;
        _window = window;
        _windowTitle = windowTitle;
    }

    /// <summary>Whether Windows has a share sheet for desktop windows (Windows 10 on).</summary>
    internal static bool IsAvailable
    {
        get
        {
            try
            {
                var interop = Toasts.Factory<IDataTransferManagerInterop>(Sharing.DataTransferManagerClass, IDataTransferManagerInterop.IID);
                Com.Release(ref interop);
                return true;
            }
            catch (WindowsException)
            {
                return false;
            }
        }
    }

    /// <summary>Whether a share is under way (the sheet up, or its files being found).</summary>
    internal bool IsSharing => _session is not null;

    /// <summary>Whether the sheet asked for the last share's package and was given it (for the window tests).</summary>
    internal bool WasAsked { get; private set; }

    /// <summary>The title the sheet shows for <paramref name="content"/>: what is shared, in a few words.</summary>
    internal static string TitleOf(ShareContent content, string windowTitle)
    {
        if (content.Files.Count == 1) return Path.GetFileName(content.Files[0].TrimEnd('\\', '/')) is { Length: > 0 } name ? name : content.Files[0];
        if (content.Files.Count == 0 && !string.IsNullOrWhiteSpace(content.Text))
        {
            var line = content.Text.AsSpan().Trim();
            var end = line.IndexOfAny('\r', '\n');
            if (end >= 0) line = line[..end];
            const int Longest = 80;
            return line.Length > Longest ? string.Concat(line[..(Longest - 1)].TrimEnd(), "…") : line.ToString();
        }
        if (content.Files.Count == 0 && content.Url is { } url) return url.AbsoluteUri;
        return windowTitle.Length > 0 ? windowTitle : WinPlatform.Identity.Name;
    }

    internal Task<string?> Share(ShareContent content)
    {
        if (_session is { } current)
        {
            // Where the sheet can't say it was dismissed, a share it asked for may long be over: this one takes its place.
            if (!current.Asked || current.HearsCancel) throw new InvalidOperationException("A share menu of this view is up already.");
            End(current, current.Chosen, null);
        }
        var session = new Session(this, content);
        _session = session;
        WasAsked = false;
        if (content.Files.Count == 0) Open(session);
        else session.FindItems();
        return session.Task;
    }

    // The sheet opens once the files are found: the manager hears it ask for the package.
    private void Open(Session session)
    {
        if (_session != session) return;
        try
        {
            Subscribe();
            var interop = Toasts.Factory<IDataTransferManagerInterop>(Sharing.DataTransferManagerClass, IDataTransferManagerInterop.IID);
            try
            {
                Com.ThrowIfFailed(interop->ShowShareUIForWindow(_window), "IDataTransferManagerInterop::ShowShareUIForWindow");
            }
            finally
            {
                Com.Release(ref interop);
            }
        }
        catch (WindowsException e)
        {
            End(session, null, e);
        }
    }

    private void Subscribe()
    {
        if (_manager is not null) return;
        var interop = Toasts.Factory<IDataTransferManagerInterop>(Sharing.DataTransferManagerClass, IDataTransferManagerInterop.IID);
        IDataTransferManager* manager = null;
        try
        {
            var iid = IDataTransferManager.IID;
            Com.ThrowIfFailed(interop->GetForWindow(_window, &iid, (void**)&manager), "IDataTransferManagerInterop::GetForWindow");
        }
        finally
        {
            Com.Release(ref interop);
        }
        var requested = ComObjects.InterfaceOf<IDataRequestedHandler>(new DataRequestedHandler(this));
        var chosen = ComObjects.InterfaceOf<ITargetApplicationChosenHandler>(new TargetApplicationChosenHandler(this));
        try
        {
            long requestedToken, chosenToken;
            Com.ThrowIfFailed(manager->AddDataRequested(requested, &requestedToken), "IDataTransferManager::add_DataRequested");
            Com.ThrowIfFailed(manager->AddTargetApplicationChosen(chosen, &chosenToken), "IDataTransferManager::add_TargetApplicationChosen");
            _requestedToken = requestedToken;
            _chosenToken = chosenToken;
            _manager = manager;
        }
        catch
        {
            Com.Release(ref manager);
            throw;
        }
        finally
        {
            _ = ((IUnknown*)requested)->Release();
            _ = ((IUnknown*)chosen)->Release();
        }
    }

    // On the UI thread, as the sheet opens: the package filled in with the session's content.
    private void OnDataRequested(IDataRequestedEventArgs* args)
    {
        if (_session is not { } session || session.Asked) return;
        session.Asked = true;
        IDataRequest* request = null;
        IDataPackage* package = null;
        try
        {
            Com.ThrowIfFailed(args->GetRequest(&request), "IDataRequestedEventArgs::get_Request");
            Com.ThrowIfFailed(request->GetData(&package), "IDataRequest::get_Data");
            session.Fill(package);
            WasAsked = true;
        }
        catch (WindowsException e)
        {
            End(session, null, e);
        }
        finally
        {
            Com.Release(ref package);
            Com.Release(ref request);
        }
    }

    private void OnTargetChosen(string name)
    {
        if (_session is not { } session) return;
        session.Chosen = name;
        if (session.EndsWhenChosen) End(session, name, null);
    }

    private void End(Session session, string? chosen, Exception? failure)
    {
        if (_session != session) return;
        _session = null;
        session.Release();
        if (failure is not null) session.Completion.TrySetException(failure);
        else session.Completion.TrySetResult(_closed ? null : chosen);
    }

    /// <summary>The window closed: a share under way completes with null, and the manager's handlers go.</summary>
    internal void Close()
    {
        _closed = true;
        if (_session is { } session) End(session, null, null);
        if (_manager is null) return;
        _ = _manager->RemoveDataRequested(_requestedToken);
        _ = _manager->RemoveTargetApplicationChosen(_chosenToken);
        Com.Release(ref _manager);
    }

    /// <summary>One share: its content, the storage items found for its files, and what the user chose.</summary>
    private sealed class Session(WinShareSheet sheet, ShareContent content)
    {
        private readonly nint[] _items = new nint[content.Files.Count];
        private int _found;

        public TaskCompletionSource<string?> Completion { get; } = new();

        public Task<string?> Task => Completion.Task;

        /// <summary>Whether the sheet asked for the package (once; later requests are another share's, from the system).</summary>
        public bool Asked { get; set; }

        public string? Chosen { get; set; }

        /// <summary>Whether the package says the share was canceled (Windows 10 2004 on).</summary>
        public bool HearsCancel { get; private set; }

        /// <summary>Whether the share ends as the user chooses an app (where the package can't say the share was done).</summary>
        public bool EndsWhenChosen { get; private set; }

        /// <summary>Finds a storage item for each file, asynchronously; the sheet opens once all are found.</summary>
        public void FindItems()
        {
            for (var i = 0; i < content.Files.Count; i++)
            {
                var index = i;
                var path = content.Files[i];
                try
                {
                    StorageItems.Find(path, Directory.Exists(path), (item, failure) => sheet._dispatcher.Post(() => Found(index, item, failure)));
                }
                catch (WindowsException e)
                {
                    sheet.End(this, null, e);
                    return;
                }
            }
        }

        // On the UI thread: one more item found (it is the session's now), or the failure to find it.
        private void Found(int index, nint item, Exception? failure)
        {
            if (sheet._session != this)
            {
                var unwanted = (IUnknown*)item;
                Com.Release(ref unwanted);
                return;
            }
            if (failure is not null)
            {
                sheet.End(this, null, failure);
                return;
            }
            _items[index] = item;
            if (++_found == _items.Length) sheet.Open(this);
        }

        public void Fill(IDataPackage* package)
        {
            IDataPackagePropertySet* properties = null;
            Com.ThrowIfFailed(package->GetProperties(&properties), "IDataPackage::get_Properties");
            try
            {
                using var title = new HString(TitleOf(content, sheet._windowTitle));
                Com.ThrowIfFailed(properties->PutTitle(title.Handle), "IDataPackagePropertySet::put_Title");
            }
            finally
            {
                Com.Release(ref properties);
            }
            if (!string.IsNullOrEmpty(content.Text))
            {
                using var text = new HString(content.Text);
                Com.ThrowIfFailed(package->SetText(text.Handle), "IDataPackage::SetText");
            }
            if (content.Url is { } url) SetWebLink(package, url);
            if (_items.Length > 0)
            {
                var items = ComObjects.InterfaceOf<IStorageItemIterable>(new StorageItems(_items));
                try
                {
                    Com.ThrowIfFailed(package->SetStorageItemsReadOnly(items), "IDataPackage::SetStorageItemsReadOnly");
                }
                finally
                {
                    _ = ((IUnknown*)items)->Release();
                }
            }
            Listen(package);
        }

        // The share ends as the package hears it done (the target's name, which TargetApplicationChosen told before) or
        // canceled.
        private void Listen(IDataPackage* package)
        {
            void Ended(string? chosen) => sheet._dispatcher.Post(() => sheet.End(this, chosen, null));
            var third = Com.Query<IDataPackage, IDataPackage3>(package, IDataPackage3.IID);
            var fourth = Com.Query<IDataPackage, IDataPackage4>(package, IDataPackage4.IID);
            try
            {
                long token;
                if (third is not null)
                {
                    var completed = ComObjects.InterfaceOf<IShareCompletedHandler>(new ShareCompletedHandler(target => Ended(Chosen ?? target)));
                    try
                    {
                        Com.ThrowIfFailed(third->AddShareCompleted(completed, &token), "IDataPackage3::add_ShareCompleted");
                    }
                    finally
                    {
                        _ = ((IUnknown*)completed)->Release();
                    }
                }
                else
                {
                    EndsWhenChosen = true;
                }
                if (fourth is not null)
                {
                    var canceled = ComObjects.InterfaceOf<IShareCanceledHandler>(new ShareCanceledHandler(() => Ended(null)));
                    try
                    {
                        Com.ThrowIfFailed(fourth->AddShareCanceled(canceled, &token), "IDataPackage4::add_ShareCanceled");
                    }
                    finally
                    {
                        _ = ((IUnknown*)canceled)->Release();
                    }
                    HearsCancel = true;
                }
            }
            finally
            {
                Com.Release(ref third);
                Com.Release(ref fourth);
            }
        }

        private static void SetWebLink(IDataPackage* package, Uri url)
        {
            IDataPackage2* second = null;
            var iid = IDataPackage2.IID;
            Com.ThrowIfFailed(((IUnknown*)package)->QueryInterface(&iid, (void**)&second), "IDataPackage::QueryInterface (IDataPackage2)");
            var factory = Toasts.Factory<IUriRuntimeClassFactory>(Sharing.UriClass, IUriRuntimeClassFactory.IID);
            void* uri = null;
            try
            {
                using var spelled = new HString(url.AbsoluteUri);
                Com.ThrowIfFailed(factory->CreateUri(spelled.Handle, &uri), "IUriRuntimeClassFactory::CreateUri");
                Com.ThrowIfFailed(second->SetWebLink(uri), "IDataPackage2::SetWebLink");
            }
            finally
            {
                var held = (IUnknown*)uri;
                Com.Release(ref held);
                Com.Release(ref factory);
                Com.Release(ref second);
            }
        }

        /// <summary>Lets go of the items found: the package holds its own references to those it took.</summary>
        public void Release()
        {
            for (var i = 0; i < _items.Length; i++)
            {
                var item = (IUnknown*)_items[i];
                _items[i] = 0;
                Com.Release(ref item);
            }
        }
    }

    [GeneratedComClass]
    private sealed partial class DataRequestedHandler(WinShareSheet sheet) : IDataRequestedHandler, IAgileObject
    {
        public int Invoke(void* sender, IDataRequestedEventArgs* args)
        {
            // Raised on the window's thread, the UI thread, as ShowShareUIForWindow asks.
            if (args is not null) sheet.OnDataRequested(args);
            return Ole32.NOERROR;
        }
    }

    [GeneratedComClass]
    private sealed partial class TargetApplicationChosenHandler(WinShareSheet sheet) : ITargetApplicationChosenHandler, IAgileObject
    {
        public int Invoke(void* sender, ITargetApplicationChosenEventArgs* args)
        {
            nint name = 0;
            if (args is null || args->GetApplicationName(&name) < 0) return Ole32.NOERROR;
            var chosen = Toasts.TakeString(name);
            sheet._dispatcher.Post(() => sheet.OnTargetChosen(chosen));
            return Ole32.NOERROR;
        }
    }

    [GeneratedComClass]
    private sealed partial class ShareCanceledHandler(Action canceled) : IShareCanceledHandler, IAgileObject
    {
        public int Invoke(void* sender, void* args)
        {
            canceled();
            return Ole32.NOERROR;
        }
    }

    [GeneratedComClass]
    private sealed partial class ShareCompletedHandler(Action<string?> completed) : IShareCompletedHandler, IAgileObject
    {
        public int Invoke(void* sender, IShareCompletedEventArgs* args)
        {
            string? target = null;
            IShareTargetInfo* info = null;
            if (args is not null && args->GetShareTarget(&info) >= 0 && info is not null)
            {
                nint id = 0;
                if (info->GetAppUserModelId(&id) >= 0) target = Toasts.TakeString(id) is { Length: > 0 } named ? named : null;
                Com.Release(ref info);
            }
            completed(target);
            return Ole32.NOERROR;
        }
    }
}

/// <summary>
/// Storage items for the package (<c>IIterable&lt;IStorageItem&gt;</c>), holding a reference to each until collected,
/// and finding them by path (<see cref="Find"/>).
/// </summary>
[GeneratedComClass]
internal sealed unsafe partial class StorageItems : IStorageItemIterable, IAgileObject
{
    private readonly nint[] _items;

    internal StorageItems(nint[] items)
    {
        _items = [.. items];
        foreach (var item in _items) _ = ((IUnknown*)item)->AddRef();
    }

    ~StorageItems()
    {
        foreach (var item in _items) _ = ((IUnknown*)item)->Release();
    }

    /// <summary>
    /// Finds the file (or folder, <paramref name="folder"/>) at <paramref name="path"/>, asynchronously: <paramref name="found"/>
    /// hears, on a thread of the system's, the item as its <c>IStorageItem</c> (a reference it owns) or the failure.
    /// </summary>
    /// <exception cref="WindowsException">The search couldn't start.</exception>
    internal static void Find(string path, bool folder, Action<nint, Exception?> found)
    {
        using var spelled = new HString(path);
        IAsyncOperationOfStorageItem* operation = null;
        if (folder)
        {
            var statics = Toasts.Factory<IStorageFolderStatics>(Sharing.StorageFolderClass, IStorageFolderStatics.IID);
            try
            {
                Com.ThrowIfFailed(statics->GetFolderFromPathAsync(spelled.Handle, &operation), "StorageFolder.GetFolderFromPathAsync");
            }
            finally
            {
                Com.Release(ref statics);
            }
        }
        else
        {
            var statics = Toasts.Factory<IStorageFileStatics>(Sharing.StorageFileClass, IStorageFileStatics.IID);
            try
            {
                Com.ThrowIfFailed(statics->GetFileFromPathAsync(spelled.Handle, &operation), "StorageFile.GetFileFromPathAsync");
            }
            finally
            {
                Com.Release(ref statics);
            }
        }
        var completed = new FoundHandler(found);
        var handler = folder
            ? ComObjects.InterfaceOf<IStorageFolderCompletedHandler>(completed)
            : ComObjects.InterfaceOf<IStorageFileCompletedHandler>(completed);
        try
        {
            Com.ThrowIfFailed(operation->PutCompleted(handler), "IAsyncOperation::put_Completed");
        }
        finally
        {
            _ = ((IUnknown*)handler)->Release();
            Com.Release(ref operation);
        }
    }

    public int GetIids(uint* count, Guid** iids)
    {
        *count = 0;
        *iids = null;
        return Ole32.NOERROR;
    }

    public int GetRuntimeClassName(nint* name)
    {
        *name = 0;
        return Ole32.NOERROR;
    }

    public int GetTrustLevel(int* level)
    {
        *level = 0;
        return Ole32.NOERROR;
    }

    public int First(void** iterator)
    {
        *iterator = ComObjects.InterfaceOf<IStorageItemIterator>(new Iterator(this));
        return Ole32.NOERROR;
    }

    [GeneratedComClass]
    private sealed partial class Iterator(StorageItems items) : IStorageItemIterator, IAgileObject
    {
        private int _index;

        public int GetIids(uint* count, Guid** iids)
        {
            *count = 0;
            *iids = null;
            return Ole32.NOERROR;
        }

        public int GetRuntimeClassName(nint* name)
        {
            *name = 0;
            return Ole32.NOERROR;
        }

        public int GetTrustLevel(int* level)
        {
            *level = 0;
            return Ole32.NOERROR;
        }

        public int GetCurrent(void** item)
        {
            *item = null;
            if (_index >= items._items.Length) return Ole32.E_BOUNDS;
            return Item(_index, item);
        }

        public int GetHasCurrent(byte* has)
        {
            *has = (byte)(_index < items._items.Length ? 1 : 0);
            return Ole32.NOERROR;
        }

        public int MoveNext(byte* has)
        {
            if (_index < items._items.Length) _index++;
            *has = (byte)(_index < items._items.Length ? 1 : 0);
            return Ole32.NOERROR;
        }

        public int GetMany(uint capacity, void** found, uint* count)
        {
            var taken = 0u;
            while (taken < capacity && _index < items._items.Length)
            {
                var hr = Item(_index, &found[taken]);
                if (hr < 0) return hr;
                taken++;
                _index++;
            }
            *count = taken;
            return Ole32.NOERROR;
        }

        // The item at the index as its IStorageItem, a reference the caller owns.
        private int Item(int index, void** item)
        {
            var iid = IStorageItem.IID;
            return ((IUnknown*)items._items[index])->QueryInterface(&iid, item);
        }
    }

    [GeneratedComClass]
    private sealed partial class FoundHandler(Action<nint, Exception?> found) : IStorageFileCompletedHandler, IStorageFolderCompletedHandler, IAgileObject
    {
        public int Invoke(IAsyncOperationOfStorageItem* operation, int status)
        {
            void* result = null;
            var hr = operation->GetResults(&result);
            if (hr >= 0 && status == Sharing.AsyncStatusCompleted && result is not null)
            {
                void* item = null;
                var iid = IStorageItem.IID;
                hr = ((IUnknown*)result)->QueryInterface(&iid, &item);
                _ = ((IUnknown*)result)->Release();
                if (hr >= 0)
                {
                    found((nint)item, null);
                    return Ole32.NOERROR;
                }
            }
            else if (result is not null)
            {
                _ = ((IUnknown*)result)->Release();
            }
            found(0, Com.Failure(hr < 0 ? hr : Ole32.E_FAIL, "finding a shared file (IAsyncOperation::GetResults)"));
            return Ole32.NOERROR;
        }
    }
}

/// <summary>Marks an object callable from any thread, unmarshalled (<c>IAgileObject</c>): the Windows Runtime's delegates are.</summary>
[GeneratedComInterface]
[Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
internal partial interface IAgileObject;

/// <summary>The share sheet asks for what to share (<c>TypedEventHandler&lt;DataTransferManager, DataRequestedEventArgs&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("ec6f9cc8-46d0-5e0e-b4d2-7d7773ae37a0")]
internal unsafe partial interface IDataRequestedHandler
{
    [PreserveSig]
    int Invoke(void* sender, IDataRequestedEventArgs* args);
}

/// <summary>The user chose an app to share to (<c>TypedEventHandler&lt;DataTransferManager, TargetApplicationChosenEventArgs&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("c4ac1ba2-7851-5a44-bc8d-3d7c713f1f41")]
internal unsafe partial interface ITargetApplicationChosenHandler
{
    [PreserveSig]
    int Invoke(void* sender, ITargetApplicationChosenEventArgs* args);
}

/// <summary>A package's share was canceled (<c>TypedEventHandler&lt;DataPackage, object&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("c156b0c3-1cbc-5ca4-901c-62c5a8ca5cb5")]
internal unsafe partial interface IShareCanceledHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

/// <summary>A share was done (<c>TypedEventHandler&lt;DataPackage, ShareCompletedEventArgs&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("f8f7e24a-56fe-58df-bc15-2365aec03966")]
internal unsafe partial interface IShareCompletedHandler
{
    [PreserveSig]
    int Invoke(void* sender, IShareCompletedEventArgs* args);
}

/// <summary>A file was found (<c>AsyncOperationCompletedHandler&lt;StorageFile&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("e521c894-2c26-5946-9e61-2b5e188d01ed")]
internal unsafe partial interface IStorageFileCompletedHandler
{
    [PreserveSig]
    int Invoke(IAsyncOperationOfStorageItem* operation, int status);
}

/// <summary>A folder was found (<c>AsyncOperationCompletedHandler&lt;StorageFolder&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("c211026e-9e63-5452-ba54-3a07d6a96874")]
internal unsafe partial interface IStorageFolderCompletedHandler
{
    [PreserveSig]
    int Invoke(IAsyncOperationOfStorageItem* operation, int status);
}

/// <summary>Storage items (<c>IIterable&lt;IStorageItem&gt;</c>), after <c>IInspectable</c>'s methods.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("bb8b8418-65d1-544b-b083-6d172f568c73")]
internal unsafe partial interface IStorageItemIterable
{
    [PreserveSig]
    int GetIids(uint* count, Guid** iids);

    [PreserveSig]
    int GetRuntimeClassName(nint* name);

    [PreserveSig]
    int GetTrustLevel(int* level);

    [PreserveSig]
    int First(void** iterator);
}

/// <summary>Going through storage items (<c>IIterator&lt;IStorageItem&gt;</c>), after <c>IInspectable</c>'s methods.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("05b487c2-3830-5d3c-98da-25fa11542dbd")]
internal unsafe partial interface IStorageItemIterator
{
    [PreserveSig]
    int GetIids(uint* count, Guid** iids);

    [PreserveSig]
    int GetRuntimeClassName(nint* name);

    [PreserveSig]
    int GetTrustLevel(int* level);

    [PreserveSig]
    int GetCurrent(void** item);

    [PreserveSig]
    int GetHasCurrent(byte* has);

    [PreserveSig]
    int MoveNext(byte* has);

    [PreserveSig]
    int GetMany(uint capacity, void** items, uint* count);
}
