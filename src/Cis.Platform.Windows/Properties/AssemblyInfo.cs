using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

// Every type in this assembly calls Windows system libraries. Marking the whole assembly lets the
// platform-compatibility analyzer (CA1416) flag any call from code that is not guarded for Windows.
[assembly: SupportedOSPlatform("windows")]

// Window procedures and other callbacks the system calls are function pointers to [UnmanagedCallersOnly] methods,
// whose signatures are unmanaged types only.
[assembly: DisableRuntimeMarshalling]
