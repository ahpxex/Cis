using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

// Every type in this assembly calls Linux system libraries. Marking the whole assembly lets the
// platform-compatibility analyzer (CA1416) flag any call from code that is not guarded for Linux.
[assembly: SupportedOSPlatform("linux")]

// All native signatures use unmanaged types only (bool is passed as int or byte), so the runtime never generates
// marshalling stubs: calls are direct and NativeAOT-safe.
[assembly: DisableRuntimeMarshalling]
