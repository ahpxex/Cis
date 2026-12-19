using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

// The code under test calls Win32; these checks run only on Windows.
[assembly: SupportedOSPlatform("windows")]

// The few native calls the checks make themselves pass blittable types only, as the interop layer's do.
[assembly: DisableRuntimeMarshalling]
