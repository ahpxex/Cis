using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;
using Path = System.IO.Path;

namespace Cis.Gallery;

/// <summary>
/// Windows: what the gallery's own window shows of a document (its file and unsaved changes) and lets the user do with
/// it; how it shows (its opacity, its ratio, captures, desktops, the system's lists, kiosk mode); windows of other shapes
/// (a utility panel, a panel over other apps on the system's material, a borderless window drawn in any shape, documents
/// as tabs); a file as the system shows it; the app as a whole: the alert sound, whether it is in the Dock (the taskbar,
/// as the platform calls it), what the system tells it, and what it shows outside its windows; and the computer: its
/// condition, its printers, and where it is, once the user asks and allows it.
/// </summary>
public static partial class WindowsPage
{
    /// <summary>The titles of the windows the page opens, which the walk and the tests find them by.</summary>
    public const string InspectorTitle = "Inspector";

    public const string OverlayTitle = "Now Playing";
    public const string BadgeTitle = "Sticky Note";
    public const string DocumentTitle = "Document";

    /// <summary>The tab group of the page's documents.</summary>
    public const string DocumentGroup = "cis-gallery-documents";

    private static readonly ActivationPolicy[] s_policies = [ActivationPolicy.Regular, ActivationPolicy.Accessory];

    public static void Build() =>
        Page(GalleryPage.Windows, () =>
        {
            var window = UseWindow();
            // Built before the window opens, outside an app (a bare window), it describes a Mac.
            var platform = window.Application?.Platform;
            var names = platform?.SystemNames ?? SystemNames.MacOS;
            ThisWindow(window, names, platform?.ShowsWindowDocuments ?? true);
            HowItShows(window, names);
            OtherShapes(window, names, platform?.SupportsWindowTabs ?? true);
            AFile(window, names);
            TheApp(window, names);
            OutsideTheWindows(window, names);
            // What the system says of itself, once the window is open in the app that asks.
            Show(() => window.Application is not null, () =>
            {
                TheComputer(window, window.Application!, names);
                WhereItIs(window, window.Application!, names);
            });
            if (platform?.KeyBindings == KeyBindingStyle.Pc)
            {
                Keyboard(
                    ("Alt+F4", "Closes the window in front: a panel, a document, or the gallery."),
                    ("F11", "Puts the gallery in full screen, and takes it out again."),
                    ("Escape", "Closes the sticky note and the panel over other apps when they have the keyboard."));
            }
            else
            {
                Keyboard(
                    ("Command-W", "Closes the window in front: a panel, a document tab, or the gallery."),
                    ("Command-Shift-\\", "Shows all the tabs of the documents' window, as any window of tabs does."),
                    ("Escape", "Closes the sticky note and the panel over other apps when they have the keyboard."));
            }
            ScreenReader("Each window reads as a window of its title. The utility panel and the panel over other apps are panels: " +
                "VoiceOver reaches them with VO-F2 as it does the app's other windows; the panel over other apps reads in " +
                "front of whatever app is active.",
                windows: "Each window reads as a window of its title. The utility panel and the panel over other " +
                    "apps are windows of their own, which Alt+Tab reaches as it does the app's other windows; the " +
                    "panel over other apps stays in front of whatever app is active.",
                linux: "Each window reads as a frame of its title. The utility panel and the panel over other apps are " +
                    "windows of their own, which Alt+Tab or the desktop's window switching reaches as it does the app's " +
                    "other windows.");
        });

    /// <summary>
    /// The gallery's window as a document's: the file it shows and its unsaved changes, where the system shows them with a
    /// window, and what the user may do with it. Put back as the page goes.
    /// </summary>
    private static void ThisWindow(Window window, SystemNames names, bool showsDocuments)
    {
        Example("This window", () =>
        {
            var edited = new Signal<bool>(false);
            var file = new Signal<string?>(null);
            var resize = new Signal<bool>(true);
            var minimize = new Signal<bool>(true);
            var maximize = new Signal<bool>(true);
            var close = new Signal<bool>(true);
            Reactive.Reactive.Follow(() => edited.Value, value => window.IsDocumentEdited = value, initially: false);
            Reactive.Reactive.Follow(() => file.Value, value => window.RepresentedFile = value, initially: false);
            Reactive.Reactive.Follow(() => (resize.Value ? WindowAbilities.Resize : 0) | (minimize.Value ? WindowAbilities.Minimize : 0) |
                (maximize.Value ? WindowAbilities.Maximize : 0) | (close.Value ? WindowAbilities.Close : 0),
                value => window.Abilities = value, initially: false);
            OnCleanup(() =>
            {
                if (!window.IsOpen) return;
                window.IsDocumentEdited = false;
                window.RepresentedFile = null;
                window.Abilities = WindowAbilities.All;
            });

            StackPanel(spacing: 12, content: () =>
            {
                if (showsDocuments)
                {
                    CheckBox(edited, text: "Unsaved changes", style: CheckBoxStyle.Switch);
                    Note("The close button shows a dot, as a document's does before it is saved.");
                    StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
                    {
                        Button("Show a File…", onClick: () => _ = window.Dispatcher.Observe(ChooseFile(window, file)));
                        Button("No File", enabled: Bind(() => file.Value is not null), onClick: () => file.Value = null);
                    });
                    Note(() => file.Value is { } path
                        ? $"The title bar shows {Path.GetFileName(path)} and its icon: Command-click the title for the folders it is in, or drag the icon to another app."
                        : "Shown with a file, the title bar has its icon: dragged, it is the file; Command-clicked, the folders it is in.");
                }
                else
                {
                    Note($"{names.System} shows neither the file a window shows nor its unsaved changes: an app that has them " +
                        "says so itself, in its title or its toolbar.");
                }
                Label("What the user may do", fontWeight: 600);
                Flex(wrap: true, spacing: 16, content: () =>
                {
                    CheckBox(resize, text: "Resize");
                    CheckBox(minimize, text: "Minimize");
                    CheckBox(maximize, text: "Zoom and full screen");
                    CheckBox(close, text: "Close");
                });
            });
        });
    }

    /// <summary>
    /// What the window asks of the system beyond its size and place. What the system doesn't give an app stays as it was,
    /// and the page says so. Put back as the page goes.
    /// </summary>
    private static void HowItShows(Window window, SystemNames names)
    {
        Example("How it shows", () =>
        {
            var opacity = new Signal<double>(window.Opacity * 100);
            var kiosk = new Signal<bool>(window.IsKiosk);
            var refused = new Signal<string?>(null);
            OnCleanup(() =>
            {
                if (!window.IsOpen) return;
                window.Opacity = 1;
                window.IsContentProtected = false;
                window.AspectRatio = null;
                window.ShowsOnAllDesktops = false;
                window.IsListed = true;
                window.ShowsWindowButtons = true;
                window.IsKiosk = false;
            });

            // Asks for it and reads back what the window has: a system without it leaves the window as it was.
            void Asked(string what, bool given) => refused.Value = given ? null : $"{names.System} doesn't give an app that here: {what}.";
            void Option(string text, bool initial, Action<bool> set, Func<bool> get)
            {
                var on = new Signal<bool>(initial);
                CheckBox(on, text: text, style: CheckBoxStyle.Switch, onCheckedChanged: value =>
                {
                    // Put back below, not asked for.
                    if (get() == value) return;
                    set(value);
                    Asked(text, get() == value);
                    if (get() != value) window.Dispatcher.Post(() => on.Value = get());
                });
            }

            StackPanel(spacing: 12, content: () =>
            {
                Flex(spacing: 12, alignItems: Alignment.Center, content: () =>
                {
                    Label("Opacity");
                    Slider(opacity, minimum: 30, maximum: 100, step: 5, width: 180, accessibilityLabel: "Window opacity", onValueChanged: value =>
                    {
                        var asked = (float)(value / 100);
                        if (window.Opacity == asked) return;
                        window.Opacity = asked;
                        var given = window.Opacity == asked;
                        Asked("Opacity", given);
                        if (!given) window.Dispatcher.Post(() => opacity.Value = window.Opacity * 100);
                    });
                    Label(() => $"{opacity.Value:F0} %", style: LabelStyle.Secondary);
                });
                Option("Keep its proportions", false, on => window.AspectRatio = on ? window.Metrics.Size.Width / window.Metrics.Size.Height : null, () => window.AspectRatio is not null);
                Option("Keep it out of captures", false, on => window.IsContentProtected = on, () => window.IsContentProtected);
                Option("On every desktop", false, on => window.ShowsOnAllDesktops = on, () => window.ShowsOnAllDesktops);
                Option(Described() == DescribedSystem.Windows ? "In the taskbar and Alt+Tab" : "In the lists of windows", true, on => window.IsListed = on, () => window.IsListed);
                Option("Its title bar buttons", true, on => window.ShowsWindowButtons = on, () => window.ShowsWindowButtons);
                Button(() => kiosk.Value ? "Leave Kiosk Mode" : "Kiosk Mode", horizontalAlignment: Alignment.Start, onClick: () =>
                {
                    var wanted = !window.IsKiosk;
                    window.IsKiosk = wanted;
                    kiosk.Value = window.IsKiosk;
                    Asked("Kiosk mode", kiosk.Value == wanted);
                });
                Note("Kiosk mode covers the screen until the app ends it: this button does, and so does another page.");
                Show(() => refused.Value is not null, () => Note(() => refused.Value ?? ""));
            });
        });
    }

    private static async Task ChooseFile(Window window, Signal<string?> file)
    {
        var picked = await window.OpenFilesAsync(new OpenFileOptions
        {
            Title = "Show a File",
            Message = "The window shows it as the document it is open on. Nothing is read from it.",
            AcceptLabel = "Show",
        });
        if (picked.Count > 0 && picked[0].Path is { } path) file.Value = path;
    }

    /// <summary>Windows of other shapes, each opened once (pressed again, the open one comes forward), and documents, tabs of one window where windows have tabs.</summary>
    private static void OtherShapes(Window window, SystemNames names, bool tabs)
    {
        Example("Windows of other shapes", () =>
        {
            var app = window.Application;
            Window? inspector = null;
            Window? overlay = null;
            Window? badge = null;
            // The documents' windows: the first, and those added as its tabs.
            var documents = new List<Window>();
            void Show(ref Window? kept, Func<Window> make)
            {
                if (kept is { IsOpen: true } open)
                {
                    open.Activate();
                    return;
                }
                if (app is null) return;
                kept = make();
                kept.Open(app);
            }
            OnCleanup(() =>
            {
                // The page's windows are the page's: they go with it.
                inspector?.Close();
                overlay?.Close();
                badge?.Close();
                foreach (var document in documents.ToArray()) document.Close();
            });

            StackPanel(spacing: 12, content: () =>
            {
                Flex(wrap: true, spacing: 8, content: () =>
                {
                    Button("Utility Panel", onClick: () => Show(ref inspector, () => Inspector(window)));
                    Button("Panel over Other Apps", onClick: () => Show(ref overlay, Overlay));
                    Button("Borderless Window", onClick: () => Show(ref badge, Badge));
                    Button(tabs ? "Documents in Tabs" : "Document Windows", onClick: () =>
                    {
                        if (app is null) return;
                        documents.RemoveAll(document => !document.IsOpen);
                        var document = Document(documents.Count + 1);
                        document.Open(app);
                        // A tab of the first, where the platform has tabs; else a window of its own.
                        if (documents.Count > 0) documents[0].AddTab(document);
                        documents.Add(document);
                    });
                });
                Note((Described() == DescribedSystem.Linux
                    // Wayland leaves where windows go, and which is in front, to the compositor.
                    ? "The utility panel belongs to this one, kept above it by the desktop, hiding and closing with it. The " +
                        "panel over other apps doesn't bring the gallery forward as it opens; which window is in front is the " +
                        "desktop's to say. "
                    : "The utility panel floats over the gallery's windows, belongs to this one (moving, hiding and closing with " +
                        "it) and hides while the app isn't in front. The panel over other apps stays in front of whatever app is, on " +
                        "every desktop, without bringing the gallery forward, on the system's HUD material. ") +
                    "The borderless window has no frame at all: it is the shape it draws, and moves by its top. " +
                    (tabs ? "Pressed again, the documents' button adds a tab." : $"Pressed again, the documents' button opens another: {names.System} has no tabs of its own."));
            });
        });
    }

    private static string Capitalized(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];

    private static Window Inspector(Window owner) =>
        Window(InspectorTitle, size: new Size(260, 200), kind: WindowKind.Utility, owner: owner, content: () =>
        {
            var opacity = new Signal<double>(80);
            StackPanel(padding: new Thickness(14), spacing: 10, content: () =>
            {
                Label("Opacity", style: LabelStyle.Secondary);
                Slider(opacity, minimum: 0, maximum: 100, accessibilityLabel: "Opacity");
                Label(() => $"{opacity.Value:F0} %");
            });
        });

    private static void CloseOnEscape(KeyEventArgs e, Window? window)
    {
        if (e.Key != Key.Escape) return;
        window?.Close();
        e.Handled = true;
    }

    private static Window Overlay()
    {
        Window? panel = null;
        panel = Window(OverlayTitle, sizeToContent: SizeToContent.WidthAndHeight, kind: WindowKind.NonActivating, borderless: true,
            backdrop: WindowBackdrop.Hud, theme: Theme.Dark, content: () =>
            {
                StackPanel(padding: new Thickness(16, 12), spacing: 10, movesWindow: true, width: 280, onKeyDown: e => CloseOnEscape(e, panel), content: () =>
                {
                    Label("Now Playing", style: LabelStyle.Secondary);
                    Label("Clair de lune", fontSize: 17, fontWeight: 600);
                    StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
                    {
                        Button("Pause", onClick: () => { });
                        Button("Close", onClick: () => panel?.Close());
                    });
                });
            });
        return panel;
    }

    private static Window Badge()
    {
        Window? note = null;
        note = Window(BadgeTitle, sizeToContent: SizeToContent.WidthAndHeight, borderless: true, transparent: true, content: () =>
        {
            Box(padding: new Thickness(20), onKeyDown: e => CloseOnEscape(e, note), content: () =>
            {
                Card(width: 220, cornerRadius: new CornerRadius(22), padding: new Thickness(18, 14), background: Themed(_ => Color.FromRgb(254, 240, 138)),
                    shadow: Themed(theme => theme.PopupShadow), content: () =>
                    {
                        StackPanel(spacing: 8, content: () =>
                        {
                            Grid(columns: [Fill(), Auto], columnSpacing: 8, movesWindow: true, content: () =>
                            {
                                Label("Sticky note", fontWeight: 650, foreground: Color.FromRgb(66, 52, 6), verticalAlignment: Alignment.Center);
                                Button("Close", style: ButtonStyle.Borderless, column: 1, onClick: () => note?.Close());
                            });
                            Label("Drag me by my top. I have no frame: my corners and shadow are drawn by the app.",
                                wrapping: TextWrapping.Wrap, foreground: Color.FromRgb(66, 52, 6));
                        });
                    });
            });
        });
        return note;
    }

    private static Window Document(int number)
    {
        var window = Window($"{DocumentTitle} {number}", size: new Size(420, 260), content: () =>
        {
            var text = new Signal<string>($"Document {number}: windows of one group show as tabs of one window.");
            TextBox(text, multiline: true, margin: new Thickness(12), accessibilityLabel: "Text");
        });
        window.TabGroup = DocumentGroup;
        window.OpensAsTab = true;
        return window;
    }

    /// <summary>
    /// The app as a whole: the alert sound, whether it is in the Dock (named as the platform names it, and put back where
    /// the platform can't take it out), and what the system told it while the page was shown.
    /// </summary>
    private static void TheApp(Window window, SystemNames names)
    {
        Example("The app", () =>
        {
            var app = window.Application;
            var policy = new Signal<ActivationPolicy>(app?.ActivationPolicy ?? ActivationPolicy.Regular);
            var kept = new Signal<bool>(false);
            var told = new Signal<string>("Nothing yet: switch to another app and back, or lock the screen.");
            var recent = new List<string>();
            void Told(SystemEvent e)
            {
                recent.Insert(0, $"{DateTime.Now:HH:mm:ss} {e}");
                if (recent.Count > 5) recent.RemoveAt(recent.Count - 1);
                told.Value = string.Join("\n", recent);
            }
            if (app is not null)
            {
                app.SystemEventOccurred += Told;
                OnCleanup(() =>
                {
                    app.SystemEventOccurred -= Told;
                    // Back in the Dock as the page goes: an app without its icon there is hard to find again.
                    app.ActivationPolicy = ActivationPolicy.Regular;
                });
            }

            StackPanel(spacing: 12, content: () =>
            {
                Button("Play the Alert Sound", horizontalAlignment: Alignment.Start, onClick: () => app?.Beep());
                Note($"The sound the user chose in {names.Settings}, at its volume: for a key that does nothing here.");
                Label($"In the {names.AppTile}", fontWeight: 600);
                SegmentedControl(policy, s_policies, itemText: p => p == ActivationPolicy.Regular ? $"In the {names.AppTile}" : $"{Capitalized(names.StatusArea)} only",
                    horizontalAlignment: Alignment.Start, accessibilityLabel: "Activation policy",
                    onChanged: p =>
                    {
                        if (app is null) return;
                        app.ActivationPolicy = p;
                        if (app.ActivationPolicy == p) return;
                        // The platform keeps it as it was: the control shows so, once this change is done.
                        kept.Value = true;
                        window.Dispatcher.Post(() => policy.Value = app.ActivationPolicy);
                    });
                Note($"{Capitalized(names.StatusArea)} only takes the gallery out of the {names.AppTile} and the app switcher, as an app " +
                    $"of the {names.StatusArea}'s icons is; its windows stay.");
                Show(() => kept.Value, () => Note($"{names.System} keeps every app with windows in the {names.AppTile}."));
                Label("What the system told the app", fontWeight: 600);
                Label(told, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap, minLines: 2);
            });
        });
    }

    /// <summary>A file the user chooses as the system shows it: its icon, a picture of what is in it, the app that opens it, and the system's preview.</summary>
    private static void AFile(Window window, SystemNames names)
    {
        Example("A file, as the system shows it", () =>
        {
            const float Side = 64;
            var app = window.Application;
            var file = new Signal<string?>(null);
            var shown = Load(() => file.Value, (path, _) => path is null || app is null
                ? Task.FromResult(ShownFile.None)
                : ShownFile.Of(app, path, (int)MathF.Ceiling(Side * window.Scale)), ShownFile.None);

            StackPanel(spacing: 12, content: () =>
            {
                StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
                {
                    Button("Choose a File…", onClick: () => _ = window.Dispatcher.Observe(ChooseFile(window, file)));
                    Button("Preview", visible: app?.CanPreviewFiles ?? false, enabled: Bind(() => file.Value is not null),
                        onClick: () => _ = file.Peek() is { } path && app!.PreviewFiles(path));
                });
                Show(() => file.Value is not null, () => StackPanel(orientation: Orientation.Horizontal, spacing: 16, content: () =>
                {
                    Image(Bind(() => shown.Current.Value.Icon), width: Side, height: Side, accessibilityLabel: "Icon");
                    Image(Bind(() => shown.Current.Value.Thumbnail), width: Side, height: Side, visible: Bind(() => shown.Current.Value.Thumbnail is not null),
                        accessibilityLabel: "Thumbnail");
                    Label(() => file.Value is not { } path ? "" : shown.Current.Value.App is { } opener
                        ? $"{Path.GetFileName(path)} opens with {opener}."
                        : $"Nothing the system tells of opens {Path.GetFileName(path)}.",
                        wrapping: TextWrapping.Wrap, verticalAlignment: Alignment.Center);
                }));
                Note($"The icon and the picture {names.System} itself shows the file by, and the app a double-click on it opens.");
            });
        });
    }

    /// <summary>What the system says of a file: its icon, its thumbnail and the name of its app, each null for none.</summary>
    private sealed record ShownFile(Bitmap? Icon, Bitmap? Thumbnail, string? App)
    {
        public static ShownFile None { get; } = new(null, null, null);

        public static async Task<ShownFile> Of(Application app, string path, int pixels) =>
            new(await app.GetFileIconAsync(path, pixels), await app.GetFileThumbnailAsync(path, pixels), (await app.FindDefaultAppAsync(path))?.Name);
    }

    /// <summary>The computer's condition, which an app does less by, and what the system knows of its user.</summary>
    private static void TheComputer(Window window, Application app, SystemNames names)
    {
        Example($"This {names.Device}", () =>
        {
            var idle = new Signal<string>("");
            void Read() => idle.Value = app.IdleTime is { } time ? $"{(int)time.TotalSeconds} s ago" : "Not told";
            Read();
            OnCleanup(window.Dispatcher.StartTimer(TimeSpan.FromSeconds(1), Read).Dispose);

            StackPanel(spacing: 12, content: () =>
            {
                KeyValueList(content: () =>
                {
                    KeyValue("Last key or pointer", idle);
                    KeyValue("Heat", Bind(() => app.ThermalState switch
                    {
                        ThermalState.Nominal => "Cool",
                        ThermalState.Fair => "Warm",
                        ThermalState.Serious => "Hot",
                        ThermalState.Critical => "Very hot",
                        _ => "Not told",
                    }));
                    KeyValue("Saving power", Bind(() => app.IsLowPowerMode ? "Yes" : "No"));
                    KeyValue("Languages", string.Join(", ", app.PreferredLanguages));
                    KeyValue("Printers", Bind(Printers(app)));
                });
                Note("An app that does less while the user is away, the computer is hot or its power is low reads these, and is told as they change.");
                Button("Open the Gallery Again", horizontalAlignment: Alignment.Start, onClick: () => _ = app.Restart());
                Note("Closes the gallery as Quit does, then opens it anew, as an app does for a setting that needs it.");
            });
        });
    }

    /// <summary>The names of the printers, for the user to choose the one an app prints on without the dialog.</summary>
    private static Func<string> Printers(Application app)
    {
        var printers = Load(static () => 0, async (_, _) => await app.GetPrintersAsync(), []);
        return () => printers.Current.Value is { Count: > 0 } list ? string.Join(", ", list.Select(printer => printer.IsDefault ? $"{printer.Name} (the default)" : printer.Name)) : "None";
    }

    /// <summary>Where the computer is, found only while the user asks (the scripted runs never do), and once they allow it.</summary>
    private static void WhereItIs(Window window, Application app, SystemNames names)
    {
        if (!app.SupportsLocation) return;
        Example($"Where this {names.Device} is", () =>
        {
            var here = UseLocation();
            var problem = new Signal<string?>(null);
            bool IsDenied() => app.Permissions.Status(PermissionKind.Location) == PermissionStatus.Denied;
            StackPanel(spacing: 12, content: () =>
            {
                Button(Bind(() => here.IsRunning.Value ? "Stop Following" : IsDenied() ? $"Open {names.Settings}…" : $"Find This {names.Device}"),
                    horizontalAlignment: Alignment.Start, onClick: () =>
                    {
                        problem.Value = null;
                        if (here.IsRunning.Peek()) here.Stop();
                        else window.Dispatcher.Observe(AllowAsync(app.Permissions, PermissionKind.Location, "the location", () => here.Start(), problem));
                    });
                Note(() => problem.Value ?? here.Error.Value ?? (here.Current.Value is { } place
                    ? string.Create(CultureInfo.CurrentCulture, $"{place.Latitude:0.0000}, {place.Longitude:0.0000}, to {place.Accuracy:N0} meters")
                    : here.IsRunning.Value ? "Looking…" : "Not looked for."));
                Note("The system asks you the first time. The location is followed while you ask, told every fifty meters, and stops as you leave the page.");
            });
        });
    }
}
