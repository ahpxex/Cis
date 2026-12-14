using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// Bindings to the Security framework's code signing services: a bundle's code on disk (<c>SecStaticCode</c>), the
/// running process's (<c>SecCode</c>), what each is signed as, and requirements in the code signing requirement
/// language (<c>SecRequirement</c>). Constants are from the SDK's headers (CSCommon.h, SecCode.h, SecStaticCode.h).
/// </summary>
/// <remarks>
/// Checking a bundle's signature reads and hashes every file it seals, so it is done off the UI thread. The functions are
/// safe to call from any thread.
/// </remarks>
internal static unsafe partial class Security
{
    /// <summary><c>kSecCSCheckAllArchitectures</c>: every architecture of a universal binary, not only this machine's.</summary>
    public const uint CheckAllArchitectures = 1 << 0;

    /// <summary><c>kSecCSSigningInformation</c>: <see cref="SecCodeCopySigningInformation"/> includes the signing identity.</summary>
    public const uint SigningInformation = 1 << 1;

    /// <summary><c>kSecCSCheckNestedCode</c>: the code nested in a bundle (frameworks, helpers) is checked too.</summary>
    public const uint CheckNestedCode = 1 << 3;

    /// <summary><c>kSecCSStrictValidate</c>: the stricter checks Gatekeeper applies (no unsealed files, no detritus).</summary>
    public const uint StrictValidate = 1 << 4;

    /// <summary><c>kSecCSRestrictSymlinks</c>: no symbolic link may point out of the bundle.</summary>
    public const uint RestrictSymlinks = 1 << 7;

    /// <summary><c>kSecCodeSignatureAdhoc</c> in the signature's flags: signed without an identity (codesign --sign -).</summary>
    public const uint SignatureAdhoc = 0x0002;

    /// <summary><c>errSecCSUnsigned</c>: the code isn't signed at all.</summary>
    public const int Unsigned = -67062;

    [LibraryImport(Frameworks.Security)]
    public static partial int SecStaticCodeCreateWithPath(nint path, uint flags, nint* staticCode);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecStaticCodeCheckValidityWithErrors(nint staticCode, uint flags, nint requirement, nint* errors);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecCodeCopySelf(uint flags, nint* self);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecCodeCopyPath(nint staticCode, uint flags, nint* path);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecCodeCopyDesignatedRequirement(nint code, uint flags, nint* requirement);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecCodeCopySigningInformation(nint code, uint flags, nint* information);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecRequirementCreateWithString(nint text, uint flags, nint* requirement);

    [LibraryImport(Frameworks.Security)]
    public static partial int SecRequirementCopyString(nint requirement, uint flags, nint* text);

    /// <summary>The value of a key of the signing information dictionary (<c>kSecCodeInfoIdentifier</c>…), not owned.</summary>
    public static nint SigningInformationValue(nint information, string constant) =>
        CoreFoundation.CFDictionaryGetValue(information, Constant(constant));
}

internal static unsafe partial class CoreFoundation
{
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFDictionaryGetValue(nint dictionary, nint key);

    /// <summary>The error's description (a <c>CFString</c> the caller owns).</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFErrorCopyDescription(nint error);

    /// <summary>The bundle of the running app, or null when the process isn't in one (not owned).</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFBundleGetMainBundle();

    /// <summary>The URL of a bundle's folder (owned by the caller).</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFBundleCopyBundleURL(nint bundle);

    /// <summary>The bundle at a folder's URL (owned by the caller), or null when there is none.</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFBundleCreate(nint allocator, nint url);

    /// <summary>A value of the bundle's Info.plist (not owned), or null.</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFBundleGetValueForInfoDictionaryKey(nint bundle, nint key);

    /// <summary>The description of a <c>CFError</c>; null when there is none.</summary>
    public static string? ErrorDescription(nint error)
    {
        if (error == 0) return null;
        var description = CFErrorCopyDescription(error);
        try
        {
            return ToManagedString(description);
        }
        finally
        {
            if (description != 0) CFRelease(description);
        }
    }
}
