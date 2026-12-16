using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

// Every type in this assembly calls Windows system libraries. Marking the whole assembly lets the
// platform-compatibility analyzer (CA1416) flag any call from code that is not guarded for Windows.
[assembly: SupportedOSPlatform("windows")]

// All native signatures use unmanaged types only (BOOL is passed as int), so the runtime never generates
// marshalling stubs: calls are direct and NativeAOT-safe.
[assembly: DisableRuntimeMarshalling]
