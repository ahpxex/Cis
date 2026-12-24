using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

// Every type in this assembly calls Windows system libraries. Marking the whole assembly lets the
// platform-compatibility analyzer (CA1416) flag any call from code that is not guarded for Windows.
[assembly: SupportedOSPlatform("windows")]

// Every library called here is Windows' own, loaded from its system folder and nowhere else. By default the runtime looks
// beside the assembly first (beside the executable, published): a file of a system library's name there, which a web page
// can drop in Downloads beside an app's installer, would run as the app.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// All native signatures use unmanaged types only (BOOL is passed as int), so the runtime never generates
// marshalling stubs: calls are direct and NativeAOT-safe.
[assembly: DisableRuntimeMarshalling]
