using System.Runtime.Versioning;

// The code under test is Linux's (Cis.Interop.Linux is marked for Linux), but most of it is plain managed code: the
// D-Bus wire format, names, addresses, authentication and match rules are tested on every system. Tests that need
// the system (sockets, a dbus-daemon) skip elsewhere, saying why.
[assembly: SupportedOSPlatform("linux")]
