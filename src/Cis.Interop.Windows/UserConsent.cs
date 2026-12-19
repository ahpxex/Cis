using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Windows Hello's prompt for the user to prove they are who signed in (<c>Windows.Security.Credentials.UI.UserConsentVerifier</c>,
/// for a desktop window through <c>IUserConsentVerifierInterop</c>, UserConsentVerifierInterop.h) and the biometric
/// framework's record of what the user enrolled (winbio.h). The generic interfaces' ids are those of their instances,
/// <c>IAsyncOperation&lt;UserConsentVerifierAvailability&gt;</c> and <c>IAsyncOperation&lt;UserConsentVerificationResult&gt;</c>
/// and their completed handlers, as windows.security.credentials.ui.h gives them.
/// </summary>
internal static unsafe partial class UserConsent
{
    /// <summary>The runtime class whose statics check Windows Hello and whose factory is the interop interface.</summary>
    public const string VerifierClass = "Windows.Security.Credentials.UI.UserConsentVerifier";

    // UserConsentVerifierAvailability.
    public const int Available = 0;
    public const int DeviceNotPresent = 1;
    public const int NotConfiguredForUser = 2;
    public const int DisabledByPolicy = 3;
    public const int DeviceBusy = 4;

    // UserConsentVerificationResult (its first five as the availability's).
    public const int Verified = 0;
    public const int RetriesExhausted = 5;
    public const int Canceled = 6;

    /// <summary><c>IAsyncOperation&lt;UserConsentVerifierAvailability&gt;</c>.</summary>
    public static readonly Guid AvailabilityOperationIID = new(0xDDD384F3, 0xD818, 0x5D83, 0xAB, 0x4B, 0x32, 0x11, 0x9C, 0x28, 0x58, 0x7C);

    /// <summary><c>IAsyncOperation&lt;UserConsentVerificationResult&gt;</c>.</summary>
    public static readonly Guid VerificationOperationIID = new(0xFD596FFD, 0x2318, 0x558F, 0x9D, 0xBE, 0xD2, 0x1D, 0xF4, 0x37, 0x64, 0xA5);

    // winbio_types.h: WINBIO_TYPE_FACIAL_FEATURES, WINBIO_TYPE_FINGERPRINT; WINBIO_ID_TYPE_SID.
    public const uint WINBIO_TYPE_FACIAL_FEATURES = 0x00000002;
    public const uint WINBIO_TYPE_FINGERPRINT = 0x00000008;
    public const uint WINBIO_ID_TYPE_SID = 3;

    /// <summary>
    /// The factors <paramref name="owner"/> enrolled with the biometric service (<c>WINBIO_TYPE_*</c> flags), Windows 10
    /// 1607 on. Returns an HRESULT.
    /// </summary>
    [LibraryImport("winbio.dll")]
    public static partial int WinBioGetEnrolledFactors(WINBIO_IDENTITY* owner, uint* factors);
}

/// <summary>
/// Who a biometric record belongs to (<c>WINBIO_IDENTITY</c>): here always an account's SID, its bytes in
/// <see cref="Sid"/> (the union's largest member, <c>AccountSid</c>, is a size and 68 bytes).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WINBIO_IDENTITY
{
    public uint Type;
    public uint SidSize;
    public fixed byte Sid[68];
}

/// <summary>Windows Hello's statics (<c>IUserConsentVerifierStatics</c>).</summary>
internal unsafe struct IUserConsentVerifierStatics
{
    public static readonly Guid IID = new(0xAF4F3F91, 0x564C, 0x4DDC, 0xB8, 0xB5, 0x97, 0x34, 0x47, 0x62, 0x7C, 0x65);

    /// <summary>Whether Windows Hello can ask the user now (an <c>IAsyncOperation&lt;UserConsentVerifierAvailability&gt;</c>), which the caller owns.</summary>
    public int CheckAvailabilityAsync(IAsyncOperationOfInt** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUserConsentVerifierStatics*, IAsyncOperationOfInt**, int>)Com.Slot(ref this, 6))(Com.This(ref this), operation);
}

/// <summary>Windows Hello's prompt over a desktop window (<c>IUserConsentVerifierInterop</c>).</summary>
internal unsafe struct IUserConsentVerifierInterop
{
    public static readonly Guid IID = new(0x39E050C3, 0x4E74, 0x441A, 0x8D, 0xC0, 0xB8, 0x11, 0x04, 0xDF, 0x94, 0x9C);

    /// <summary>
    /// Shows the prompt over <paramref name="window"/>, saying <paramref name="message"/>; the operation
    /// (<see cref="UserConsent.VerificationOperationIID"/>), which the caller owns, ends with the user's answer.
    /// </summary>
    public int RequestVerificationForWindowAsync(nint window, nint message, Guid* iid, void** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUserConsentVerifierInterop*, nint, nint, Guid*, void**, int>)Com.Slot(ref this, 6))(Com.This(ref this), window, message, iid, operation);
}

/// <summary>
/// An operation whose result is an enumeration (<c>IAsyncOperation&lt;T&gt;</c> of a 32-bit enum, the instances
/// differing only in their ids).
/// </summary>
internal unsafe struct IAsyncOperationOfInt
{
    /// <summary>The handler called once, as the operation ends (at once if it has); set only once.</summary>
    public int PutCompleted(void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfInt*, void*, int>)Com.Slot(ref this, 6))(Com.This(ref this), handler);

    /// <summary>The result; the failure if it failed.</summary>
    public int GetResults(int* result) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfInt*, int*, int>)Com.Slot(ref this, 8))(Com.This(ref this), result);
}
