using Cis.Reactive;

namespace Cis.Gallery;

/// <summary>The gallery's pages; <see cref="Catalog"/> says how the sidebar groups and orders them, and how each is built.</summary>
public enum GalleryPage
{
    Label,
    Link,
    Icon,
    Badge,
    Image,
    Button,
    ToggleButton,
    CheckBox,
    RadioButton,
    SegmentedControl,
    TextBox,
    SearchBox,
    NumberBox,
    ComboBox,
    Slider,
    SwatchPicker,
    ColorPicker,
    FontPicker,
    Calendar,
    DatePicker,
    TimePicker,
    ListBox,
    Table,
    TreeView,
    NavigationList,
    Changes,
    List,
    Layout,
    SplitView,
    Separator,
    Expander,
    Tabs,
    Drawer,
    Toolbar,
    Card,
    Group,
    KeyValueList,
    PageHeader,
    EmptyState,
    Media,
    Sound,
    WebView,
    Devices,
    ProgressBar,
    ProgressRing,
    InfoBar,
    Toast,
    ToolTip,
    Popover,
    Menu,
    Dialog,
    AskFirst,
    Windows,
    Drawing,
    Cursor,
    Animation,
    DocumentReader,
}

/// <summary>
/// What a gallery window shows and what its pages share: the page, what the sidebar finds, the theme, the name typed
/// on the text box page, the level set on the slider page, whether the progress bar page's busy bar sweeps, whether
/// the drawing animates, and the list the changing list's page changes. The window's controls change it, and so may whoever opened the window (a scripted
/// run switching pages and themes).
/// </summary>
/// <remarks>
/// Everything else a page holds (the clicks counted, the boxes ticked) is the page's own: it is made when the page is
/// shown and goes when another page is.
/// </remarks>
public sealed class GalleryState(GalleryPage page = GalleryPage.Label)
{
    /// <summary>The page shown.</summary>
    public Signal<GalleryPage> Page { get; } = new(page);

    /// <summary>What the sidebar's search field finds: the pages whose title, group or controls hold its words (<see cref="Catalog.Matches"/>).</summary>
    public Signal<string> Search { get; } = new("");

    /// <summary>Whether the window is in the dark theme.</summary>
    public Signal<bool> Dark { get; } = new(false);

    /// <summary>The name typed on the text box page.</summary>
    public Signal<string> Name { get; } = new("");

    /// <summary>The level the slider page's first slider sets and its progress bar follows, from 0 to 100.</summary>
    public Signal<double> Level { get; } = new(40);

    /// <summary>Whether the progress bar page's busy bar sweeps.</summary>
    public Signal<bool> Busy { get; } = new(true);

    /// <summary>Whether the drawing page's shapes move.</summary>
    public Signal<bool> Animating { get; } = new(true);

    /// <summary>The list the changing list's page changes item by item.</summary>
    public ChangingList Tasks { get; } = new();
}
