namespace Cis.Interop.Windows;

/// <summary>
/// Where the device is (<c>Windows.Devices.Geolocation</c>) and whether the user lets the app know
/// (<c>Windows.Security.Authorization.AppCapabilityAccess</c>), from their metadata (Windows.Devices.winmd,
/// Windows.Security.winmd). The generic handlers' ids are computed from their type signatures as the Windows Runtime
/// defines.
/// </summary>
internal static class Geolocation
{
    public const string GeolocatorClass = "Windows.Devices.Geolocation.Geolocator";

    public const string AppCapabilityClass = "Windows.Security.Authorization.AppCapabilityAccess.AppCapability";

    /// <summary>The location's capability.</summary>
    public const string LocationCapability = "location";

    // PositionAccuracy.
    public const int AccuracyDefault = 0;
    public const int AccuracyHigh = 1;

    // PositionStatus: the location service or the app's use of it is turned off; the device can't tell where it is.
    public const int StatusDisabled = 3;
    public const int StatusNotAvailable = 5;

    // GeolocationAccessStatus.
    public const int AccessUnspecified = 0;
    public const int AccessAllowed = 1;
    public const int AccessDenied = 2;

    // AppCapabilityAccessStatus.
    public const int CapabilityDeniedBySystem = 0;
    public const int CapabilityNotDeclaredByApp = 1;
    public const int CapabilityDeniedByUser = 2;
    public const int CapabilityUserPromptRequired = 3;
    public const int CapabilityAllowed = 4;
}

/// <summary>What the class <c>AppCapability</c> itself offers (<c>IAppCapabilityStatics</c>), Windows 10 1903 on.</summary>
internal unsafe struct IAppCapabilityStatics
{
    public static readonly Guid IID = new(0x7C353E2A, 0x46EE, 0x44E5, 0xAF, 0x3D, 0x6A, 0xD3, 0xFC, 0x49, 0xBD, 0x22);

    /// <summary>The capability named by the HSTRING <paramref name="name"/>, for the calling app; the caller owns it. Slot 8.</summary>
    public int Create(nint name, IAppCapability** capability) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAppCapabilityStatics*, nint, IAppCapability**, int>)Com.Slot(ref this, 8))(Com.This(ref this), name, capability);
}

/// <summary>A capability of the app's (<c>IAppCapability</c>).</summary>
internal unsafe struct IAppCapability
{
    /// <summary>Whether the app has it now (<c>AppCapabilityAccessStatus</c>); asks nothing. Slot 9.</summary>
    public int CheckAccess(int* status) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAppCapability*, int*, int>)Com.Slot(ref this, 9))(Com.This(ref this), status);
}

/// <summary>What the class <c>Geolocator</c> itself offers (<c>IGeolocatorStatics</c>).</summary>
internal unsafe struct IGeolocatorStatics
{
    public static readonly Guid IID = new(0x9A8E7571, 0x2DF5, 0x4591, 0x9F, 0x87, 0xEB, 0x5F, 0xD8, 0x94, 0xE9, 0xB7);

    /// <summary>Has the system ask the user, where they weren't: an <c>IAsyncOperation&lt;GeolocationAccessStatus&gt;</c>, which the caller owns. Slot 6.</summary>
    public int RequestAccessAsync(IAsyncOperationOfInt** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeolocatorStatics*, IAsyncOperationOfInt**, int>)Com.Slot(ref this, 6))(Com.This(ref this), operation);
}

/// <summary>Tells where the device is (<c>IGeolocator</c>), as long as a handler listens.</summary>
internal unsafe struct IGeolocator
{
    public static readonly Guid IID = new(0xA9C3BF62, 0x4524, 0x4989, 0x8A, 0xA9, 0xDE, 0x01, 0x9D, 0x2E, 0x55, 0x1F);

    /// <summary>How exact (<c>PositionAccuracy</c>). Slot 7.</summary>
    public int PutDesiredAccuracy(int accuracy) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeolocator*, int, int>)Com.Slot(ref this, 7))(Com.This(ref this), accuracy);

    /// <summary>How far in meters the device moves before the handler hears. Slot 9.</summary>
    public int PutMovementThreshold(double meters) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeolocator*, double, int>)Com.Slot(ref this, 9))(Com.This(ref this), meters);

    /// <summary>Calls <paramref name="handler"/> with each position (an <see cref="IPositionChangedEventArgs"/>), on a thread of the system's. Slot 15.</summary>
    public int AddPositionChanged(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeolocator*, void*, long*, int>)Com.Slot(ref this, 15))(Com.This(ref this), handler, token);

    /// <summary>Slot 16.</summary>
    public int RemovePositionChanged(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeolocator*, long, int>)Com.Slot(ref this, 16))(Com.This(ref this), token);

    /// <summary>Calls <paramref name="handler"/> as whether it can tell changes (an <see cref="IStatusChangedEventArgs"/>). Slot 17.</summary>
    public int AddStatusChanged(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeolocator*, void*, long*, int>)Com.Slot(ref this, 17))(Com.This(ref this), handler, token);

    /// <summary>Slot 18.</summary>
    public int RemoveStatusChanged(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeolocator*, long, int>)Com.Slot(ref this, 18))(Com.This(ref this), token);
}

/// <summary>A new position (<c>IPositionChangedEventArgs</c>).</summary>
internal unsafe struct IPositionChangedEventArgs
{
    /// <summary>The caller owns it. Slot 6.</summary>
    public int GetPosition(IGeoposition** position) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPositionChangedEventArgs*, IGeoposition**, int>)Com.Slot(ref this, 6))(Com.This(ref this), position);
}

/// <summary>Whether the geolocator can tell changed (<c>IStatusChangedEventArgs</c>).</summary>
internal unsafe struct IStatusChangedEventArgs
{
    /// <summary>A <c>PositionStatus</c>. Slot 6.</summary>
    public int GetStatus(int* status) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IStatusChangedEventArgs*, int*, int>)Com.Slot(ref this, 6))(Com.This(ref this), status);
}

/// <summary>A position (<c>IGeoposition</c>): its coordinate, and an address no source gives.</summary>
internal unsafe struct IGeoposition
{
    /// <summary>The caller owns it. Slot 6.</summary>
    public int GetCoordinate(IGeocoordinate** coordinate) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeoposition*, IGeocoordinate**, int>)Com.Slot(ref this, 6))(Com.This(ref this), coordinate);
}

/// <summary>A place and when the device was there (<c>IGeocoordinate</c>).</summary>
internal unsafe struct IGeocoordinate
{
    /// <summary>Slot 6.</summary>
    public int GetLatitude(double* degrees) => GetDouble(6, degrees);

    /// <summary>Slot 7.</summary>
    public int GetLongitude(double* degrees) => GetDouble(7, degrees);

    /// <summary>Meters above the sea, an <c>IReference&lt;Double&gt;</c> the caller owns; null for unknown. Slot 8.</summary>
    public int GetAltitude(IReferenceOfDouble** meters) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeocoordinate*, IReferenceOfDouble**, int>)Com.Slot(ref this, 8))(Com.This(ref this), meters);

    /// <summary>The radius in meters. Slot 9.</summary>
    public int GetAccuracy(double* meters) => GetDouble(9, meters);

    /// <summary>A <c>DateTime</c>: 100 ns ticks since 1601, UTC, as a FILETIME. Slot 13.</summary>
    public int GetTimestamp(long* time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeocoordinate*, long*, int>)Com.Slot(ref this, 13))(Com.This(ref this), time);

    private int GetDouble(int slot, double* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGeocoordinate*, double*, int>)Com.Slot(ref this, slot))(Com.This(ref this), value);
}

/// <summary>A boxed double (<c>IReference&lt;Double&gt;</c>).</summary>
internal unsafe struct IReferenceOfDouble
{
    /// <summary>Slot 6.</summary>
    public int GetValue(double* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IReferenceOfDouble*, double*, int>)Com.Slot(ref this, 6))(Com.This(ref this), value);
}
