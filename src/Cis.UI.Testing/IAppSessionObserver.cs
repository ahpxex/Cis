namespace Cis.UI.Testing;

/// <summary>
/// A test framework's adapter, told of each <see cref="AppSession"/> (see <see cref="AppSession.Observer"/>): so a
/// session is named after its test, and its trace written and attached to the test's results when the framework says
/// the test failed, which the session itself can't see. Called on the thread making the session, the test's.
/// </summary>
public interface IAppSessionObserver
{
    /// <summary>The options a session starts with, given those the test gave: the test's name added, say.</summary>
    AppSessionOptions Starting(AppSessionOptions options);

    /// <summary>A session started, before it launches its app or opens its window.</summary>
    void Started(AppSession session);
}
