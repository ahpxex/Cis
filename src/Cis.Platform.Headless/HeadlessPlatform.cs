using System.Diagnostics;
using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform.Headless;

/// <summary>Settings of a <see cref="HeadlessPlatform"/>.</summary>
public sealed record HeadlessOptions
{
    /// <summary>Whether views behave like desktop windows (true) or like a phone's single app screen (false).</summary>
    public bool SupportsMultipleViews { get; init; } = true;

    /// <summary>Whether the app is taken to have been installed with an icon of its own (<see cref="IPlatform.HasInstalledIcon"/>).</summary>
    public bool HasInstalledIcon { get; init; }

    /// <summary>Whether the system is taken to have an app for every URL the app opens (<see cref="IPlatform.OpenUrl"/>).</summary>
    public bool OpensUrls { get; init; } = true;

    /// <summary>
    /// Where items moved to the trash go (<see cref="IPlatform.MoveToTrashAsync"/>): a folder the test owns. Null: a
    /// folder of the temporary directory, shared as the system's trash is.
    /// </summary>
    public string? TrashFolder { get; init; }

    /// <summary>How many recent documents the platform keeps (<see cref="IPlatform.RecentDocuments"/>): 10 unless set; null for no list.</summary>
    public int? RecentDocumentCapacity { get; init; } = 10;

    /// <summary>
    /// The URL schemes the app declares (<see cref="IPlatform.UrlSchemes"/>), as its bundle would: the only ones
    /// <see cref="HeadlessPlatform.OpenUrls"/> sends it. None unless set.
    /// </summary>
    public IReadOnlyList<string> UrlSchemes { get; init; } = [];

    /// <summary>Whether the platform has global shortcuts (<see cref="IPlatform.GlobalShortcuts"/>).</summary>
    public bool HasGlobalShortcuts { get; init; } = true;

    /// <summary>Whether the app can ask to be opened at login (<see cref="IPlatform.LaunchAtLogin"/>): as an app in its bundle.</summary>
    public bool HasLaunchAtLogin { get; init; } = true;

    /// <summary>Whether the user has to allow the app to open at login before it does (<see cref="HeadlessLaunchAtLogin.Approve"/>).</summary>
    public bool LaunchAtLoginNeedsApproval { get; init; }

    /// <summary>Whether the system refuses to open the app at login, as macOS refuses an app not signed as it requires.</summary>
    public bool RefusesLaunchAtLogin { get; init; }

    /// <summary>Whether the platform keeps bookmarks of files (<see cref="IPlatform.FileBookmarks"/>).</summary>
    public bool HasFileBookmarks { get; init; } = true;

    /// <summary>Whether the system shows previews of files (<see cref="IFileImages.CanShowPreview"/>).</summary>
    public bool HasFilePreview { get; init; } = true;

    /// <summary>Whether the app can print without the system's dialog (<see cref="IPlatform.Printers"/>).</summary>
    public bool HasPrinters { get; init; } = true;

    /// <summary>Whether the system says which app opens what (<see cref="IDefaultApps.CanFind"/>).</summary>
    public bool FindsDefaultApps { get; init; } = true;

    /// <summary>The schemes and extensions the app declares, which it can make itself the default for (<see cref="IDefaultApps.MakeDefaultAsync"/>).</summary>
    public IReadOnlyList<DefaultAppTarget> DeclaredTargets { get; init; } = [];

    /// <summary>
    /// The words the spell checker knows (<see cref="IPlatform.SpellChecker"/>), whatever their case; null (unless set)
    /// for no spell checker, so that text boxes mark nothing.
    /// </summary>
    public IReadOnlyCollection<string>? SpellingWords { get; init; }

    /// <summary>The languages the spell checker checks (<see cref="ISpellChecker.Languages"/>), in each of which it knows <see cref="SpellingWords"/>: English unless set.</summary>
    public IReadOnlyList<string> SpellingLanguages { get; init; } = ["en"];

    /// <summary>Whether views show what the system knows of a word (<see cref="IPlatformView.TryLookUp"/>).</summary>
    public bool SupportsLookUp { get; init; } = true;

    /// <summary>Whether views have the system's panel of emoji (<see cref="IPlatformView.TryShowEmojiPanel"/>).</summary>
    public bool SupportsEmojiPanel { get; init; } = true;

    /// <summary>The app as the system knows it (<see cref="IPlatform.Identity"/>): an app named "App" without a version unless set.</summary>
    public AppIdentity Identity { get; init; } = new("App", null, null);

    /// <summary>Whether views can be see-through (<see cref="ViewOptions.Transparent"/>, <see cref="IPlatformView.IsTransparent"/>).</summary>
    public bool SupportsTransparency { get; init; } = true;

    /// <summary>
    /// Whether views can have popup windows over them (<see cref="IPlatform.SupportsPopupWindows"/>, <see cref="WindowKind.Popup"/>):
    /// off, as at first, so that an app's popups stay inside its windows here, drawn with them (as the tests written for
    /// that expect); on, to test them in windows of their own, as on macOS.
    /// </summary>
    public bool SupportsPopupWindows { get; init; }

    /// <summary>
    /// Whether the platform places popup windows itself (<see cref="IPlatform.PlacesPopupWindows"/>), as Wayland's
    /// compositors do, with <see cref="SupportsPopupWindows"/>: off, as at first, for the app to place them as on macOS
    /// and Windows; on, to test the app asking for them beside their anchors (<see cref="IPlatformView.TryPlacePopup"/>),
    /// which the platform answers from posted work, keeping them inside the work area of the screen the anchor is on
    /// (<see cref="PopupPosition.PlaceIn"/>).
    /// </summary>
    public bool PlacesPopupWindows { get; init; }

    /// <summary>
    /// Whether the system is taken to show a window's file and unsaved changes (<see cref="IPlatform.ShowsWindowDocuments"/>):
    /// on, as at first, recording what the app sets (<see cref="HeadlessView.RepresentedFile"/>, <see cref="HeadlessView.IsDocumentEdited"/>),
    /// as macOS shows them; off, as on Windows, refusing them.
    /// </summary>
    public bool ShowsWindowDocuments { get; init; } = true;

    /// <summary>The materials views can show under them (<see cref="ViewOptions.Backdrop"/>): all of them unless set.</summary>
    public IReadOnlyCollection<WindowBackdrop> Backdrops { get; init; } = [WindowBackdrop.Window, WindowBackdrop.Sidebar, WindowBackdrop.Menu, WindowBackdrop.Hud];

    /// <summary>Whether the platform asks the user for permissions (<see cref="IPlatform.Permissions"/>).</summary>
    public bool HasPermissions { get; init; } = true;

    /// <summary>What the user has said of each permission before the app starts; any not given is not determined.</summary>
    public IReadOnlyDictionary<PermissionKind, PermissionStatus> PermissionStatuses { get; init; } = new Dictionary<PermissionKind, PermissionStatus>();

    /// <summary>
    /// The permissions the app declares why it uses, as its bundle would (<c>CisUsageDescription</c>): the camera, the
    /// microphone and the location can be asked for only then. None unless set.
    /// </summary>
    public IReadOnlyList<PermissionKind> UsageDescriptions { get; init; } = [];

    /// <summary>
    /// Whether the app can update itself (<see cref="IPlatform.Updates"/>, a <see cref="HeadlessUpdateInstaller"/>):
    /// off unless set, as an app run outside its bundle can't.
    /// </summary>
    public bool HasUpdateInstaller { get; init; }

    /// <summary>
    /// The app's place, which updates replace (<see cref="IUpdateInstaller.AppPath"/>): a bundle in Applications
    /// unless set, a full path on the system the tests run on (on drive C on Windows).
    /// </summary>
    public string UpdateAppPath { get; init; } = OperatingSystem.IsWindows() ? @"C:\Applications\Headless App.app" : "/Applications/Headless App.app";

    /// <summary>
    /// Whether the app is signed ad hoc, as a Cis app bundle is published, so an update is staged only when the app
    /// allows that and names the archive by its hash (<see cref="HeadlessUpdateInstaller"/>); on unless set.
    /// </summary>
    public bool UpdatesSignedAdHoc { get; init; } = true;

    /// <summary>
    /// Whether the platform can capture the screens (<see cref="IPlatform.ScreenCapture"/>), which needs
    /// <see cref="PermissionKind.ScreenRecording"/> granted (<see cref="PermissionStatuses"/>).
    /// </summary>
    public bool HasScreenCapture { get; init; } = true;

    /// <summary>
    /// Whether the platform can say where the device is (<see cref="IPlatform.Location"/>, a <see cref="HeadlessLocation"/>),
    /// which needs <see cref="PermissionKind.Location"/> granted (<see cref="PermissionStatuses"/>).
    /// </summary>
    public bool HasLocation { get; init; } = true;

    /// <summary>Whether the platform can ask the user to authenticate (<see cref="IPlatform.UserAuthentication"/>).</summary>
    public bool HasUserAuthentication { get; init; } = true;

    /// <summary>Whether the platform plays media and has cameras and a microphone (<see cref="IPlatform.Media"/>).</summary>
    public bool HasMedia { get; init; } = true;

    /// <summary>Whether the platform shows web pages in the app's windows (<see cref="IPlatform.WebViews"/>); off, as on Linux.</summary>
    public bool HasWebViews { get; init; } = true;

    /// <summary>Why it can show none at first (<see cref="IWebViews.Problem"/>), as Windows without its engine says; null unless set.</summary>
    public string? WebViewProblem { get; init; }

    /// <summary>
    /// Whether the system has its own sign-in through the browser (<see cref="IPlatform.BrowserSignIn"/>), as macOS has;
    /// off unless set, as on Windows and Linux.
    /// </summary>
    public bool HasBrowserSignIn { get; init; }

    /// <summary>Whether the platform lets apps speak to human interface devices (<see cref="IPlatform.Hid"/>).</summary>
    public bool HasHid { get; init; } = true;

    /// <summary>
    /// What media players play, by source (<see cref="IMediaPlayer.Open"/>): a file not listed plays as
    /// <see cref="DefaultMediaSource"/> if it exists and fails if it doesn't; an HTTPS URL not listed fails, as offline.
    /// </summary>
    public IReadOnlyDictionary<Uri, HeadlessMediaSource> MediaSources { get; init; } = new Dictionary<Uri, HeadlessMediaSource>();

    /// <summary>What an existing file not in <see cref="MediaSources"/> plays as: a two-second video, 160 x 90 at 30 pictures a second, unless set.</summary>
    public HeadlessMediaSource DefaultMediaSource { get; init; } = new(TimeSpan.FromSeconds(2));

    /// <summary>The cameras the system has (<see cref="IMedia.Cameras"/>): one built in unless set.</summary>
    public IReadOnlyList<CameraDevice> Cameras { get; init; } = [new CameraDevice("headless-camera", "Headless Camera", IsExternal: false)];

    /// <summary>Whether the system has a microphone to record.</summary>
    public bool HasMicrophone { get; init; } = true;

    /// <summary>What sound can be played on (<see cref="IMedia.AudioOutputs"/>): speakers unless set (<see cref="HeadlessMedia.SetAudioOutputs"/> changes them).</summary>
    public IReadOnlyList<AudioOutputDevice> AudioOutputs { get; init; } = [new AudioOutputDevice("headless-speakers", "Headless Speakers", IsDefault: true)];

    /// <summary>Whether the system can encode videos (<see cref="IMedia.CreateVideoWriter"/>).</summary>
    public bool HasVideoEncoder { get; init; } = true;

    /// <summary>Whether the system shows what the app plays and has media controls (<see cref="IPlatform.NowPlaying"/>).</summary>
    public bool HasNowPlaying { get; init; } = true;

    /// <summary>Whether the system reads text aloud (<see cref="IPlatform.Speech"/>).</summary>
    public bool HasSpeech { get; init; } = true;

    /// <summary>Whether speech can be had without playing it (<see cref="ISpeech.CanSynthesize"/>).</summary>
    public bool SynthesizesSpeech { get; init; } = true;

    /// <summary>The voices the system has (<see cref="ISpeech.Voices"/>).</summary>
    public IReadOnlyList<SpeechVoice> Voices { get; init; } =
        [new SpeechVoice("headless-en", "Headless", "en-US"), new SpeechVoice("headless-zh", "Headless (Chinese)", "zh-CN")];

    /// <summary>Whether the platform reads gamepads (<see cref="IPlatform.Gamepads"/>); <see cref="HeadlessGamepads.Connect"/> connects one.</summary>
    public bool HasGamepads { get; init; } = true;

    /// <summary>The biometric sensor the user has enrolled in (<see cref="IUserAuthentication.Biometry"/>); none unless set.</summary>
    public Biometry Biometry { get; init; }

    /// <summary>Whether the device has a password, which the user can authenticate with.</summary>
    public bool HasDevicePassword { get; init; } = true;

    /// <summary>
    /// The system's own shortcuts, turned on, which the app can't register as global ones
    /// (<see cref="GlobalShortcutStatus.TakenBySystem"/>). None unless set.
    /// </summary>
    public IReadOnlyList<MenuShortcut> SystemShortcuts { get; init; } = [];

    /// <summary>Whether views offer the system's ways of sharing (<see cref="IPlatformView.ShareAsync"/>).</summary>
    public bool SupportsSharing { get; init; } = true;

    /// <summary>
    /// Whether views can print (<see cref="IPlatformView.PrintAsync"/>): with it, a print shows a panel a test answers
    /// (<see cref="HeadlessView.PrintRequest"/>); without it, as on a system with no printing, a print fails at once.
    /// </summary>
    public bool SupportsPrinting { get; init; } = true;

    /// <summary>
    /// Whether the platform has the system's color, font and about panels (<see cref="IPlatform.ColorPanel"/>,
    /// <see cref="IPlatform.FontPanel"/>, <see cref="IPlatform.AboutPanel"/>).
    /// </summary>
    public bool HasSystemPanels { get; init; } = true;

    /// <summary>
    /// Whether the platform has the system's message box (<see cref="IPlatform.HasAlerts"/>); without it, as on Linux,
    /// its alerts throw <see cref="NotSupportedException"/> and the UI draws its own.
    /// </summary>
    public bool HasAlerts { get; init; } = true;

    /// <summary>The ways views can hold the pointer (<see cref="IPlatformView.TrySetPointerLock"/>): both, as at first; macOS has only <see cref="PointerLock.Locked"/>.</summary>
    public IReadOnlyList<PointerLock> PointerLocks { get; init; } = [PointerLock.Confined, PointerLock.Locked];

    /// <summary>What an app can ask of its windows on a multi-view platform, which desktops differ in: all of it unless set.</summary>
    public HeadlessWindowTraits WindowTraits { get; init; } = HeadlessWindowTraits.All;

    /// <summary>Whether views can start drags that leave them (<see cref="IPlatformView.SupportsDragOut"/>).</summary>
    public bool SupportsDragOut { get; init; } = true;

    /// <summary>
    /// Whether the platform has a primary selection (<see cref="IPlatform.PrimarySelection"/>), as a Linux desktop has;
    /// by default it hasn't, as macOS and Windows haven't.
    /// </summary>
    public bool HasPrimarySelection { get; init; }

    /// <summary>Device pixels per logical unit of every new view.</summary>
    public float Scale { get; init; } = 1;

    /// <summary>
    /// The size of the screen a single-view platform fills, ignoring <see cref="ViewOptions.Size"/> as mobile
    /// backends do. Null: views take the size they ask for.
    /// </summary>
    public Size? ScreenSize { get; init; }

    /// <summary>
    /// The main screen's place on the desktop (<see cref="WindowPlacement.Bounds"/>) on a multi-view platform: views
    /// open centered on it unless given a placement that is on it (at least 64 points, or the view's width if less, of
    /// the strip 24 points high along its top), and fill it in full screen.
    /// </summary>
    public Rect MainScreen { get; init; } = new(0, 0, 1440, 900);

    /// <summary>Whether windows have buttons under their previews (<see cref="IPlatformView.TrySetThumbnailButtons"/>), as on Windows.</summary>
    public bool SupportsThumbnailButtons { get; init; } = true;

    /// <summary>
    /// The screens the platform reports (<see cref="IPlatform.Screens"/>), the main one first, with its bounds
    /// <see cref="MainScreen"/>; <see cref="HeadlessPlatform.SetScreens"/> changes them. Null: one screen,
    /// <see cref="MainScreen"/> at <see cref="Scale"/>, its work area less a 25-point menu bar.
    /// </summary>
    public IReadOnlyList<Screen>? Screens { get; init; }

    /// <summary>The user's system colors in the light appearance (<see cref="IPlatform.GetSystemColors"/>): macOS's blue unless set; null for none.</summary>
    public SystemColors? LightSystemColors { get; init; } = new(Color.FromRgb(0x00, 0x7A, 0xFF), Color.FromRgb(0xB3, 0xD7, 0xFF));

    /// <summary>The user's system colors in the dark appearance: macOS's blue unless set; null for none.</summary>
    public SystemColors? DarkSystemColors { get; init; } = new(Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0x3F, 0x63, 0x8B));

    /// <summary>What powers the computer at first (<see cref="IPlatform.Power"/>): the mains, without a battery, unless set.</summary>
    public PowerState Power { get; init; } = new(PowerSource.External, null, false);

    /// <summary>How hot the computer is at first (<see cref="IPlatform.ThermalState"/>): nothing to do unless set.</summary>
    public ThermalState ThermalState { get; init; } = ThermalState.Nominal;

    /// <summary>Whether the system saves power at first (<see cref="IPlatform.IsLowPowerMode"/>).</summary>
    public bool IsLowPowerMode { get; init; }

    /// <summary>The languages the user reads, the best first (<see cref="IPlatform.PreferredLanguages"/>): English unless set.</summary>
    public IReadOnlyList<string> PreferredLanguages { get; init; } = ["en-US"];

    /// <summary>
    /// The folder the app's own folders are in (<see cref="IPlatform.Folders"/>): a new name in the system's temporary
    /// folder for each platform unless set, so one test never finds what another wrote; nothing is made there until the app
    /// writes. A test of what an app writes gives a folder of its own, and removes it.
    /// </summary>
    public string FoldersRoot { get; init; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-headless-{Guid.NewGuid():N}");

    /// <summary>Whether the app can be opened again after it ended (<see cref="IPlatform.RelaunchAfterExit"/>).</summary>
    public bool CanRelaunch { get; init; } = true;

    /// <summary>
    /// The user's settings of how input behaves at first (<see cref="IPlatform.InputSettings"/>):
    /// <see cref="InputSettings.Default"/>'s unless set; <see cref="HeadlessPlatform.SetInputSettings"/> changes them.
    /// </summary>
    public InputSettings InputSettings { get; init; } = InputSettings.Default;

    /// <summary>Safe-area insets of every new view (a simulated notch or system bars).</summary>
    public Thickness SafeArea { get; init; }

    /// <summary>The appearance new views open in; <see cref="HeadlessView.SetColorScheme"/> switches it for one.</summary>
    public ColorScheme ColorScheme { get; init; }

    /// <summary>How scroll bars show in new views (overlaid, as with a trackpad, unless set); <see cref="HeadlessView.SetScrollBarStyle"/> switches it for one.</summary>
    public ScrollBarStyle ScrollBarStyle { get; init; }

    /// <summary>Whether new views report that the user asks for less motion; <see cref="HeadlessView.SetReducesMotion"/> switches it for one.</summary>
    public bool ReducesMotion { get; init; }

    /// <summary>
    /// What new views report the user asks of contrast (the standard look unless set); <see cref="HeadlessView.SetContrast"/>
    /// switches it for one.
    /// </summary>
    public ContrastPreference Contrast { get; init; }

    /// <summary>
    /// How much larger than standard new views report the user asks text to be (<see cref="IPlatformView.TextScale"/>):
    /// 1, the standard size, unless set; positive and finite. <see cref="HeadlessView.SetTextScale"/> changes it for one.
    /// </summary>
    public float TextScale { get; init; } = 1;

    /// <summary>
    /// The height of the strip a <see cref="TitleBarStyle.Overlay"/> title bar's buttons sit in: added to the top of
    /// such a view's safe area, as on macOS.
    /// </summary>
    public float OverlayTitleBarHeight { get; init; } = 28;

    /// <summary>
    /// Whether the handler of a view with an overlaid title bar draws the window's buttons
    /// (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>), as on Windows: false, as at first, for the system's,
    /// as on macOS. Ignored where views are screens.
    /// </summary>
    public bool HandlerDrawsWindowButtons { get; init; }

    /// <summary>
    /// Whether views' handlers draw their title bars, as the system draws none (<see cref="IPlatformView.HandlerDrawsTitleBar"/>),
    /// as on Linux compositors that leave frames to apps (GNOME's): a standard title bar is a strip
    /// <see cref="OverlayTitleBarHeight"/> high at the top of the view's safe area, the title and the window's buttons
    /// in it; an overlaid one's buttons are the handler's too. Ignored where views are screens.
    /// </summary>
    public bool HandlerDrawsTitleBars { get; init; }

    /// <summary>
    /// Whether to check every frame's damage: the frame is also drawn in full by a second renderer, and a pixel that
    /// differs from the image drawn with only the damage repainted (something changed outside the damage the handler
    /// reported) fails the frame with an <see cref="InvalidOperationException"/>. It doubles the cost of a frame.
    /// </summary>
    public bool CheckDamage { get; init; }

    /// <summary>
    /// Whether to check that handlers leave alone what a renderer may still be reading. On a real backend a view's
    /// render thread may still be drawing the scene of its frame before while the view produces a frame (see
    /// <see cref="IViewHandler.OnFrame"/>), and between the view's frames, while other views produce theirs, its last
    /// two scenes (one being drawn, one waiting). Here, after each frame, those scenes are drawn again in full: the
    /// frame before, for the view that produced this one, and the last two of every other view. A pixel that differs
    /// from the image the scene gave when it was produced (a handler changed a display list or glyph run the scene
    /// holds, say by reusing it too early) fails the frame with an <see cref="InvalidOperationException"/>. It costs a
    /// full redraw per scene checked, and one more per frame.
    /// </summary>
    public bool CheckSceneLifetime { get; init; }

    /// <summary>
    /// Whether to check that handlers tell every change to their accessibility tree. After a view's first frame its
    /// tree is pulled, as assistive technology does, and from then on kept up to date from the handler's notices
    /// alone (<see cref="IPlatformView.NotifyAccessibilityChanged"/>); after each frame it is compared with a fresh pull,
    /// and a difference (a change without a notice, a node that died untold) fails the frame with an
    /// <see cref="InvalidOperationException"/>. <see cref="HeadlessView.CheckAccessibility"/> checks between frames. It
    /// costs a walk of the tree per frame, and makes the handler build its tree.
    /// </summary>
    public bool CheckAccessibility { get; init; }

    /// <summary>The refresh interval reported in <see cref="FrameTiming"/>.</summary>
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);

    /// <summary>The fonts <see cref="IPlatform.Fonts"/> lists as installed: none unless given.</summary>
    public IReadOnlyList<SystemFont> Fonts { get; init; } = [];

    /// <summary>What <see cref="ISystemFonts.GetInterfaceFont"/> returns.</summary>
    public SystemFont? InterfaceFont { get; init; }

    /// <summary>What <see cref="ISystemFonts.GetFallbackFonts"/> returns, for every font and language: none unless given.</summary>
    public IReadOnlyList<SystemFont> FallbackFonts { get; init; } = [];

    /// <summary>
    /// The fonts <see cref="IPlatform.Fonts"/> lists, answering for themselves: a real platform's installed fonts (a test
    /// of an app on the machine's fonts), in place of <see cref="Fonts"/>, <see cref="InterfaceFont"/> and
    /// <see cref="FallbackFonts"/>, which must then be left empty.
    /// </summary>
    public ISystemFonts? SystemFonts { get; init; }

    /// <summary>
    /// Whose key conventions the platform follows (<see cref="IPlatform.KeyBindings"/>): the modifier of app shortcuts,
    /// and the bindings that turn keys the handler leaves into editing commands while text input is active (see
    /// <see cref="HeadlessView.SendKey"/>).
    /// </summary>
    public KeyBindingStyle KeyBindings { get; init; } = KeyBindingStyle.Pc;

    /// <summary>
    /// What the platform says the system and its places are called (<see cref="IPlatform.SystemNames"/>): Windows' by
    /// default, alongside its PC key conventions, whatever system the tests run on, so they read the same everywhere.
    /// </summary>
    public SystemNames SystemNames { get; init; } = SystemNames.Windows;

    /// <summary>
    /// The wall-clock time the platform's clock starts at, as its dispatcher's <see cref="Dispatcher.Time"/> reports
    /// it (whose local time zone is UTC, so a test's days don't depend on the machine's zone): 2026-01-01 unless given.
    /// </summary>
    public DateTimeOffset StartTime { get; init; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Whether the platform has a menu bar (<see cref="IPlatform.MenuBar"/>), as desktops do; phones don't.</summary>
    public bool HasMenuBar { get; init; } = true;

    /// <summary>
    /// How the app's menu bar shows in its windows, drawn by the app: as on Windows or on Linux
    /// (<see cref="IPlatform.MenusInWindows"/>); with either, the platform has no menu bar of its own
    /// (<see cref="HasMenuBar"/> must be false).
    /// </summary>
    public WindowMenuStyle MenusInWindows { get; init; }

    /// <summary>Whether the platform shows the app's icon while it runs (<see cref="IPlatform.AppTile"/>).</summary>
    public bool HasAppTile { get; init; } = true;

    /// <summary>Whether the platform has a bar for status items (<see cref="IPlatform.SupportsStatusItems"/>).</summary>
    public bool SupportsStatusItems { get; init; } = true;

    /// <summary>Whether the app can post notifications (<see cref="IPlatform.Notifications"/>): false as for a Mac app run outside a bundle.</summary>
    public bool NotificationsAvailable { get; init; } = true;

    /// <summary>
    /// The user's secrets the platform keeps (<see cref="IPlatform.Secrets"/>), as macOS keeps them in the keychain: a
    /// store of the options' own by default. One given to several platforms keeps secrets from one run of an app to the
    /// next, as the keychain outlives the app; null for a platform with none.
    /// </summary>
    public HeadlessSecretStore? Secrets { get; init; } = new();

    /// <summary>Whether the user lets the app post notifications before it asks: not asked yet, by default.</summary>
    public NotificationAccess NotificationAccess { get; init; }

    /// <summary>What the user answers when the app asks to post notifications: yes, by default.</summary>
    public bool GrantsNotificationAccess { get; init; } = true;
}

/// <summary>
/// A platform without a display, for tests and tooling. Views are in-memory images drawn by the CPU renderer, and
/// nothing happens on its own: the caller is the event loop, pumping frames with <see cref="RenderFrames"/>, injecting
/// input through <see cref="HeadlessView"/>, and moving the clock with <see cref="AdvanceTime"/>.
/// </summary>
/// <remarks>
/// <para>
/// It honors the platform contract the same way a real backend does, so behavior verified here carries over: frames
/// are produced only when requested and requests coalesce, metric changes request a frame, scenes are double-buffered,
/// and nothing reaches a handler after its view closed. Everything runs on the calling thread, which plays the UI
/// thread; rendering happens synchronously after <see cref="IViewHandler.OnFrame"/> returns.
/// </para>
/// <para>
/// While app code runs (posted work, a frame, input, a lifecycle call), the thread's synchronization context is the
/// platform's <see cref="Dispatcher"/>, as a real backend's UI thread has it: an <c>await</c> in a handler resumes as
/// posted work, so code after it runs on the UI thread, here when the test next pumps (<see cref="RunPending"/>,
/// <see cref="RunUntil(Func{bool}, TimeSpan?, bool, string?)"/>). Between calls the caller's own context is back; a
/// caller reaching into the app some other way (an accessibility node's action) does it in <see cref="RunAsApp(Action)"/>.
/// </para>
/// <para>
/// An exception a handler or the application throws comes out of the call that ran it (<see cref="RenderFrames"/>, an
/// input method of a view, <see cref="Suspend"/>): the caller, being the event loop, is the one to hear of it, so
/// <see cref="IApplication.OnUnhandledException"/> is never called.
/// </para>
/// </remarks>
public sealed partial class HeadlessPlatform : IPlatform
{
    private readonly List<HeadlessView> _views = [];
    private readonly List<HeadlessView> _pumping = [];
    private readonly HeadlessClock _clock;
    private readonly Action _runPending;
    private readonly DispatcherSynchronizationContext _context;
    // An object, not a Lock: RunUntil waits on it with Monitor.Wait.
    private readonly object _wakeLock = new();
    private bool _woken;
    private IApplication? _application;
    /// <summary>Files and URLs the system asked the app to open before it launched, in the order asked.</summary>
    private readonly Queue<Action<IApplication>> _openBeforeLaunch = new();

    private string[]? _urlSchemes;
    private readonly List<HeadlessStatusItem> _statusItems = [];

    public HeadlessPlatform(HeadlessOptions? options = null)
    {
        Options = options ?? new HeadlessOptions();
        if (!(Options.Scale > 0)) throw new ArgumentOutOfRangeException(nameof(options), "Scale must be positive.");
        if (!HeadlessView.IsTextScale(Options.TextScale))
            throw new ArgumentOutOfRangeException(nameof(options), Options.TextScale, "A text scale is positive and finite.");
        if (Options.SystemFonts is not null && (Options.Fonts.Count > 0 || Options.InterfaceFont is not null || Options.FallbackFonts.Count > 0))
            throw new ArgumentException("Give the fonts as SystemFonts or as Fonts, InterfaceFont and FallbackFonts, not both.", nameof(options));
        Fonts = Options.SystemFonts ?? new HeadlessFonts([.. Options.Fonts], Options.InterfaceFont, [.. Options.FallbackFonts]);
        _clock = new HeadlessClock(Options.StartTime);
        if (Options.HasPrimarySelection) PrimarySelection = new HeadlessClipboard();
        // Posted work runs when the test moves the platform on (RunPending, AdvanceTime, RenderFrames); a post wakes
        // only a test waiting for work from other threads (RunUntil).
        Dispatcher = new Dispatcher(WakeUp, _clock);
        _context = new DispatcherSynchronizationContext(Dispatcher);
        NoteInput();
        _runPending = () => Dispatcher.RunPending();
        if (Options.MenusInWindows != WindowMenuStyle.None && Options.HasMenuBar)
            throw new ArgumentException("The app's menu bar shows in its windows or along the top of the screen, not both: give HasMenuBar = false with MenusInWindows.", nameof(options));
        if (Options.HasMenuBar) MenuBar = new HeadlessMenuBar(this);
        if (Options.HasAppTile) AppTile = new HeadlessAppTile(this);
        if (Options.NotificationsAvailable) Notifications = new HeadlessNotifications(this);
        Secrets = Options.Secrets;
    }

    /// <summary>
    /// The UI thread's queue: the thread that made the platform, which plays it. Its own, not
    /// <see cref="Dispatcher.UIThread"/>, so platforms in tests running side by side keep apart. Posted work runs on
    /// <see cref="RunPending"/>, <see cref="AdvanceTime"/> and <see cref="RenderFrames"/>; its timers run on
    /// <see cref="Time"/>.
    /// </summary>
    public Dispatcher Dispatcher { get; }

    public HeadlessOptions Options { get; }

    public bool SupportsMultipleViews => Options.SupportsMultipleViews;

    public bool SupportsPopupWindows => Options.SupportsPopupWindows && Options.SupportsMultipleViews;

    public bool PlacesPopupWindows => SupportsPopupWindows && Options.PlacesPopupWindows;

    public bool ShowsWindowDocuments => Options.ShowsWindowDocuments && Options.SupportsMultipleViews;

    /// <inheritdoc/>
    /// <remarks>False: tabs are left to the platforms that have them; the tab group a view asks for is recorded (<see cref="HeadlessView.TabGroup"/>).</remarks>
    public bool SupportsWindowTabs => false;

    public KeyBindingStyle KeyBindings => Options.KeyBindings;

    public SystemNames SystemNames => Options.SystemNames;

    public bool HasInstalledIcon => Options.HasInstalledIcon;

    /// <summary>The picture the app last set for itself (<see cref="IPlatform.SetApplicationIcon"/>); null for the default.</summary>
    public Bitmap? ApplicationIcon { get; private set; }

    /// <inheritdoc/>
    public void SetApplicationIcon(Bitmap? icon)
    {
        Dispatcher.VerifyAccess();
        ApplicationIcon = icon;
    }

    private readonly List<Uri> _openedUrls = new();

    /// <summary>The URLs the app opened (<see cref="IPlatform.OpenUrl"/>), in order, whether or not the system had an app for them.</summary>
    public IReadOnlyList<Uri> OpenedUrls => _openedUrls;

    /// <inheritdoc/>
    /// <remarks>Nothing opens: the URL is recorded in <see cref="OpenedUrls"/>, and the answer is <see cref="HeadlessOptions.OpensUrls"/>.</remarks>
    public bool OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri) throw new ArgumentException($"'{url}' is not an absolute URL.", nameof(url));
        Dispatcher.VerifyAccess();
        _openedUrls.Add(url);
        return Options.OpensUrls;
    }

    /// <summary>The menu bar, kept in memory; null without <see cref="HeadlessOptions.HasMenuBar"/>.</summary>
    public HeadlessMenuBar? MenuBar { get; }

    INativeMenuBar? IPlatform.MenuBar => MenuBar;

    /// <inheritdoc/>
    public WindowMenuStyle MenusInWindows => Options.MenusInWindows;

    /// <summary>The app's icon, kept in memory; null without <see cref="HeadlessOptions.HasAppTile"/>.</summary>
    public HeadlessAppTile? AppTile { get; }

    IAppTile? IPlatform.AppTile => AppTile;

    /// <summary>The notification center, kept in memory; null without <see cref="HeadlessOptions.NotificationsAvailable"/>.</summary>
    public HeadlessNotifications? Notifications { get; }

    INotifications? IPlatform.Notifications => Notifications;

    /// <summary>The user's secrets, kept in memory (<see cref="HeadlessOptions.Secrets"/>); null where the options give none.</summary>
    public HeadlessSecretStore? Secrets { get; }

    ISecretStore? IPlatform.Secrets => Secrets;

    public bool SupportsStatusItems => Options.SupportsStatusItems;

    /// <summary>The status items in the bar, in the order they were made.</summary>
    public IReadOnlyList<HeadlessStatusItem> StatusItems => _statusItems;

    public IStatusItem CreateStatusItem(Action<StatusItemPress>? pressed, Func<DragEvent, DropEffects>? dragged = null)
    {
        Dispatcher.VerifyAccess();
        if (!SupportsStatusItems) throw new NotSupportedException("This platform has no bar for status items.");
        var item = new HeadlessStatusItem(this, pressed, dragged);
        _statusItems.Add(item);
        return item;
    }

    internal void RemoveStatusItem(HeadlessStatusItem item) => _statusItems.Remove(item);

    /// <summary>
    /// The command of the menu bar whose shortcut is <paramref name="e"/>, chosen as the platform does with a key the
    /// view's handler left: whether there was one.
    /// </summary>
    internal bool PerformMenuShortcut(in KeyEvent e)
    {
        if (e.Kind != KeyEventKind.Down || MenuBar?.FindShortcut(e) is not { } item) return false;
        item.Choose();
        return true;
    }

    /// <summary>Tells the application of a response to a notification, as the platform does once it launched.</summary>
    internal void TellNotificationResponse(NotificationResponse response)
    {
        var application = Application;
        using var app = EnterAppCode();
        application.OnNotificationResponse(response);
    }

    /// <summary>Tells the application the user dismissed one of its notifications.</summary>
    internal void TellNotificationDismissed(string id)
    {
        var application = Application;
        using var app = EnterAppCode();
        application.OnNotificationDismissed(id);
    }

    /// <summary>An in-memory clipboard shared by the platform's views.</summary>
    public HeadlessClipboard Clipboard { get; } = new();

    IClipboard IPlatform.Clipboard => Clipboard;

    /// <summary>
    /// The primary selection, in memory, where <see cref="HeadlessOptions.HasPrimarySelection"/> gives the platform one
    /// (as a Linux desktop has); null otherwise, as on macOS and Windows. A test sets it as another app's selection would,
    /// and reads what the app's text boxes selected.
    /// </summary>
    public HeadlessClipboard? PrimarySelection { get; }

    IClipboard? IPlatform.PrimarySelection => PrimarySelection;

    private readonly HashSet<string> _dataTypes = new(StringComparer.Ordinal);

    /// <summary>The app's own kinds of data its views take in drags (<see cref="IPlatform.RegisterDataTypes"/>).</summary>
    public IReadOnlySet<string> RegisteredDataTypes => _dataTypes;

    /// <inheritdoc/>
    public void RegisterDataTypes(IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't a kind of data an app names: reverse DNS, as 'com.example.note'.", nameof(types));
        }
        foreach (var type in types) _dataTypes.Add(type);
    }

    /// <summary>
    /// The drag the app started last (<see cref="IPlatformView.StartDrag"/>), which the test moves on; still here once
    /// it ended (<see cref="HeadlessDragSession.IsEnded"/>), until the next one starts.
    /// </summary>
    public HeadlessDragSession? DragSession { get; internal set; }

    /// <summary>The fonts given in <see cref="HeadlessOptions.Fonts"/>, in that order.</summary>
    public ISystemFonts Fonts { get; }

    /// <summary>The open views, in creation order.</summary>
    public IReadOnlyList<HeadlessView> Views => _views;

    /// <summary>
    /// The platform clock, used for frame timing and the dispatcher's timers. Starts at zero and moves only through
    /// <see cref="AdvanceTime"/>.
    /// </summary>
    public TimeSpan Time => _clock.Now;

    /// <summary>Whether the app is in the background (between <see cref="Suspend"/> and <see cref="Resume"/>).</summary>
    public bool IsSuspended { get; private set; }

    /// <summary>Starts <paramref name="application"/>: the platform is ready, so it receives <see cref="IApplication.OnLaunched"/>.</summary>
    public void Launch(IApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        if (_application is not null) throw new InvalidOperationException("The platform has already launched an application.");
        _application = application;
        using var app = EnterAppCode();
        application.OnLaunched(this);
        // Files and URLs the system was asked to open before (those that launched the app), in order.
        while (_openBeforeLaunch.Count > 0)
        {
            _openBeforeLaunch.Dequeue()(application);
        }
    }

    /// <summary>
    /// Asks the app to open <paramref name="paths"/>, as the system does when the user opens documents of the app's
    /// types (in the Finder, or on its Dock icon): the application hears of them now, or, before <see cref="Launch"/>,
    /// once it has launched (as files that launched it do).
    /// </summary>
    /// <param name="paths">Full paths of files or folders that exist: the system asks for no others.</param>
    /// <exception cref="ArgumentException">No paths, or one that isn't a full path to something that exists.</exception>
    public void OpenFiles(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Length == 0) throw new ArgumentException("The system asks to open at least one file.", nameof(paths));
        var files = new PickedFile[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            files[i] = new PickedFile(paths[i]);
            if (!File.Exists(paths[i]) && !Directory.Exists(paths[i]))
            {
                throw new ArgumentException($"\"{paths[i]}\" doesn't exist: the system asks to open only what does.", nameof(paths));
            }
        }
        Open(application => application.OnOpenFiles(files));
    }

    /// <summary>
    /// Asks the app to open <paramref name="urls"/>, as the system does when another app or a web page opens a link of a
    /// scheme the app declares (<see cref="HeadlessOptions.UrlSchemes"/>): the application hears of them now, or, before
    /// <see cref="Launch"/>, once it has launched (as links that launched it do), in order with files asked for.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// No URLs, or one that is relative, a file's (those are <see cref="OpenFiles"/>), or of a scheme the app doesn't
    /// declare: the system sends none of those.
    /// </exception>
    public void OpenUrls(params Uri[] urls)
    {
        ArgumentNullException.ThrowIfNull(urls);
        if (urls.Length == 0) throw new ArgumentException("The system asks to open at least one URL.", nameof(urls));
        foreach (var url in urls)
        {
            ArgumentNullException.ThrowIfNull(url, nameof(urls));
            if (!url.IsAbsoluteUri) throw new ArgumentException($"\"{url}\" is relative: the system sends only absolute URLs.", nameof(urls));
            if (url.IsFile) throw new ArgumentException($"\"{url}\" is a file's: the system asks to open files with OpenFiles.", nameof(urls));
            if (!UrlSchemes.Contains(url.Scheme))
            {
                throw new ArgumentException($"The app declares no scheme \"{url.Scheme}\" (HeadlessOptions.UrlSchemes): the system sends it none of those links.", nameof(urls));
            }
        }
        Uri[] copy = [.. urls];
        Open(application => application.OnOpenUrls(copy));
    }

    /// <summary>
    /// Plays another run of the app started while this one runs, handing over <paramref name="arguments"/> and
    /// <paramref name="workingDirectory"/> (<see cref="IApplication.OnSecondInstance"/>): the application hears of it
    /// now, or, before <see cref="Launch"/>, once it has launched, in order with what the system asked it to open.
    /// </summary>
    /// <param name="workingDirectory">Where the other run started: a full path; the test's current folder unless given.</param>
    public void StartSecondInstance(IReadOnlyList<string> arguments, string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        workingDirectory ??= Environment.CurrentDirectory;
        if (!System.IO.Path.IsPathFullyQualified(workingDirectory))
            throw new ArgumentException($"\"{workingDirectory}\" is relative: a run hands over the full path of its folder.", nameof(workingDirectory));
        var instance = new SecondInstance([.. arguments], workingDirectory);
        Open(application => application.OnSecondInstance(instance));
    }

    /// <summary>The schemes of <see cref="HeadlessOptions.UrlSchemes"/>, in lower case.</summary>
    public IReadOnlyList<string> UrlSchemes => _urlSchemes ??= [.. Options.UrlSchemes.Select(scheme => scheme.ToLowerInvariant()).Distinct()];

    /// <summary>Tells the application of what the system asked it to open: now, or once it has launched.</summary>
    private void Open(Action<IApplication> tell)
    {
        if (_application is null)
        {
            _openBeforeLaunch.Enqueue(tell);
            return;
        }
        var application = _application;
        using var app = EnterAppCode();
        tell(application);
    }

    public IPlatformView CreateView(ViewOptions options, IViewHandler handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        if (HasExited) throw new InvalidOperationException("The application has exited.");
        if (!SupportsMultipleViews && _views.Count > 0)
            throw new NotSupportedException("This platform shows one view at a time.");
        HeadlessView.CheckMinSize(options.MinSize, nameof(options));
        if (options.Kind == WindowKind.Popup)
        {
            if (!SupportsPopupWindows) throw new NotSupportedException("This platform has no popup windows (HeadlessOptions.SupportsPopupWindows).");
            if (options.Owner is null) throw new ArgumentException("A popup window is shown over its owner: give one.", nameof(options));
        }
        if (!SupportsMultipleViews)
        {
            var screen = Options.ScreenSize ?? options.Size;
            var only = new HeadlessView(this, options, handler, new ViewMetrics(screen, Options.Scale, SafeAreaOf(options.Borderless ? TitleBarStyle.None : options.TitleBar, fullScreen: false), default), null);
            _views.Add(only);
            return only;
        }
        if (!(options.MaxSize.Width >= 0 && options.MaxSize.Height >= 0))
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxSize, "A maximum size has sides that are numbers, none negative.");
        var size = Size.Min(Size.Max(options.Placement?.Bounds.Size ?? options.Size, options.MinSize), Size.Max(options.MaxSize, options.MinSize));
        var main = Options.MainScreen;
        var position = options.Placement is { } placement && IsOnMainScreen(new Rect(placement.Bounds.Position, size))
            ? placement.Bounds.Position
            : new Point(main.X + (main.Width - size.Width) / 2, main.Y + (main.Height - size.Height) / 2);
        var borderless = options.Borderless || options.Kind == WindowKind.Popup;
        var view = new HeadlessView(this, options, handler, new ViewMetrics(size, Options.Scale, SafeAreaOf(borderless ? TitleBarStyle.None : options.TitleBar, fullScreen: false), default),
            new Rect(position, size));
        _views.Add(view);
        if (options.Placement is { IsFullScreen: true }) view.TrySetFullScreen(true);
        return view;
    }

    /// <summary>
    /// A view's safe area: the options', with the strip an overlaid title bar's buttons sit in outside full screen, or
    /// the title bar the handler draws (<see cref="HeadlessOptions.HandlerDrawsTitleBars"/>).
    /// </summary>
    internal Thickness SafeAreaOf(TitleBarStyle titleBar, bool fullScreen)
    {
        var safeArea = Options.SafeArea;
        if ((titleBar == TitleBarStyle.Overlay || (titleBar == TitleBarStyle.Standard && Options.HandlerDrawsTitleBars)) && SupportsMultipleViews && !fullScreen)
        {
            safeArea = safeArea with { Top = MathF.Max(safeArea.Top, Options.OverlayTitleBarHeight) };
        }
        return safeArea;
    }

    /// <summary>Whether a window with <paramref name="bounds"/> can be got hold of on the main screen: see <see cref="HeadlessOptions.MainScreen"/>.</summary>
    private bool IsOnMainScreen(Rect bounds)
    {
        var top = new Rect(bounds.X, bounds.Y, bounds.Width, MathF.Min(24, bounds.Height));
        if (!top.Intersects(Options.MainScreen)) return false;
        var shown = top.Intersect(Options.MainScreen);
        return shown.Width >= MathF.Min(64, bounds.Width) && shown.Height > 0;
    }

    /// <summary>
    /// Runs the work posted to the <see cref="Dispatcher"/> by then, as an event loop does on each pass: once, so work
    /// that posts more leaves it for the next pass. Returns how many callbacks ran.
    /// </summary>
    public int RunPending()
    {
        using var app = EnterAppCode();
        return Dispatcher.RunPending();
    }

    /// <summary>
    /// Runs posted work until <paramref name="condition"/> holds, waiting for work that other threads post (a download,
    /// a decode, a query finishing) as an event loop sleeps until it is woken. The condition is checked after each pass
    /// and before each wait, so one that already holds returns at once. The clock doesn't move
    /// (<see cref="AdvanceTime"/>), so work that waits on a dispatcher timer needs the clock moved instead (or
    /// <see cref="RunInRealTime(Func{bool}, TimeSpan?, bool, string?)"/>). An exception posted work throws comes out of this call.
    /// </summary>
    /// <param name="timeout">
    /// How long to wait in real time before giving up, which fails: <see cref="DefaultWait"/> unless given, and a given
    /// limit is multiplied by <see cref="WaitScaleVariable"/> as the default is. It only bounds a test that would
    /// otherwise hang; nothing here measures or waits for time.
    /// </param>
    /// <param name="frames">
    /// Whether each pass also produces the frames the views asked for (<see cref="RenderFrames"/>), as an event loop
    /// does after the work it ran: for a condition on what a window shows (its layout, its accessibility tree), which
    /// work posted from another thread changes only once a frame lays it out. Without, only posted work runs.
    /// </param>
    /// <exception cref="TimeoutException">The condition didn't hold within <paramref name="timeout"/>.</exception>
    public void RunUntil(Func<bool> condition, TimeSpan? timeout = null, bool frames = false,
        [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var limit = timeout is { } given ? ScaledWait(given) : DefaultWait;
        var waited = Stopwatch.StartNew();
        while (true)
        {
            if (frames) RenderFrames();
            else RunPending();
            if (condition()) return;
            var left = limit - waited.Elapsed;
            lock (_wakeLock)
            {
                while (!_woken)
                {
                    if (left <= TimeSpan.Zero || !Monitor.Wait(_wakeLock, left))
                    {
                        throw new TimeoutException($"Waited {limit.TotalSeconds:0.#} s for {expression ?? "a condition"}, which never held"
                            + (frames ? "." : " (no frames were produced while waiting: a condition on what a window shows needs them).")
                            + $" On a busy machine, give waits longer with {WaitScaleVariable}.");
                    }
                    left = limit - waited.Elapsed;
                }
                _woken = false;
            }
        }
    }

    /// <summary>
    /// Runs posted work as <see cref="RunUntil(Func{bool}, TimeSpan?, bool, string?)"/> does until <paramref name="task"/>
    /// is done. Waiting on the condition <c>task.IsCompleted</c> instead would miss a task done on another thread without
    /// posting anything (one a worker thread completes, or the thread pool after an <c>await</c> with
    /// <c>ConfigureAwait(false)</c>): nothing wakes the wait, which sleeps to its limit and fails if the task was done
    /// after the condition was last checked. Here the task's completion wakes the wait as posted work does.
    /// </summary>
    /// <exception cref="TimeoutException">The task wasn't done within <paramref name="timeout"/>.</exception>
    public void RunUntil(Task task, TimeSpan? timeout = null, bool frames = false,
        [CallerArgumentExpression(nameof(task))] string? expression = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        WakeWhenDone(task);
        RunUntil(() => task.IsCompleted, timeout, frames, $"{expression ?? "the task"} to be done");
    }

    /// <summary>
    /// Runs in real time as <see cref="RunInRealTime(Func{bool}, TimeSpan?, bool, string?)"/> does until
    /// <paramref name="task"/> is done, woken by its completion (see <see cref="RunUntil(Task, TimeSpan?, bool, string?)"/>).
    /// </summary>
    /// <exception cref="TimeoutException">The task wasn't done within <paramref name="timeout"/>.</exception>
    public void RunInRealTime(Task task, TimeSpan? timeout = null, bool frames = false, [CallerArgumentExpression(nameof(task))] string? expression = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        WakeWhenDone(task);
        RunInRealTime(() => task.IsCompleted, timeout, frames, $"{expression ?? "the task"} to be done");
    }

    // Wakes a wait once the task is done, on whatever thread finishes it.
    private void WakeWhenDone(Task task)
    {
        if (task.IsCompleted) return;
        _ = task.ContinueWith(static (_, platform) => ((HeadlessPlatform)platform!).WakeUp(), this, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>
    /// Runs as a real event loop does until <paramref name="condition"/> holds: posted work as it is posted, and the
    /// clock moving with real time, so each dispatcher timer fires when it falls due (a pause after typing, a delayed
    /// save). For an app driven in real time from another thread, as an automation client drives it; tests that
    /// decide what time it is move the clock themselves (<see cref="AdvanceTime"/>) and wait with <see cref="RunUntil(Func{bool}, TimeSpan?, bool, string?)"/>.
    /// An exception posted work or a timer throws comes out of this call.
    /// </summary>
    /// <param name="timeout">
    /// How long to run before giving up, which fails: <see cref="DefaultWait"/> unless given, and a given limit is
    /// multiplied by <see cref="WaitScaleVariable"/> as the default is.
    /// </param>
    /// <param name="frames">
    /// Whether the views' frames are produced too, as a display asks for them: after each pass, and a refresh interval
    /// apart while a view keeps asking. Without, only work and timers run (<see cref="RenderFrames"/> isn't called).
    /// </param>
    /// <exception cref="TimeoutException">The condition didn't hold within <paramref name="timeout"/>.</exception>
    public void RunInRealTime(Func<bool> condition, TimeSpan? timeout = null, bool frames = false,
        [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var limit = timeout is { } given ? ScaledWait(given) : DefaultWait;
        var real = Stopwatch.StartNew();
        var start = _clock.Now;
        while (true)
        {
            // The clock catches up with real time, firing what fell due on the way; then what was posted runs.
            var now = start + real.Elapsed;
            AdvanceTime(now > _clock.Now ? now - _clock.Now : TimeSpan.Zero);
            if (frames) RenderFrames();
            if (condition()) return;
            var left = limit - real.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                throw new TimeoutException($"Ran {limit.TotalSeconds:0.#} s in real time for {expression ?? "a condition"}, which never held."
                    + $" On a busy machine, give waits longer with {WaitScaleVariable}.");
            }
            // Sleep until work is posted, the next timer is due, or the time is up.
            var sleep = _clock.NextDue is { } due ? Min(left, due - _clock.Now) : left;
            if (frames && NextFrameDue() is { } frame) sleep = Min(sleep, frame > _clock.Now ? frame - _clock.Now : TimeSpan.Zero);
            lock (_wakeLock)
            {
                if (!_woken && sleep > TimeSpan.Zero) Monitor.Wait(_wakeLock, sleep);
                _woken = false;
            }
        }

        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    }

    /// <summary>When the next frame a view asked for is due: a refresh interval on for one asked for now, or the time one asked for.</summary>
    private TimeSpan? NextFrameDue()
    {
        TimeSpan? next = null;
        foreach (var view in _views)
        {
            if (view.IsClosed) continue;
            var due = view.IsFrameRequested ? _clock.Now + Options.RefreshInterval : view.FrameDueAt;
            if (due is { } at && (next is null || at < next)) next = at;
        }
        return next;
    }

    /// <summary>
    /// The environment variable that multiplies every limit <see cref="RunUntil(Func{bool}, TimeSpan?, bool, string?)"/> and <see cref="RunInRealTime(Func{bool}, TimeSpan?, bool, string?)"/> wait
    /// for, the default and given ones alike: <c>CIS_WAIT_SCALE=3</c> on a slow or busy machine.
    /// </summary>
    public const string WaitScaleVariable = "CIS_WAIT_SCALE";

    // Read once, before DefaultWait (static initializers run in the order written).
    private static readonly double s_waitScale = WaitScale();

    /// <summary>
    /// How long <see cref="RunUntil(Func{bool}, TimeSpan?, bool, string?)"/> and <see cref="RunInRealTime(Func{bool}, TimeSpan?, bool, string?)"/> wait unless told: 10 seconds, times
    /// <see cref="WaitScaleVariable"/> when that is set to a positive number. Waits only bound tests that would otherwise
    /// hang, so a longer one changes no result, only how soon a hang is reported.
    /// </summary>
    public static TimeSpan DefaultWait { get; } = ScaledWait(TimeSpan.FromSeconds(10));

    /// <summary>
    /// <paramref name="limit"/> times <see cref="WaitScaleVariable"/> (when set to a positive number): how a wait's limit
    /// stretches on a slow or busy machine. A limit too long to multiply is the longest there is.
    /// </summary>
    public static TimeSpan ScaledWait(TimeSpan limit)
    {
        var scale = s_waitScale;
        return limit.Ticks <= TimeSpan.MaxValue.Ticks / scale ? TimeSpan.FromTicks((long)(limit.Ticks * scale)) : TimeSpan.MaxValue;
    }

    private static double WaitScale() =>
        double.TryParse(Environment.GetEnvironmentVariable(WaitScaleVariable), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var scale) && scale > 0 && double.IsFinite(scale) ? scale : 1;

    // Called from any thread when work is posted.
    private void WakeUp()
    {
        lock (_wakeLock)
        {
            _woken = true;
            Monitor.PulseAll(_wakeLock);
        }
    }

    /// <summary>Makes the platform's dispatcher the thread's synchronization context until disposed (see the remarks).</summary>
    internal AppCodeScope EnterAppCode() => new(_context);

    /// <summary>
    /// Runs <paramref name="code"/> as the platform runs the app's own: on this thread, with the platform's dispatcher
    /// as its synchronization context, so what the app starts and awaits in it carries on in posted work, on the UI
    /// thread. For calling into the app as a part of the system does, outside the platform's own calls: assistive
    /// technology's actions on the accessibility tree (a link pressed, a slider stepped, a selection set), a test's step.
    /// Called from app code, it just runs it.
    /// </summary>
    /// <remarks>
    /// Without it, the app's code after its first <c>await</c> resumes on a thread-pool thread (the caller's thread has
    /// no context), off the UI thread, where reactive state refuses it.
    /// </remarks>
    public void RunAsApp(Action code)
    {
        ArgumentNullException.ThrowIfNull(code);
        using var app = EnterAppCode();
        code();
    }

    /// <inheritdoc cref="RunAsApp(Action)"/>
    public T RunAsApp<T>(Func<T> code)
    {
        ArgumentNullException.ThrowIfNull(code);
        using var app = EnterAppCode();
        return code();
    }

    /// <summary>
    /// Runs the work posted by then (<see cref="RunPending"/>), then produces a frame for every open view that requested
    /// one; returns how many frames were produced.
    /// </summary>
    public int RenderFrames()
    {
        using var app = EnterAppCode();
        Dispatcher.RunPending();
        // Handlers may open or close views while producing a frame: walk a snapshot (in a reused list, so a pump
        // allocates nothing). Views opened meanwhile get their first frame on the next pump; views closed meanwhile
        // produce nothing.
        _pumping.Clear();
        _pumping.AddRange(_views);
        var produced = 0;
        foreach (var view in _pumping)
        {
            if (view.RenderFrame()) produced++;
        }
        _pumping.Clear();
        return produced;
    }

    /// <summary>
    /// Moves the clock on by <paramref name="delta"/>. Each dispatcher timer due on the way fires at the time it is due,
    /// in the order they are due, and the work it posts runs before the clock moves on; a repeating timer fires as often
    /// as it falls due. Then the work posted by then runs (<see cref="RunPending"/>). Frames aren't produced: that is
    /// <see cref="RenderFrames"/>.
    /// </summary>
    public void AdvanceTime(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delta), "The clock only moves forward.");
        using var app = EnterAppCode();
        _clock.AdvanceTo(_clock.Now + delta, _runPending);
        Dispatcher.RunPending();
    }

    /// <summary>When the next dispatcher timer falls due on <see cref="Time"/>, or null if none is pending: what a wait that doesn't move the clock can say it is waiting on.</summary>
    public TimeSpan? NextTimerDue => _clock.NextDue;

    /// <summary>Moves the app to the background: frames stop until <see cref="Resume"/>, though requests are kept.</summary>
    public void Suspend()
    {
        var application = Application;
        if (IsSuspended) return;
        IsSuspended = true;
        using var app = EnterAppCode();
        application.OnSuspended();
    }

    public void Resume()
    {
        var application = Application;
        if (!IsSuspended) return;
        IsSuspended = false;
        using var app = EnterAppCode();
        application.OnResumed();
    }

    public void SimulateLowMemory()
    {
        var application = Application;
        using var app = EnterAppCode();
        application.OnLowMemory();
    }

    /// <summary>Whether the app has ended (<see cref="Exit"/>).</summary>
    public bool HasExited { get; private set; }

    /// <summary>
    /// Ends the app as the user choosing Quit does: asks every open view whether it may close
    /// (<see cref="IViewHandler.OnCloseRequested"/>); if all agree, closes them and tells the application it is exiting
    /// (<see cref="IApplication.OnExiting"/>), once. Posted work no longer runs from then on, as on a desktop backend
    /// once its loop ended. Unlike there, the last view closing doesn't end the app here: the caller runs the loop, and
    /// ends it with this. What the application throws comes out of this call.
    /// </summary>
    /// <returns>Whether the app ended: false if a view refused to close, which leaves every view open.</returns>
    public bool Exit()
    {
        var application = Application;
        if (HasExited) return true;
        using var app = EnterAppCode();
        foreach (var view in _views.ToArray())
        {
            if (!view.AsksToClose()) return false;
        }
        foreach (var view in _views.ToArray()) view.Dispose();
        HasExited = true;
        Dispatcher.Shutdown();
        ReleaseSleepPreventions();
        _globalShortcuts?.ReleaseAll();
        try
        {
            application.OnExiting();
        }
        finally
        {
            // What the app still records (or starts to) stops with the run, as on a desktop backend.
            EndScreenRecordings();
            _hid?.EndWithRun();
        }
        return true;
    }

    private IApplication Application =>
        _application ?? throw new InvalidOperationException("Launch an application before driving its lifecycle.");

    internal void Remove(HeadlessView view) => _views.Remove(view);
}

/// <summary>
/// The platform's dispatcher as the thread's synchronization context while app code runs; the context before is put
/// back when disposed. A struct, so entering allocates nothing.
/// </summary>
internal readonly ref struct AppCodeScope
{
    private readonly SynchronizationContext? _previous;
    private readonly bool _entered;

    public AppCodeScope(SynchronizationContext context)
    {
        _previous = SynchronizationContext.Current;
        _entered = !ReferenceEquals(_previous, context);
        if (_entered) SynchronizationContext.SetSynchronizationContext(context);
    }

    public void Dispose()
    {
        if (_entered) SynchronizationContext.SetSynchronizationContext(_previous);
    }
}

/// <summary>A fixed list of fonts: what a test says is installed.</summary>
internal sealed class HeadlessFonts(SystemFont[] fonts, SystemFont? interfaceFont, SystemFont[] fallbackFonts) : ISystemFonts
{
    public IReadOnlyList<SystemFont> GetFonts() => fonts;

    public IReadOnlyList<SystemFont> GetFamily(string familyName)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        return Array.FindAll(fonts, font => string.Equals(font.FamilyName, familyName, StringComparison.OrdinalIgnoreCase));
    }

    public SystemFont? GetInterfaceFont() => interfaceFont;

    public IReadOnlyList<SystemFont> GetFallbackFonts(SystemFont font, string language)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(language);
        return fallbackFonts;
    }
}
