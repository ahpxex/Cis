namespace Cis.DevTools;

/// <summary>What an entry of the events log is about.</summary>
public enum LogKind
{
    /// <summary>The connection to the app: made, lost, made again.</summary>
    Connection,

    /// <summary>The keyboard moved to another element, or left every one.</summary>
    Focus,

    /// <summary>A window opened or closed.</summary>
    Windows,

    /// <summary>Hot reload rebuilt the app.</summary>
    Reload,

    /// <summary>An element was picked in the app's window, or picking ended.</summary>
    Pick,

    /// <summary>What the user should see: a command the app refused, or the app failing.</summary>
    Error,
}

/// <summary>An entry of the events log: when (DevTools' own clock), what about, and what happened, in words.</summary>
public sealed record LogEntry(DateTimeOffset Time, LogKind Kind, string Text);
