using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

// Linux-only: the platform-compatibility analyzer (CA1416) flags any call into this assembly from code that is not
// guarded for Linux.
[assembly: SupportedOSPlatform("linux")]

// Native signatures use unmanaged types only, so the runtime never generates marshalling stubs.
[assembly: DisableRuntimeMarshalling]
