using System.Reflection;
using Cis.Updates;

namespace Cis.Todo;

/// <summary>
/// Where the app's updates come from. The sample has no feed of its own: one is given on the command line,
/// <c>--update-feed &lt;url&gt; --update-key &lt;key&gt;</c>, the key being the publisher's public key as
/// <c>cis-update</c> writes it (base64 of its SubjectPublicKeyInfo, or PEM). Without them the app has no updates and
/// Check for Updates… isn't in its menu. A real app carries its feed and key in its code.
/// </summary>
public static class TodoUpdates
{
    /// <summary>The bundle identifier the feed must be for (the project's <c>CisBundleIdentifier</c>).</summary>
    public const string App = "io.github.ahpxex.cis.todo";

    /// <summary>
    /// The update options <paramref name="args"/> give: null with no error when they give neither the feed nor the key,
    /// null with the error when they give one without the other or a value that isn't one.
    /// </summary>
    public static UpdateOptions? Read(IReadOnlyList<string> args, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        error = null;
        var feedText = Value(args, "--update-feed", ref error);
        var keyText = Value(args, "--update-key", ref error);
        if (error is not null) return null;
        if (feedText is null && keyText is null) return null;
        if (feedText is null || keyText is null)
        {
            error = "--update-feed and --update-key go together: the feed's address and the key its publisher signs it with.";
            return null;
        }
        if (!Uri.TryCreate(feedText, UriKind.Absolute, out var feed) || !UpdateFeed.IsAllowedAddress(feed))
        {
            error = $"--update-feed needs an https address (or http to this machine), not '{feedText}'.";
            return null;
        }
        UpdatePublicKey key;
        try
        {
            key = UpdatePublicKey.Parse(keyText);
        }
        catch (FormatException e)
        {
            error = $"--update-key: {e.Message}";
            return null;
        }
        return new UpdateOptions { Feed = feed, App = App, CurrentVersion = CurrentVersion(), TrustedKeys = [key] };
    }

    /// <summary>
    /// The version running: the project's <c>Version</c>, which the bundle's version is made from, as the assembly's
    /// informational version carries it (without the commit the build adds after <c>+</c>, which no one reads); else
    /// the assembly version's first three numbers.
    /// </summary>
    public static UpdateVersion CurrentVersion()
    {
        var assembly = typeof(TodoUpdates).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var plus = informational?.IndexOf('+', StringComparison.Ordinal) ?? -1;
        if (plus >= 0) informational = informational![..plus];
        if (UpdateVersion.TryParse(informational, out var version)) return version;
        var number = assembly.GetName().Version ?? new Version(0, 0, 0);
        return UpdateVersion.Parse($"{number.Major}.{Math.Max(number.Minor, 0)}.{Math.Max(number.Build, 0)}");
    }

    /// <summary>The value after <paramref name="name"/>, null when it isn't given; an error when it ends the arguments or is given twice.</summary>
    private static string? Value(IReadOnlyList<string> args, string name, ref string? error)
    {
        string? value = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] != name) continue;
            if (i + 1 >= args.Count)
            {
                error ??= $"{name} needs a value.";
                return null;
            }
            if (value is not null)
            {
                error ??= $"{name} is given more than once.";
                return null;
            }
            value = args[++i];
        }
        return value;
    }
}
