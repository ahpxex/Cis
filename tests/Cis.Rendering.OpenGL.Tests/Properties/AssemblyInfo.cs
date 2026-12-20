using System.Runtime.Versioning;

// The tests call EGL and OpenGL; they build everywhere and run on Linux (CisTestsRunOn).
[assembly: SupportedOSPlatform("linux")]
