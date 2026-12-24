using System.Diagnostics;

namespace Cis.Platform.Linux.Tests;

/// <summary>Scripts a test writes and has run.</summary>
internal static class ScriptFile
{
    /// <summary>
    /// Writes <paramref name="text"/> at <paramref name="path"/> as a program of the user's.
    /// </summary>
    /// <remarks>
    /// A shell writes it, not this process: a program another test starts meanwhile holds everything open here until it
    /// runs, the file being written too, and Linux runs no file that is open for writing ("Text file busy").
    /// </remarks>
    public static void Write(string path, string text)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, UseShellExecute = false };
        foreach (var argument in new[] { "-c", "cat > \"$0\" && chmod 700 \"$0\"", path }) start.ArgumentList.Add(argument);
        using var shell = Process.Start(start)!;
        shell.StandardInput.Write(text);
        shell.StandardInput.Close();
        shell.WaitForExit();
        Assert.Equal(0, shell.ExitCode);
    }
}
