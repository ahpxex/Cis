namespace Cis.UI.Testing;

/// <summary>
/// A test's expectation of an app didn't hold: what was sought wasn't found, or wasn't as expected within the time
/// allowed, a layout had problems, a screenshot differed from its baseline, a script's command failed. Its message says
/// what was expected and what there was; <see cref="TracePath"/> is where the session wrote its trace, when it did.
/// </summary>
public sealed class ExpectationException : Exception
{
    public ExpectationException() { }

    public ExpectationException(string message) : base(message) { }

    public ExpectationException(string message, Exception inner) : base(message, inner) { }

    internal ExpectationException(string message, string? tracePath, Exception? inner = null)
        : base(tracePath is null ? message : $"{message}\nTrace: {tracePath}", inner)
    {
        TracePath = tracePath;
    }

    /// <summary>The <c>trace.html</c> the session wrote for this failure, or null if it wrote none (see <see cref="TraceMode"/>).</summary>
    public string? TracePath { get; }
}
