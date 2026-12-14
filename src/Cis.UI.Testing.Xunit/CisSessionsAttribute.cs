using System.Reflection;
using Xunit;
using Xunit.v3;

namespace Cis.UI.Testing.Xunit;

/// <summary>
/// Ties the <see cref="AppSession"/>s a test makes to the test: each is named after it (so its trace is), and when the
/// test fails, for whatever reason (an assertion of xunit's, an exception of the app's), each session's trace is
/// written and attached to the test's results (<see cref="TestContext.AddAttachment(string, string)"/>), named
/// <c>cis-trace</c> (<c>cis-trace-2</c> and on for a test's later sessions). Put it on the assembly once:
/// <c>[assembly: CisSessions]</c>, or on a class or a test.
/// </summary>
/// <remarks>
/// A session disposed inside the test (<c>using var session = …</c>) ends before xunit knows how the test went: the
/// trace is written after the test, here, from what the session recorded. A session that passes writes its trace only
/// when it traces always (<see cref="TraceMode.Always"/>), and that trace is attached too.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
public sealed class CisSessionsAttribute : BeforeAfterTestAttribute
{
    /// <summary>
    /// Where the sessions of the test <paramref name="test"/> names (its <c>UniqueID</c>) are kept in the context
    /// (<see cref="TestContext.KeyValueStorage"/>): one storage serves the whole run, so each test has a key of its own.
    /// </summary>
    internal static string SessionsKey(string test) => $"Cis.UI.Testing.Xunit.Sessions:{test}";

    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => AppSession.Observer = XunitSessionObserver.Instance;

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        var context = TestContext.Current;
        if (!context.KeyValueStorage.TryRemove(SessionsKey(test.UniqueID), out var kept) || kept is not List<AppSession> sessions) return;
        var failed = context.TestState?.Result == TestResult.Failed;
        var reason = failed && context.TestState?.ExceptionMessages is { Length: > 0 } messages ? $"The test failed: {messages[0]}" : "The test failed.";
        Finish(sessions, failed ? reason : null, (name, path) => context.AddAttachment(name, path, replaceExistingValue: true));
    }

    /// <summary>
    /// Ends a test's <paramref name="sessions"/>: when it failed (<paramref name="failure"/> says why), marks each failed
    /// and writes its trace; then hands <paramref name="attach"/> each trace written, by name and path.
    /// </summary>
    internal static void Finish(IReadOnlyList<AppSession> sessions, string? failure, Action<string, string> attach)
    {
        for (var i = 0; i < sessions.Count; i++)
        {
            var session = sessions[i];
            if (failure is not null)
            {
                session.MarkFailed(failure);
                session.WriteTrace();
            }
            if (session.TracePath is { } path) attach(i == 0 ? "cis-trace" : $"cis-trace-{i + 1}", path);
        }
    }
}

/// <summary>Hears of each session made in a test: names it after the test, and keeps it in the test's context for <see cref="CisSessionsAttribute.After"/>.</summary>
internal sealed class XunitSessionObserver : IAppSessionObserver
{
    public static readonly XunitSessionObserver Instance = new();

    public AppSessionOptions Starting(AppSessionOptions options) =>
        options.Name is null && TestContext.Current.Test is { } test ? options with { Name = test.TestDisplayName } : options;

    public void Started(AppSession session)
    {
        var context = TestContext.Current;
        if (context.Test is not { } test) return;
        var sessions = (List<AppSession>)context.KeyValueStorage.GetOrAdd(CisSessionsAttribute.SessionsKey(test.UniqueID), static _ => new List<AppSession>())!;
        sessions.Add(session);
    }
}
