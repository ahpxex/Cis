using System.Runtime.Versioning;

// The code under test calls Apple system frameworks; these tests run only on macOS.
[assembly: SupportedOSPlatform("macos")]
