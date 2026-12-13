using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// Bindings to the parts of the Security framework the backends use: the keychain's items (<c>SecItem</c>), found and
/// changed through dictionaries of the attribute keys below.
/// </summary>
/// <remarks>
/// The <c>SecItem</c> functions may block until the user answers the system's question whether the app may use an
/// item, so they are called on a thread other than the UI thread. They are safe to call from any thread.
/// </remarks>
internal static unsafe partial class Security
{
    /// <summary><c>errSecSuccess</c>.</summary>
    public const int Success = 0;

    /// <summary><c>errSecItemNotFound</c>: no item matched.</summary>
    public const int ItemNotFound = -25300;

    /// <summary><c>errSecDuplicateItem</c>: an item with the same name is there already.</summary>
    public const int DuplicateItem = -25299;

    [LibraryImport(Frameworks.Security)]
    public static partial int SecItemAdd(nint attributes, nint* result);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecItemCopyMatching(nint query, nint* result);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecItemUpdate(nint query, nint attributesToUpdate);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecItemDelete(nint query);

    /// <summary>The system's words for <paramref name="status"/> (a <c>CFString</c> the caller owns), or null.</summary>
    [LibraryImport(Frameworks.Security)]
    public static partial nint SecCopyErrorMessageString(int status, nint reserved);

    /// <summary>A <c>CFString</c> constant of the Security framework, such as <c>kSecClass</c>.</summary>
    public static nint Constant(string name) => Frameworks.ReadPointerConstant(Frameworks.SecurityHandle, name);

    /// <summary>The system's words for <paramref name="status"/>, or the code itself when it has none.</summary>
    public static string Describe(int status)
    {
        var message = SecCopyErrorMessageString(status, 0);
        try
        {
            return CoreFoundation.ToManagedString(message) is { Length: > 0 } text ? text : $"OSStatus {status}";
        }
        finally
        {
            if (message != 0) CoreFoundation.CFRelease(message);
        }
    }
}
