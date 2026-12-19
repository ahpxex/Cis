using Cis.Interop.Windows;
using Microsoft.Win32;
using static Cis.Interop.Windows.RecentDocuments;

namespace Cis.Platform.Windows;

/// <summary>
/// The documents the user opened with the app lately (<see cref="IRecentDocuments"/>), as Windows keeps them by the
/// app's user model id: in its jump list's Recent category and among the user's recent items in Explorer.
/// </summary>
/// <remarks>
/// <para>
/// Added with <c>SHAddToRecentDocs</c> under the app's id, read back with <c>IApplicationDocumentLists</c> (the latest
/// first), and emptied with <c>IApplicationDestinations::RemoveAllDestinations</c>, which leaves the user's recent items
/// in Explorer as they are (they are the user's, as Finder's Recents are on macOS). Windows lists a document in the jump
/// list only for an app it opens that type with, so there is a list only for an app that declares the documents it opens
/// (<c>CisDocumentType</c>), running as its own executable with its id, and allowed to write the shell's keys, which make
/// it their app (see <see cref="Create"/>): as on macOS outside a bundle that declares them, none otherwise.
/// </para>
/// <para>
/// How many the jump list shows is the user's (<c>Start_JumpListItems</c>, ten unless changed). Where the user's
/// settings keep the shell from tracking what was opened (the privacy setting, a policy), nothing is added and the list
/// reads empty.
/// </para>
/// </remarks>
internal sealed unsafe class WinRecentDocuments : IRecentDocuments
{
    private const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const int DefaultCapacity = 10;

    private readonly string _appId;

    /// <summary>The list of the app <paramref name="appId"/> names (the window tests use an id of their own).</summary>
    internal WinRecentDocuments(string appId) => _appId = appId;

    /// <summary>
    /// The app's list, where it can have one: with its own id and executable, allowed to write the shell's keys, and
    /// declaring the documents it opens (<paramref name="owner"/> is the app's name, which the declarations are read for).
    /// </summary>
    internal static WinRecentDocuments? Create(string owner) =>
        WinPlatform.AppId is { } appId && WinSystemRun.RegisteringExecutable() is not null
        && WinDocumentTypes.Declared(AppContext.GetData, owner).Count > 0
            ? new WinRecentDocuments(appId)
            : null;

    public IReadOnlyList<string> Paths
    {
        get
        {
            var paths = new List<string>();
            IApplicationDocumentLists* lists = null;
            var clsid = CLSID_ApplicationDocumentLists;
            var iid = IApplicationDocumentLists.IID;
            if (Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&lists) < 0) return paths;
            IObjectArray* items = null;
            try
            {
                fixed (char* id = _appId)
                    if (lists->SetAppID(id) < 0) return paths;
                var arrayId = IObjectArray.IID;
                if (lists->GetList(ADLT_RECENT, (uint)Capacity, &arrayId, (void**)&items) < 0 || items is null) return paths;
                uint count;
                if (items->GetCount(&count) < 0) return paths;
                var itemId = IShellItem.IID;
                for (var i = 0u; i < count; i++)
                {
                    IShellItem* item = null;
                    if (items->GetAt(i, &itemId, (void**)&item) < 0 || item is null) continue;
                    if (item->FileSystemPath() is { } path) paths.Add(path);
                    Com.Release(ref item);
                }
                return paths;
            }
            finally
            {
                Com.Release(ref items);
                Com.Release(ref lists);
            }
        }
    }

    public int Capacity
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey);
            return key?.GetValue("Start_JumpListItems") is int count && count > 0 ? count : DefaultCapacity;
        }
    }

    public void Add(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        IShellItem* item = null;
        var iid = IShellItem.IID;
        if (FileDialogs.SHCreateItemFromParsingName(path, 0, &iid, (void**)&item) < 0 || item is null) return;
        try
        {
            fixed (char* id = _appId)
            {
                var info = new SHARDAPPIDINFO { psi = item, pszAppID = id };
                SHAddToRecentDocs(SHARD_APPIDINFO, &info);
            }
        }
        finally
        {
            Com.Release(ref item);
        }
    }

    public void Clear()
    {
        IApplicationDestinations* destinations = null;
        var clsid = CLSID_ApplicationDestinations;
        var iid = IApplicationDestinations.IID;
        if (Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&destinations) < 0) return;
        try
        {
            fixed (char* id = _appId)
                if (destinations->SetAppID(id) < 0) return;
            _ = destinations->RemoveAllDestinations();
        }
        finally
        {
            Com.Release(ref destinations);
        }
    }
}
