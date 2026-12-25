using System.Collections.Concurrent;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Taskbar;

namespace Cis.Platform.Windows;

/// <summary>An entry of the jump list: a command's text, its id (<see cref="WinShellMenuItem.Id"/>) and its tooltip.</summary>
internal sealed record JumpListEntry(string Title, int Id, string ToolTip = "");

/// <summary>A category of the jump list: a submenu's text and its commands.</summary>
internal sealed record JumpListCategory(string Name, IReadOnlyList<JumpListEntry> Entries);

/// <summary>
/// What the jump list shows: the tasks (null: a separator), the categories above them, and whether the shell's Recent
/// category of the documents opened lately (<see cref="WinRecentDocuments"/>) is among them, as a list of the app's own
/// leaves it out unless it says so.
/// </summary>
internal sealed record JumpListContent(IReadOnlyList<JumpListEntry?> Tasks, IReadOnlyList<JumpListCategory> Categories, bool Recent = false)
{
    public bool IsEmpty => Tasks.Count == 0 && Categories.Count == 0;
}

/// <summary>
/// Writes the app's jump list (<c>ICustomDestinationList</c>) on a thread of its own, a single-threaded apartment, in
/// the order it is asked: the shell writes the list to a file and may take its time, which is no frame's to wait for.
/// </summary>
/// <remarks>
/// <para>
/// Each entry is a shell link to the executable with <see cref="WinSystemRun.TileCommandSwitch"/> and the command's
/// value (<see cref="WinPlatform.TileCommandValue"/>), titled with its text, described by its tooltip, its icon the executable's.
/// </para>
/// <para>
/// The user may take an entry of a category off the list, and the shell refuses a category that holds it again: the
/// entries the shell says were taken off are left out. Where the user's settings keep the shell from tracking what was
/// opened (the privacy setting, a policy), it refuses categories altogether: their entries then go among the tasks, after
/// a separator each (<see cref="CategoriesShownAsTasks"/>).
/// </para>
/// </remarks>
internal sealed unsafe class WinJumpList : IDisposable
{
    /// <summary>The most characters the shell takes for an entry's description: it refuses a task with more.</summary>
    private const int LongestDescription = 259;

    private const int AccessDenied = unchecked((int)0x80070005);

    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _thread;
    // The worker's own, but read by the tests between the tasks it completes.
    private volatile string? _lastFailure;
    private volatile bool _categoriesShownAsTasks;
    private volatile bool _written;
    private string? _appId;
    private string? _executable;

    internal WinJumpList()
    {
        _thread = new Thread(Work) { IsBackground = true, Name = "Cis jump list" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>The last failure of a call to the shell, for the tests and the log; null while none failed.</summary>
    internal string? LastFailure => _lastFailure;

    /// <summary>Whether the last list written showed its categories' entries among the tasks, the shell refusing categories.</summary>
    internal bool CategoriesShownAsTasks => _categoriesShownAsTasks;

    /// <summary>Whether a list is written, not deleted since.</summary>
    internal bool IsWritten => _written;

    /// <summary>The executable the list written starts; null while none is written.</summary>
    internal string? Executable => _written ? _executable : null;

    /// <summary>
    /// Writes <paramref name="content"/> as the jump list of the app <paramref name="appId"/> names (null: the process's
    /// own), its entries starting <paramref name="executable"/>; deletes the list when the content is empty, the one
    /// written or, with <paramref name="deleteAny"/>, whichever the app has.
    /// </summary>
    internal Task Write(JumpListContent content, string executable, string? appId, bool deleteAny = false) =>
        Run(() => WriteNow(content, executable, appId, deleteAny));

    /// <summary>Deletes the list written, under the id it was written under.</summary>
    internal Task Delete() => Run(DeleteWritten);

    /// <summary>Deletes whatever list the app <paramref name="appId"/> names has: one a run that ended without deleting it left.</summary>
    internal Task DeleteAny(string? appId) => Run(() => DeleteList(appId));

    /// <summary>Finishes what it was asked, then ends its thread (waiting at most a few seconds for the shell).</summary>
    public void Dispose()
    {
        if (_work.IsAddingCompleted) return;
        _work.CompleteAdding();
        _ = _thread.Join(TimeSpan.FromSeconds(5));
    }

    private Task Run(Action work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _work.Add(() =>
            {
                try
                {
                    work();
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            });
        }
        catch (InvalidOperationException)
        {
            // Disposed: the platform stopped, and the list with it.
            done.SetResult();
        }
        return done.Task;
    }

    private void Work()
    {
        foreach (var work in _work.GetConsumingEnumerable()) work();
        _work.Dispose();
    }

    private void Check(int hr, string call)
    {
        if (hr < 0) _lastFailure = Com.Failure(hr, call).Message;
    }

    private void WriteNow(JumpListContent content, string executable, string? appId, bool deleteAny)
    {
        if (_written && (_appId != appId || _executable != executable)) DeleteWritten();
        if (content.IsEmpty)
        {
            if (deleteAny) DeleteList(appId);
            else DeleteWritten();
            return;
        }
        var list = Create();
        if (list is null) return;
        try
        {
            SetAppId(list, appId);
            if (!Begin(list, executable, out var removed)) return;
            var tasks = content.Tasks;
            var categories = content.Categories
                .Select(category => category with { Entries = [.. category.Entries.Where(entry => !removed.Contains(Arguments(entry.Id)))] })
                .Where(category => category.Entries.Count > 0)
                .ToList();
            var folded = false;
            if (!AppendCategories(list, executable, categories))
            {
                // Refused: the entries go among the tasks, in a list begun again.
                _ = list->AbortList();
                if (!Begin(list, executable, out _)) return;
                tasks = Fold(tasks, categories);
                folded = true;
            }
            // Refused, as categories are, where the shell doesn't track what was opened: then there is nothing to show.
            if (content.Recent && !folded && list->AppendKnownCategory(RecentDocuments.KDC_RECENT) is var known && known < 0 && known != AccessDenied)
                Check(known, "ICustomDestinationList::AppendKnownCategory");
            if (tasks.Count > 0)
            {
                var collection = Links(executable, tasks);
                if (collection is null)
                {
                    _ = list->AbortList();
                    return;
                }
                var hr = list->AddUserTasks(collection);
                _ = ((IUnknown*)collection)->Release();
                if (hr < 0)
                {
                    Check(hr, "ICustomDestinationList::AddUserTasks");
                    _ = list->AbortList();
                    return;
                }
            }
            var committed = list->CommitList();
            Check(committed, "ICustomDestinationList::CommitList");
            if (committed < 0) return;
            _written = true;
            _appId = appId;
            _executable = executable;
            _categoriesShownAsTasks = folded;
        }
        finally
        {
            Com.Release(ref list);
        }
    }

    /// <summary>Begins a list; <paramref name="removed"/> is the arguments of the entries the user took off the last.</summary>
    private bool Begin(ICustomDestinationList* list, string executable, out HashSet<string> removed)
    {
        removed = [];
        uint slots;
        var iid = IObjectArray.IID;
        IObjectArray* taken = null;
        var hr = list->BeginList(&slots, &iid, (void**)&taken);
        if (taken is not null)
        {
            ReadArguments(taken, executable, removed);
            Com.Release(ref taken);
        }
        Check(hr, "ICustomDestinationList::BeginList");
        return hr >= 0;
    }

    /// <summary>Adds the arguments of the links in <paramref name="links"/> that start <paramref name="executable"/> to <paramref name="arguments"/>.</summary>
    private static void ReadArguments(IObjectArray* links, string executable, HashSet<string> arguments)
    {
        uint count;
        if (links->GetCount(&count) < 0) return;
        var iid = IShellLinkW.IID;
        var text = stackalloc char[1024];
        for (var i = 0u; i < count; i++)
        {
            IShellLinkW* link = null;
            if (links->GetAt(i, &iid, (void**)&link) < 0 || link is null) continue;
            if (link->GetPath(text, 1024, null, 0) == 0 && new string(text).Equals(executable, StringComparison.OrdinalIgnoreCase)
                && link->GetArguments(text, 1024) >= 0)
            {
                _ = arguments.Add(new string(text));
            }
            Com.Release(ref link);
        }
    }

    /// <summary>Appends <paramref name="categories"/>; false if the shell refused one (the list is then to be begun again).</summary>
    private bool AppendCategories(ICustomDestinationList* list, string executable, List<JumpListCategory> categories)
    {
        foreach (var category in categories)
        {
            var collection = Links(executable, [.. category.Entries]);
            if (collection is null) return false;
            int hr;
            fixed (char* name = category.Name.Length > 0 ? category.Name : " ")
                hr = list->AppendCategory(name, collection);
            _ = ((IUnknown*)collection)->Release();
            // Refused where the shell doesn't track what was opened: not a failure, the entries go among the tasks.
            if (hr == AccessDenied) return false;
            if (hr < 0)
            {
                Check(hr, "ICustomDestinationList::AppendCategory");
                return false;
            }
        }
        return true;
    }

    /// <summary>The tasks, then each category's entries after a separator.</summary>
    private static List<JumpListEntry?> Fold(IReadOnlyList<JumpListEntry?> tasks, List<JumpListCategory> categories)
    {
        var folded = new List<JumpListEntry?>(tasks);
        foreach (var category in categories)
        {
            if (folded.Count > 0) folded.Add(null);
            folded.AddRange(category.Entries);
        }
        return folded;
    }

    /// <summary>The arguments of the entry for the command <paramref name="id"/>.</summary>
    internal static string Arguments(int id) => $"{WinSystemRun.TileCommandSwitch} \"{WinPlatform.TileCommandValue(id)}\"";

    private void DeleteWritten()
    {
        if (!_written) return;
        _written = false;
        DeleteList(_appId);
    }

    private void DeleteList(string? appId)
    {
        var (hr, call) = DeleteListOf(appId);
        Check(hr, call);
    }

    /// <summary>
    /// Deletes the jump list of the app <paramref name="appId"/> (the process's own for null) on the calling thread, which
    /// has initialized COM (the writer's thread; the uninstall's, <see cref="WinUninstall"/>): what the call that failed
    /// answered, or 0 if none failed.
    /// </summary>
    internal static (int Result, string Call) DeleteListOf(string? appId)
    {
        ICustomDestinationList* list = null;
        var clsid = CLSID_DestinationList;
        var iid = ICustomDestinationList.IID;
        var hr = Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&list);
        if (hr < 0) return (hr, "the jump list (ICustomDestinationList)");
        fixed (char* id = appId)
            hr = list->DeleteList(id);
        Com.Release(ref list);
        return (hr, "ICustomDestinationList::DeleteList");
    }

    private ICustomDestinationList* Create()
    {
        ICustomDestinationList* list = null;
        var clsid = CLSID_DestinationList;
        var iid = ICustomDestinationList.IID;
        var hr = Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&list);
        Check(hr, "the jump list (ICustomDestinationList)");
        return hr < 0 ? null : list;
    }

    /// <summary>The app user model id <paramref name="appId"/> on <paramref name="list"/>; none for null (the process's own).</summary>
    private void SetAppId(ICustomDestinationList* list, string? appId)
    {
        if (appId is null) return;
        fixed (char* id = appId)
            Check(list->SetAppID(id), "ICustomDestinationList::SetAppID");
    }

    /// <summary>A collection of a shell link for each of <paramref name="entries"/> (null: a separator); null if one couldn't be made.</summary>
    private IObjectCollection* Links(string executable, IReadOnlyList<JumpListEntry?> entries)
    {
        IObjectCollection* collection = null;
        var clsid = CLSID_EnumerableObjectCollection;
        var iid = IObjectCollection.IID;
        var hr = Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&collection);
        if (hr < 0)
        {
            Check(hr, "the jump list's collection (IObjectCollection)");
            return null;
        }
        foreach (var entry in entries)
        {
            var link = Link(executable, entry);
            if (link is null)
            {
                Com.Release(ref collection);
                return null;
            }
            hr = collection->AddObject(link);
            _ = ((IUnknown*)link)->Release();
            if (hr < 0)
            {
                Check(hr, "IObjectCollection::AddObject");
                Com.Release(ref collection);
                return null;
            }
        }
        return collection;
    }

    /// <summary>The shell link for <paramref name="entry"/> (null: a separator).</summary>
    private IShellLinkW* Link(string executable, JumpListEntry? entry)
    {
        IShellLinkW* link = null;
        var clsid = Shell32.CLSID_ShellLink;
        var iid = IShellLinkW.IID;
        var hr = Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&link);
        if (hr < 0)
        {
            Check(hr, "a jump list entry (IShellLinkW)");
            return null;
        }
        IPropertyStore* properties = null;
        try
        {
            fixed (char* path = executable)
            {
                hr = link->SetPath(path);
                if (hr >= 0 && entry is not null) hr = link->SetIconLocation(path, 0);
            }
            if (hr >= 0 && entry is not null)
            {
                fixed (char* arguments = Arguments(entry.Id))
                    hr = link->SetArguments(arguments);
            }
            if (hr >= 0 && entry is { ToolTip.Length: > 0 })
            {
                fixed (char* description = entry.ToolTip.Length <= LongestDescription ? entry.ToolTip : string.Concat(entry.ToolTip.AsSpan(0, LongestDescription - 1), "…"))
                    hr = link->SetDescription(description);
            }
            var storeIid = IPropertyStore.IID;
            if (hr >= 0) hr = ((IUnknown*)link)->QueryInterface(&storeIid, (void**)&properties);
            if (hr >= 0)
            {
                PROPVARIANT value;
                if (entry is null)
                {
                    value = new PROPVARIANT { vt = VT_BOOL, boolVal = -1 };
                    var key = PKEY_AppUserModel_IsDestListSeparator;
                    hr = properties->SetValue(&key, &value);
                }
                else
                {
                    fixed (char* title = entry.Title.Length > 0 ? entry.Title : " ")
                    {
                        value = new PROPVARIANT { vt = VT_LPWSTR, pwszVal = title };
                        var key = PKEY_Title;
                        hr = properties->SetValue(&key, &value);
                    }
                }
                if (hr >= 0) hr = properties->Commit();
            }
            if (hr < 0)
            {
                Check(hr, "a jump list entry");
                Com.Release(ref link);
                return null;
            }
            return link;
        }
        finally
        {
            Com.Release(ref properties);
        }
    }
}
