namespace Cis.Platform.Linux;

/// <summary>Who the app is to the desktop.</summary>
internal static class LinuxApp
{
    /// <summary>The runtime option the app's identifier comes in (<c>CisBundleIdentifier</c>, as on Windows).</summary>
    internal const string IdOption = "Cis.AppId";

    /// <summary>
    /// The app id its windows carry (<c>xdg_toplevel.set_app_id</c>), which the desktop finds the app's <c>.desktop</c>
    /// file by (its name without the extension), for the app's name and icon in the dock and the window switcher: the
    /// app's identifier, a reverse-DNS name, as the freedesktop conventions ask; else the app's assembly name.
    /// </summary>
    public static string Id { get; } = AppContext.GetData(IdOption) as string is { Length: > 0 } id ? id : AppDomain.CurrentDomain.FriendlyName;
}
