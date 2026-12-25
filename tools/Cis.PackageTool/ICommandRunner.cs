using System.ComponentModel;
using System.Diagnostics;

namespace Cis.PackageTool;

/// <summary>Runs the system's own programs (codesign, hdiutil, notarytool, signtool): the part tests stand in for.</summary>
internal interface ICommandRunner
{
    /// <summary>
    /// Runs <paramref name="program"/> with <paramref name="arguments"/>, each passed as it is (no shell reads them),
    /// and returns its exit code and what it wrote. Throws a <see cref="PackageException"/> when it can't be started.
    /// </summary>
    CommandResult Run(string program, params IReadOnlyList<string> arguments);
}

/// <summary>What a program ended with: its exit code, its output and its errors.</summary>
internal readonly record struct CommandResult(int ExitCode, string Output, string Errors)
{
    /// <summary>What it wrote, errors first: what a failure is explained with.</summary>
    public string Said => string.Join('\n', new[] { Errors.Trim(), Output.Trim() }.Where(t => t.Length > 0));
}

internal sealed class CommandRunner : ICommandRunner
{
    public CommandResult Run(string program, params IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start) ?? throw new PackageException($"{program} didn't start.");
            // Nothing to read: a program that would ask a question gets the end of its input instead of waiting.
            process.StandardInput.Close();
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return new CommandResult(process.ExitCode, output, errors.GetAwaiter().GetResult());
        }
        catch (Win32Exception ex)
        {
            throw new PackageException($"{program} can't be run: {ex.Message}", ex);
        }
    }
}

internal static class CommandRunnerExtensions
{
    /// <summary>Runs a program that must succeed; its output. A failure says what was being done and what it said.</summary>
    public static string Require(this ICommandRunner runner, string doing, string program, params IReadOnlyList<string> arguments)
    {
        var result = runner.Run(program, arguments);
        return result.ExitCode == 0 ? result.Output : throw new PackageException($"{doing} failed ({program} ended with {result.ExitCode}): {result.Said}");
    }
}
