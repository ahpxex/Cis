namespace Cis.DevTools.Tests;

/// <summary>
/// The tests that write to the process's console and count what the app's console shows of it, which run one at a
/// time: every app in the process hears every line written, so a line another test wrote meanwhile was counted (a test
/// waiting for a line to standard error went on at another's, before its own had come).
/// </summary>
[CollectionDefinition(Name)]
public sealed class ProcessConsole
{
    public const string Name = "The process's console";
}
