namespace Cis.Platform.Linux;

/// <summary>
/// The names, paths and numbers of AT-SPI2, the D-Bus protocol assistive technology reads applications through on
/// Linux (at-spi2-core's <c>xml/*.xml</c> and <c>atspi-constants.h</c>).
/// </summary>
internal static class Atspi
{
    // ---- on the session bus ----------------------------------------------------------------------------------

    /// <summary>The accessibility bus's launcher on the session bus, which says where the bus is and whether it is wanted.</summary>
    public const string BusName = "org.a11y.Bus";
    public const string BusPath = "/org/a11y/bus";
    public const string BusInterface = "org.a11y.Bus";
    public const string StatusInterface = "org.a11y.Status";

    /// <summary>The environment variable that gives the accessibility bus's address, before asking the launcher.</summary>
    public const string BusAddressVariable = "AT_SPI_BUS_ADDRESS";

    // ---- on the accessibility bus ----------------------------------------------------------------------------

    /// <summary>The registry: it keeps the applications as children of the desktop and the events listened for.</summary>
    public const string RegistryName = "org.a11y.atspi.Registry";
    public const string RegistryPath = "/org/a11y/atspi/registry";
    public const string RegistryInterface = "org.a11y.atspi.Registry";

    /// <summary>Where an application's root is (and the registry's desktop, at the registry).</summary>
    public const string RootPath = "/org/a11y/atspi/accessible/root";

    /// <summary>Where the application's other objects are: a number under it each.</summary>
    public const string ObjectsPath = "/org/a11y/atspi/accessible";

    /// <summary>The path of no object, in a reference that refers to nothing.</summary>
    public const string NullPath = "/org/a11y/atspi/null";

    public const string CachePath = "/org/a11y/atspi/cache";

    public const string AccessibleInterface = "org.a11y.atspi.Accessible";
    public const string ApplicationInterface = "org.a11y.atspi.Application";
    public const string ComponentInterface = "org.a11y.atspi.Component";
    public const string ActionInterface = "org.a11y.atspi.Action";
    public const string TextInterface = "org.a11y.atspi.Text";
    public const string EditableTextInterface = "org.a11y.atspi.EditableText";
    public const string ValueInterface = "org.a11y.atspi.Value";
    public const string SelectionInterface = "org.a11y.atspi.Selection";
    public const string TableInterface = "org.a11y.atspi.Table";
    public const string TableCellInterface = "org.a11y.atspi.TableCell";
    public const string HypertextInterface = "org.a11y.atspi.Hypertext";
    public const string HyperlinkInterface = "org.a11y.atspi.Hyperlink";
    public const string SocketInterface = "org.a11y.atspi.Socket";
    public const string CacheInterface = "org.a11y.atspi.Cache";

    public const string ObjectEventInterface = "org.a11y.atspi.Event.Object";
    public const string WindowEventInterface = "org.a11y.atspi.Event.Window";

    /// <summary>The signature of every event's body: detail, two numbers, a value, and properties.</summary>
    public const string EventSignature = "siiva{sv}";

    /// <summary>The AT-SPI version the application speaks, as <c>Application.AtspiVersion</c> says.</summary>
    public const string Version = "2.1";

    /// <summary>The error a call about an object that is gone is answered with.</summary>
    public const string DefunctError = "org.freedesktop.DBus.Error.UnknownObject";
}

/// <summary>AT-SPI's roles (<c>AtspiRole</c>), as many as the tree's roles read as.</summary>
internal enum AtspiRole : uint
{
    Invalid = 0,
    CheckBox = 7,
    CheckMenuItem = 8,
    ColumnHeader = 10,
    ComboBox = 11,
    Dialog = 16,
    Frame = 23,
    Image = 27,
    Label = 29,
    List = 31,
    ListItem = 32,
    Menu = 33,
    MenuBar = 34,
    MenuItem = 35,
    PageTab = 37,
    PageTabList = 38,
    Panel = 39,
    PasswordText = 40,
    ProgressBar = 42,
    PushButton = 43,
    RadioButton = 44,
    ScrollPane = 49,
    Separator = 50,
    Slider = 51,
    SpinButton = 52,
    Table = 55,
    TableCell = 56,
    Text = 61,
    ToggleButton = 62,
    ToolBar = 63,
    Tree = 65,
    Window = 69,
    Application = 75,
    Entry = 79,
    Link = 88,
    TableRow = 90,
    TreeItem = 91,
    DocumentText = 94,
    ListBox = 98,
    Grouping = 99,
}

/// <summary>AT-SPI's states (<c>AtspiStateType</c>): bits of the 64 a state set has.</summary>
internal enum AtspiState
{
    Active = 1,
    Busy = 3,
    Checked = 4,
    Collapsed = 5,
    Defunct = 6,
    Editable = 7,
    Enabled = 8,
    Expandable = 9,
    Expanded = 10,
    Focusable = 11,
    Focused = 12,
    HasTooltip = 13,
    Horizontal = 14,
    Iconified = 15,
    Modal = 16,
    MultiLine = 17,
    Multiselectable = 18,
    Pressed = 20,
    Resizable = 21,
    Selectable = 22,
    Selected = 23,
    Sensitive = 24,
    Showing = 25,
    SingleLine = 26,
    Vertical = 29,
    Visible = 30,
    Indeterminate = 32,
    SelectableText = 38,
    Checkable = 41,
    HasPopup = 42,
    ReadOnly = 43,
}

/// <summary>AT-SPI's relations (<c>AtspiRelationType</c>) the tree has.</summary>
internal enum AtspiRelation : uint
{
    MemberOf = 5,
    NodeChildOf = 7,
    NodeParentOf = 8,
}

/// <summary>What coordinates are relative to (<c>AtspiCoordType</c>).</summary>
internal enum AtspiCoordType : uint
{
    Screen = 0,
    Window = 1,
    Parent = 2,
}

/// <summary>Where a component is drawn (<c>AtspiComponentLayer</c>).</summary>
internal enum AtspiLayer : uint
{
    Widget = 3,
    Popup = 5,
    Window = 7,
}

/// <summary>The units <c>Text.GetStringAtOffset</c> reads by (<c>AtspiTextGranularity</c>).</summary>
internal enum AtspiGranularity : uint
{
    Char = 0,
    Word = 1,
    Sentence = 2,
    Line = 3,
    Paragraph = 4,
}

/// <summary>The units the older <c>Text.GetText…Offset</c> methods read by (<c>AtspiTextBoundaryType</c>).</summary>
internal enum AtspiBoundary : uint
{
    Char = 0,
    WordStart = 1,
    WordEnd = 2,
    SentenceStart = 3,
    SentenceEnd = 4,
    LineStart = 5,
    LineEnd = 6,
}

/// <summary>How urgently an announcement is read (<c>AtspiLive</c>).</summary>
internal enum AtspiLive
{
    Polite = 1,
    Assertive = 2,
}
