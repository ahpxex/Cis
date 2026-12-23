using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;

[assembly: CisSessions]

namespace Cis.Todo.Tests;

/// <summary>
/// The todo app launched on the headless platform in the repository's test fonts, with every frame checked (damage
/// against a full redraw, the scene before left alone, every accessibility change told, the layout), and a user's way of using it:
/// finding what is on screen by what assistive technology reads it as, clicking it, typing and pressing keys.
/// </summary>
internal sealed class TodoHarness : IDisposable
{
    private readonly bool _checkFrames;

    /// <summary>The day the tests are set on: a Wednesday.</summary>
    public static readonly DateOnly Today = new(2026, 12, 9);

    /// <summary>A store on <see cref="Today"/> at noon, whose clock moves a minute each time it is read (so ticks are ordered).</summary>
    public static TodoStore NewStore()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        return new TodoStore(Today, () => now = now.AddMinutes(1));
    }

    /// <summary>A store holding the app's sample data, on <see cref="Today"/>.</summary>
    public static TodoStore Sample()
    {
        var store = NewStore();
        SampleData.Fill(store);
        return store;
    }

    /// <summary>When the platform's clock starts: <see cref="Today"/> at noon, UTC (its local time zone).</summary>
    public static readonly DateTimeOffset StartTime = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    /// <param name="checkFrames">Whether to check every frame (damage, scene lifetime, accessibility); off for tests
    /// that measure allocations, as checking allocates and reading the accessibility tree makes its nodes.</param>
    /// <param name="followClock">Whether the app moves the day on with the platform's clock.</param>
    /// <param name="alerts">Whether the app leaves reminders with the platform as notifications (<see cref="TodoAlerts"/>).</param>
    /// <param name="grantsNotifications">What the user answers when the app asks to post notifications.</param>
    /// <param name="startTime">When the platform's clock starts: <see cref="StartTime"/> unless given.</param>
    /// <param name="systemShortcuts">The system's own shortcuts, which the app can't hold as global ones.</param>
    /// <param name="spellingWords">The words the platform's spell checker knows; none means the platform checks no spelling.</param>
    /// <param name="crashReporter">The app's crash reporter, started, on a folder of the test's: the reports of earlier runs it shows.</param>
    /// <param name="updates">The app's updates, from a feed of the test's; the platform then has an installer, which records what it is given.</param>
    /// <param name="supportsPrinting">Whether the platform prints (shows its print panel).</param>
    /// <param name="names">What the platform says the system is called: the headless platform's (Windows') unless given.</param>
    /// <param name="contrast">What the user asks of contrast: the standard look unless given.</param>
    /// <param name="menus">How the app's menus show in its window, as on Windows or Linux, which leave the window's buttons to it too; none has them along the top of the screen.</param>
    public TodoHarness(TodoStore? store = null, Size? size = null, TodoStorage? storage = null, bool checkFrames = true,
        ColorScheme colorScheme = ColorScheme.Light, KeyBindingStyle keyBindings = KeyBindingStyle.Pc,
        bool followClock = false, DateTimeOffset? startTime = null, bool alerts = false, bool grantsNotifications = true,
        IReadOnlyList<MenuShortcut>? systemShortcuts = null, bool fileBookmarks = true,
        IReadOnlyList<string>? spellingWords = null, CrashReporter? crashReporter = null, UpdateCenter? updates = null,
        bool supportsPrinting = true, SystemNames? names = null, ContrastPreference contrast = default,
        WindowMenuStyle menus = WindowMenuStyle.None)
    {
        App = new TodoApp(store ?? Sample(), storage, followClock, alerts) { CrashReporter = crashReporter, Updates = updates };
        _checkFrames = checkFrames;
        Ui = AppSession.Launch(App, new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions
            {
                ColorScheme = colorScheme,
                Contrast = contrast,
                KeyBindings = keyBindings,
                StartTime = startTime ?? StartTime,
                GrantsNotificationAccess = grantsNotifications,
                // As its bundle declares (Cis.Todo.csproj).
                UrlSchemes = [TodoLink.Scheme],
                SystemShortcuts = systemShortcuts ?? [],
                HasFileBookmarks = fileBookmarks,
                SpellingWords = spellingWords,
                HasUpdateInstaller = updates is not null,
                UpdateAppPath = "/Applications/Cis Todo.app",
                SupportsPrinting = supportsPrinting,
                SystemNames = names ?? SystemNames.Windows,
                HasMenuBar = menus == WindowMenuStyle.None,
                MenusInWindows = menus,
                HandlerDrawsWindowButtons = menus != WindowMenuStyle.None,
            }),
            Size = size,
            CheckFrames = checkFrames,
        });
    }

    /// <summary>The session the app runs in: its frames, checks, waits, locators and trace.</summary>
    public AppSession Ui { get; }

    public HeadlessPlatform Platform => Ui.Platform;

    /// <summary>The modifier of app shortcuts on the platform under test: Control, or Command with Apple's bindings.</summary>
    public KeyModifiers Shortcut => Platform.KeyBindings.ShortcutModifier();

    public TodoApp App { get; }

    public TodoStore Store => App.Store;

    public HeadlessView View => Ui.View;

    /// <summary>The window's frames, checks and waits.</summary>
    public WindowSession Session => Ui.Session;

    /// <summary>Finds things in the window by what assistive technology reads, and sends it input as a user does.</summary>
    public WindowDriver Driver => Ui.Driver;

    /// <summary>
    /// Produces frames until the window is still, then checks the idle window's accessibility tree and layout; without
    /// checks, produces one frame a refresh interval on.
    /// </summary>
    public void Frames()
    {
        if (_checkFrames) Ui.Frames();
        else Session.Frame();
    }

    /// <summary>Runs <paramref name="input"/> and the frames after it as one step of the session's trace.</summary>
    private T Step<T>(string action, Func<T> input) => Ui.Step(action, () =>
    {
        var result = input();
        Frames();
        return result;
    });

    private void Step(string action, Action input) => Step(action, () =>
    {
        input();
        return 0;
    });

    /// <summary>Produces one frame, a refresh interval on, without checking anything (it runs inside allocation measurements).</summary>
    public void Frame() => Session.Frame();

    /// <summary>Scrolls by <paramref name="dy"/> with the pointer at (<paramref name="x"/>, <paramref name="y"/>), as a wheel does.</summary>
    public void Scroll(float x, float y, float dy) => Driver.Scroll(new Point(x, y), 0, dy);

    /// <summary>Moves the pointer to (<paramref name="x"/>, <paramref name="y"/>) with no button down.</summary>
    public void Move(float x, float y) => Step($"Move the pointer to ({x}, {y})", () => Driver.MoveTo(new Point(x, y)));

    /// <summary>Every node in the window's accessibility tree, parents before their children.</summary>
    public List<IAccessibilityNode> Nodes() => Driver.Nodes();

    /// <summary>The nodes with <paramref name="role"/>, by their labels, in order.</summary>
    public List<string?> Labels(AccessibilityRole role) => Driver.Labels(role);

    /// <summary>The one node read as <paramref name="label"/>, of <paramref name="role"/> if given.</summary>
    public IAccessibilityNode Find(string label, AccessibilityRole? role = null) => Driver.Find(label, role);

    /// <summary>Whether a node is read as <paramref name="label"/>.</summary>
    public bool Has(string label) => Driver.Has(label);

    /// <summary>The titles of the reminders shown, top to bottom (a blank one reads as New Reminder).</summary>
    public List<string?> Rows()
    {
        var reminders = Find("Reminders", AccessibilityRole.ScrollArea);
        return [.. Nodes().Where(node => node.Role == AccessibilityRole.ListItem && Within(node, reminders)).Select(node => node.Label)];
    }

    private static bool Within(IAccessibilityNode node, IAccessibilityNode ancestor)
    {
        for (var each = node.Parent; each is not null; each = each.Parent)
        {
            if (each == ancestor) return true;
        }
        return false;
    }

    /// <summary>The names of the user's lists in the sidebar, in order.</summary>
    public List<string?> Lists()
    {
        var lists = Find("My Lists", AccessibilityRole.List);
        return [.. Nodes().Where(node => node.Role == AccessibilityRole.ListItem && node.Parent == lists).Select(node => node.Label?.Split(", ")[0])];
    }

    /// <summary>The texts in the window but the sidebar's lists, in order: the title of what is shown and its count first.</summary>
    public List<string?> PaneTexts()
    {
        var lists = Find("My Lists", AccessibilityRole.List);
        return [.. Nodes().Where(node => node.Role == AccessibilityRole.Text && !Within(node, lists)).Select(node => node.Label)];
    }

    /// <summary>The user's list <paramref name="name"/> in the sidebar, read with how many are left in it.</summary>
    public IAccessibilityNode ListItem(string name) =>
        Driver.Find(node => node.Role == AccessibilityRole.ListItem && node.Label is { } label && (label == name || label.StartsWith(name + ", ", StringComparison.Ordinal)),
            $"the list \"{name}\" in the sidebar");

    /// <summary>Shows the user's list <paramref name="name"/>, as a click on it in the sidebar does.</summary>
    public void ShowList(string name) => Click(ListItem(name));

    /// <summary>The one node with the keyboard.</summary>
    public IAccessibilityNode Focused() => Driver.Find(node => node.States.HasFlag(AccessibilityStates.Focused), "focused");

    /// <summary>The title box of the reminder titled <paramref name="title"/>.</summary>
    public IAccessibilityNode TitleField(string title) => Driver.Find(node => node.Label == "Title" && node.Value == title, $"the title box holding \"{title}\"");

    /// <summary>Moves to the middle of <paramref name="node"/> and clicks it.</summary>
    public void Click(IAccessibilityNode node) => Step($"Click {WindowDriver.DescribeNode(node)}", () => Driver.Click(node));

    /// <summary>Moves to the middle of the node read as <paramref name="label"/> and clicks it; <paramref name="clicks"/> 2 double-clicks it.</summary>
    public void Click(string label, AccessibilityRole? role = null, int clicks = 1) =>
        Step($"{(clicks == 2 ? "Double-click" : "Click")} {NodeQuery.For(label, role)}", () =>
        {
            if (clicks == 2) Driver.DoubleClick(label, role);
            else Driver.Click(label, role);
        });

    /// <summary>Clicks at (<paramref name="x"/>, <paramref name="y"/>) without moving there first; <paramref name="clicks"/> 2 double-clicks.</summary>
    public void Click(float x, float y, int clicks = 1) => Step($"Click at ({x}, {y}){(clicks == 2 ? " twice" : "")}", () =>
    {
        var point = new Point(x, y);
        if (clicks == 2) Driver.Click(point);
        Driver.Click(point, clickCount: clicks);
    });

    /// <summary>Types <paramref name="text"/> into what has focus, as an input method would commit it.</summary>
    public void Type(string text) => Step($"Type \"{text}\"", () => Driver.Type(text));

    /// <summary>Presses and releases <paramref name="key"/>; returns whether the window used the key down.</summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        Step($"Press {(modifiers == KeyModifiers.None ? "" : $"{modifiers}+")}{key}", () => Driver.Press(key, modifiers));

    /// <summary>Replaces all of the focused text box's text with <paramref name="text"/>: selects it all, then types.</summary>
    public void Retype(string text) => Step($"Retype \"{text}\"", () => Driver.Retype(text));

    public void Dispose() => Ui.Dispose();
}
