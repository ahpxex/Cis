namespace Cis.Updates;

/// <summary>Why checking for, or downloading, an update failed (<see cref="UpdateException.Problem"/>).</summary>
public enum UpdateProblem : byte
{
    /// <summary>The server couldn't be reached, or the connection failed before anything came.</summary>
    Network,

    /// <summary>The server answered with an error.</summary>
    Server,

    /// <summary>The feed isn't one: not the format, too large, or a field missing or of the wrong kind.</summary>
    InvalidFeed,

    /// <summary>No signature on the feed is one of the app's trusted keys': it may have been changed on the way.</summary>
    UntrustedFeed,

    /// <summary>The feed is signed for another app.</summary>
    WrongApp,

    /// <summary>The feed's time is past: an old feed served again, or the publisher hasn't signed a new one.</summary>
    ExpiredFeed,

    /// <summary>The archive is longer or shorter than the feed says.</summary>
    SizeMismatch,

    /// <summary>The archive's SHA-256 isn't the one the feed says: it isn't what the publisher signed.</summary>
    HashMismatch,

    /// <summary>The connection broke partway, again and again; what came is kept, and the next try carries on from it.</summary>
    Interrupted,

    /// <summary>The download couldn't be written to disk.</summary>
    Storage,
}

/// <summary>Checking for, or downloading, an update failed: <see cref="Problem"/> says why, the message says it in words.</summary>
public sealed class UpdateException : Exception
{
    public UpdateException(UpdateProblem problem, string message, Exception? innerException = null)
        : base(message, innerException) => Problem = problem;

    /// <summary>Why it failed.</summary>
    public UpdateProblem Problem { get; }
}
