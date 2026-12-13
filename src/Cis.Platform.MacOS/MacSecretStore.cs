using System.Text;
using Cis.Interop.ObjC;
using static Cis.Interop.ObjC.CoreFoundation;

namespace Cis.Platform.MacOS;

/// <summary>
/// The user's keychain as the platform's secret store: each secret a generic password item (<c>kSecClassGenericPassword</c>)
/// named by its service and account, the secret its data in UTF-8.
/// </summary>
/// <remarks>
/// <para>
/// The file-based keychain, which the user's login keychain is: the data protection keychain takes an entitlement that
/// an app signed ad hoc, or run by <c>dotnet</c>, doesn't have (<c>errSecMissingEntitlement</c>). An item's access list
/// names the app that saved it; another (an app rebuilt, so signed anew) is let use it once the user allows it, which
/// the system asks while the call waits, off the UI thread.
/// </para>
/// <para>
/// A secret is never written into an item already there: one of the name may be another app's, made with an access list
/// that lets it read what goes in (and lets this app write without asking). Keeping a secret deletes any item of the name
/// and adds its own, whose access list the system makes naming this app alone, so only this app reads it without the
/// user allowing it. Deleting an item another app made (an earlier build signed ad hoc too, whose signature differs) is
/// the system's to allow: where it refuses (as it does with its questions to the user turned off, errSecInvalidOwnerEdit),
/// keeping the secret fails and the item is left as it is, as forgetting it does. An item read is taken as it is: one
/// another app planted gives this app a value it chose, but never shows that app a secret.
/// </para>
/// </remarks>
internal sealed unsafe class MacSecretStore : ISecretStore
{
    /// <summary>How many times an item of the name is deleted to add the secret's own before keeping it fails.</summary>
    private const int ReplaceAttempts = 3;

    private readonly nint _keychain;

    /// <param name="keychain">
    /// A keychain (<c>SecKeychainRef</c>) to keep the items in and find them in alone, which the caller keeps alive; 0
    /// for the user's (the default keychain, searched with the user's search list). Tests give a keychain of their own,
    /// so they never touch the user's.
    /// </param>
    internal MacSecretStore(nint keychain = 0)
    {
        _keychain = keychain;
    }

    public Task<string?> GetAsync(string service, string account)
    {
        CheckName(service, account);
        return Task.Run(() => Get(service, account));
    }

    public Task SetAsync(string service, string account, string secret)
    {
        CheckName(service, account);
        ArgumentNullException.ThrowIfNull(secret);
        return Task.Run(() => Set(service, account, secret));
    }

    public Task<bool> RemoveAsync(string service, string account)
    {
        CheckName(service, account);
        return Task.Run(() => Remove(service, account));
    }

    private static void CheckName(string service, string account)
    {
        ArgumentException.ThrowIfNullOrEmpty(service);
        ArgumentException.ThrowIfNullOrEmpty(account);
    }

    internal string? Get(string service, string account)
    {
        using var query = Item(service, account, forSearch: true);
        query.Add(Security.Constant("kSecReturnData"), Frameworks.ReadPointerConstant(Frameworks.CoreFoundationHandle, "kCFBooleanTrue"));
        query.Add(Security.Constant("kSecMatchLimit"), Security.Constant("kSecMatchLimitOne"));
        nint result;
        var status = Security.SecItemCopyMatching(query.Create(), &result);
        if (status == Security.ItemNotFound) return null;
        ThrowIfFailed(status, "read", service);
        try
        {
            return ToArray(result) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;
        }
        finally
        {
            CFRelease(result);
        }
    }

    internal void Set(string service, string account, string secret)
    {
        var data = CreateData(Encoding.UTF8.GetBytes(secret));
        try
        {
            using var item = Item(service, account, forSearch: false);
            item.Add(Security.Constant("kSecValueData"), data);
            // Added afresh, never updated (see the remarks); another made between the delete and the add is deleted in
            // turn, a few times before giving up.
            for (var attempt = 0; ; attempt++)
            {
                var status = Security.SecItemAdd(item.Create(), null);
                if (status != Security.DuplicateItem || attempt == ReplaceAttempts)
                {
                    ThrowIfFailed(status, "keep", service);
                    return;
                }
                using var query = Item(service, account, forSearch: true);
                status = Security.SecItemDelete(query.Create());
                if (status != Security.ItemNotFound) ThrowIfFailed(status, "replace", service);
            }
        }
        finally
        {
            CFRelease(data);
        }
    }

    internal bool Remove(string service, string account)
    {
        using var query = Item(service, account, forSearch: true);
        var status = Security.SecItemDelete(query.Create());
        if (status == Security.ItemNotFound) return false;
        ThrowIfFailed(status, "forget", service);
        return true;
    }

    /// <summary>
    /// The attributes naming the item of <paramref name="service"/> and <paramref name="account"/>: to find it (in the
    /// store's keychain alone, if it has one) or to add it (to that keychain).
    /// </summary>
    private Attributes Item(string service, string account, bool forSearch)
    {
        var item = new Attributes();
        item.Add(Security.Constant("kSecClass"), Security.Constant("kSecClassGenericPassword"));
        item.AddOwned(Security.Constant("kSecAttrService"), CreateString(service));
        item.AddOwned(Security.Constant("kSecAttrAccount"), CreateString(account));
        if (_keychain != 0)
        {
            if (forSearch)
            {
                var keychain = _keychain;
                item.AddOwned(Security.Constant("kSecMatchSearchList"), CFArrayCreate(0, &keychain, 1, TypeArrayCallBacks));
            }
            else
            {
                item.Add(Security.Constant("kSecUseKeychain"), _keychain);
            }
        }
        return item;
    }

    private static void ThrowIfFailed(int status, string doing, string service)
    {
        if (status == Security.Success) return;
        throw new SecretStoreException($"The keychain couldn't {doing} the secret for “{service}”: {Security.Describe(status)}", status);
    }

    /// <summary>A dictionary's keys and values as they are gathered; the values made for it are released with it.</summary>
    private sealed class Attributes : IDisposable
    {
        private readonly List<(nint Key, nint Value)> _pairs = [];
        private readonly List<nint> _owned = [];
        private nint _dictionary;

        public void Add(nint key, nint value) => _pairs.Add((key, value));

        public void AddOwned(nint key, nint value)
        {
            _owned.Add(value);
            Add(key, value);
        }

        /// <summary>The dictionary (owned by this), made once.</summary>
        public nint Create()
        {
            if (_dictionary == 0) _dictionary = CreateDictionary(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_pairs));
            return _dictionary;
        }

        public void Dispose()
        {
            if (_dictionary != 0) CFRelease(_dictionary);
            foreach (var value in _owned) CFRelease(value);
        }
    }
}
