using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

// The code under test calls Apple system frameworks; these tests run only on macOS.
[assembly: SupportedOSPlatform("macos")]

// The few native calls the checks make themselves pass blittable types only (structs such as CGRect by value), as the
// interop layer's do.
[assembly: DisableRuntimeMarshalling]
