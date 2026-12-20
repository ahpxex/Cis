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

    /// <summary>The runtime option the app's name comes in (<c>CisAppName</c>).</summary>
    internal const string NameOption = "Cis.AppName";

    /// <summary>
    /// The app's name as the desktop shows it (its desktop entry's <c>Name</c>, a status item's title): the app's
    /// <c>CisAppName</c>, else the name its process goes by (<see cref="LinuxPlatform.Identity"/>).
    /// </summary>
    public static string Name { get; } = AppContext.GetData(NameOption) as string is { Length: > 0 } name ? name : LinuxPlatform.Identity.Name;

    /// <summary>The app's desktop entry's file name (its desktop file id): the app id and <c>.desktop</c>.</summary>
    public static string DesktopFileId => Id + ".desktop";
}
