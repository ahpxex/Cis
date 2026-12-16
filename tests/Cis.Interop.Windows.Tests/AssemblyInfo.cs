using System.Runtime.Versioning;

// The tests call Windows through Cis.Interop.Windows; they build everywhere and run on Windows (CisTestsRunOn).
[assembly: SupportedOSPlatform("windows")]
