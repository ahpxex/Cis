using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

// Every type in this assembly calls Apple system frameworks. Marking the whole assembly lets the
// platform-compatibility analyzer (CA1416) flag any call from code that is not guarded for macOS.
[assembly: SupportedOSPlatform("macos")]

// All native signatures use blittable types only (BOOL is passed as byte), so the runtime never
// generates marshalling stubs: calls are direct and NativeAOT-safe.
[assembly: DisableRuntimeMarshalling]
