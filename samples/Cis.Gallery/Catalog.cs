namespace Cis.Gallery;

/// <summary>
/// A page of the gallery: the group the sidebar lists it under, its title, what it shows, and the controls it shows
/// (by their markup function's name, which finding a control matches too).
/// </summary>
public sealed record PageInfo(GalleryPage Page, string Group, string Title, string Summary, IReadOnlyList<string> Controls);

/// <summary>
/// The gallery's pages, in the order the sidebar lists them under their groups, and how each is built. Every
/// <see cref="GalleryPage"/> has one entry; each page is a component in its own file under Pages/.
/// </summary>
public static class Catalog
{
    /// <summary>The groups, in the sidebar's order.</summary>
    public static IReadOnlyList<string> Groups { get; } = ["Text", "Buttons", "Input", "Dates and times", "Collections", "Layout", "Content", "Feedback", "Overlays", "Drawing"];

    /// <summary>Every page, in the sidebar's order: by group, then as each group lists them.</summary>
    public static IReadOnlyList<PageInfo> Pages { get; } =
    [
        new(GalleryPage.Label, "Text", "Label", "Text in any script, shaped, laid out and drawn by Cis itself.", ["Label", "Text"]),
        new(GalleryPage.Link, "Text", "Link", "Words that take the user somewhere: another part of the app, or a web page.", ["Link"]),
        new(GalleryPage.Icon, "Text", "Icon", "Vector icons drawn in the color of the text around them, sharp at any size.", ["Icon"]),
        new(GalleryPage.Badge, "Text", "Badge", "A few words in a capsule: a status, a count, something new.", ["Badge"]),
        new(GalleryPage.Image, "Text", "Image", "A picture placed in its room, stretched the way the app asks: bitmaps, animations and SVGs.", ["Image", "Bitmap", "SVG", "GIF"]),
        new(GalleryPage.Button, "Buttons", "Button", "Pressed with the pointer, or with Space and Enter once Tab gives it focus.", ["Button"]),
        new(GalleryPage.ToggleButton, "Buttons", "Toggle button", "A button that stays pressed in until pressed again.", ["ToggleButton"]),
        new(GalleryPage.CheckBox, "Buttons", "Check box", "Something ticked on or off, as a box, a circle or a switch.", ["CheckBox", "Switch"]),
        new(GalleryPage.RadioButton, "Buttons", "Radio button", "One of a set chosen, the others cleared.", ["RadioButton"]),
        new(GalleryPage.SegmentedControl, "Buttons", "Segmented control", "A few choices side by side, the chosen one raised.",
            ["SegmentedControl"]),
        new(GalleryPage.TextBox, "Input", "Text box", "Boxes the user types in, with input methods, selection, the clipboard and undo.",
            ["TextBox", "Password"]),
        new(GalleryPage.SearchBox, "Input", "Search box", "A box for finding: a magnifying glass before it, a clear button once it has text.",
            ["SearchBox", "Find"]),
        new(GalleryPage.NumberBox, "Input", "Number box", "A number typed or stepped, kept within its limits and to its places.",
            ["NumberBox", "Stepper"]),
        new(GalleryPage.ComboBox, "Input", "Combo box", "One of a list, chosen from a menu that opens from the box.", ["ComboBox"]),
        new(GalleryPage.Slider, "Input", "Slider",
            "A value dragged, or stepped with the arrow keys, Page Up and Page Down, Home and End once Tab gives it focus.", ["Slider"]),
        new(GalleryPage.SwatchPicker, "Input", "Swatch picker", "One color chosen from a few, each worked out for the theme.",
            ["SwatchPicker", "Color"]),
        new(GalleryPage.ColorPicker, "Input", "Color picker", "Any color, by eye or by its hex code, and the app's color panel.",
            ["ColorPicker", "Color", "ColorPanel", "Hex"]),
        new(GalleryPage.FontPicker, "Input", "Font picker", "A font from the installed ones: its family, a style it has, and a size.",
            ["FontPicker", "Font", "FontPanel", "Typeface"]),
        new(GalleryPage.Calendar, "Dates and times", "Calendar", "A month to choose a day in, with the keyboard as with the pointer.",
            ["Calendar", "Date"]),
        new(GalleryPage.DatePicker, "Dates and times", "Date picker", "A date in a field, chosen from a calendar that opens from it.",
            ["DatePicker", "Date"]),
        new(GalleryPage.TimePicker, "Dates and times", "Time picker", "A time set part by part: hours, minutes, seconds, AM or PM.",
            ["TimePicker", "Time"]),
        new(GalleryPage.ListBox, "Collections", "List box", "Items to choose one or several of, with the keyboard as with the pointer.",
            ["ListBox", "Selection"]),
        new(GalleryPage.Table, "Collections", "Table", "Rows of items under headings that sort them and resize their columns.",
            ["Table", "Column", "Grid view"]),
        new(GalleryPage.TreeView, "Collections", "Tree view", "An outline of items in folders, opened and closed.", ["TreeView", "Outline"]),
        new(GalleryPage.NavigationList, "Collections", "Navigation list", "A sidebar's places under headings, with icons and counts.",
            ["NavigationList", "NavigationItem", "NavigationHeader", "Sidebar"]),
        new(GalleryPage.Changes, "Collections", "Changing list",
            "One list changed item by item, shown twice: each view builds, moves and disposes only what a change touched.",
            ["For", "VirtualList", "ReactiveList"]),
        new(GalleryPage.List, "Collections", "Long list", $"{ListPage.ItemCount:N0} items, of which only the rows in view exist.", ["VirtualList"]),
        new(GalleryPage.Layout, "Layout", "Panels", "Panels that place their children: resize the window to see them share the room.",
            ["Grid", "StackPanel", "Flex", "Spacer", "Box", "ScrollView"]),
        new(GalleryPage.SplitView, "Layout", "Split view", "Two panes and the divider between them, which the user moves.",
            ["SplitView", "Splitter"]),
        new(GalleryPage.Separator, "Layout", "Separator", "A line between groups of things.", ["Separator", "Divider"]),
        new(GalleryPage.Expander, "Layout", "Expander", "A heading that shows or hides what is under it.", ["Expander", "Disclosure"]),
        new(GalleryPage.Tabs, "Layout", "Tabs", "Pages chosen by their tabs, and tabs for documents that close.", ["TabView", "TabBar", "TabItem"]),
        new(GalleryPage.Drawer, "Layout", "Drawer", "A panel along an edge, such as a console under a document, opened and dragged.", ["Drawer"]),
        new(GalleryPage.Toolbar, "Layout", "Toolbar", "A row of commands; what doesn't fit goes behind “More”.", ["Toolbar"]),
        new(GalleryPage.Card, "Content", "Card", "Content on the theme's surface, its border and corners.", ["Card"]),
        new(GalleryPage.Group, "Content", "Group", "A settings page's rows on a card under a heading.", ["Group", "FormRow", "Settings"]),
        new(GalleryPage.KeyValueList, "Content", "Key-value list", "Facts in two columns, the values lined up.", ["KeyValueList", "KeyValue"]),
        new(GalleryPage.PageHeader, "Content", "Page header", "A page's title, what it is for, and its actions.", ["PageHeader"]),
        new(GalleryPage.EmptyState, "Content", "Empty state", "What a page shows with nothing to show.", ["EmptyState"]),
        new(GalleryPage.Media, "Content", "Video", "Video played in the window and shown by the system's media controls, recorded into a file, the camera's preview, and the microphone recorded and played back.",
            ["VideoView", "UseMediaPlayer", "MediaPlayer", "UseCamera", "CameraFeed", "UseAudioRecorder", "AudioRecorder", "UseVideoRecorder", "VideoRecorder", "Video", "Media", "Camera", "Microphone", "Audio",
                "Now playing"]),
        new(GalleryPage.Sound, "Content", "Sound", "A text read aloud, word by word, and sound the app makes itself, on the device the user chooses.",
            ["UseSpeaker", "Speaker", "Speech", "Voice", "Audio", "Tone", "Sound"]),
        new(GalleryPage.WebView, "Content", "Web page", "A web page in the window, by the system's browser engine: what it and the app say to each other.",
            ["WebView", "UseWebPage", "WebPage", "Browser", "HTML", "JavaScript"]),
        new(GalleryPage.Devices, "Content", "Devices", "Gamepads, and devices the app speaks to itself: listed as they are connected, opened, their reports read.",
            ["Devices", "Hid", "OpenAsync", "USB", "Gamepad", "Gamepads", "Rumble"]),
        new(GalleryPage.ProgressBar, "Feedback", "Progress bar", "How far work has gone, or that it goes on.", ["ProgressBar"]),
        new(GalleryPage.ProgressRing, "Feedback", "Progress ring", "How far work has gone around a circle, or a ring turning while it goes on.",
            ["ProgressRing", "Spinner"]),
        new(GalleryPage.InfoBar, "Feedback", "Info bar", "A banner in the page: news, a success, a warning or an error, with actions.",
            ["InfoBar", "Notice"]),
        new(GalleryPage.Toast, "Feedback", "Toast", "Short news at the bottom of the window that goes by itself, with an action to undo.",
            ["Toast", "ShowToast", "Notification"]),
        new(GalleryPage.ToolTip, "Feedback", "Tool tip", "A few words on what a control does, once the mouse rests on it.", ["ToolTip", "Help"]),
        new(GalleryPage.Popover, "Overlays", "Pop-over", "A panel hanging from its button, closed by a press outside or Escape.", ["Popover"]),
        new(GalleryPage.Menu, "Overlays", "Menu", "Commands in a menu: from a menu button, a context menu where the user right-clicks, or the app's menu bar.",
            ["MenuButton", "MenuItem", "MenuSeparator", "ContextMenu", "AppMenuBar"]),
        new(GalleryPage.Dialog, "Overlays", "Dialog", "A question over the dimmed window, answered before going on.", ["Dialog", "Confirm"]),
        new(GalleryPage.AskFirst, "Overlays", "Ask first", "A question in place of the button that asked it, for a step that needs a second thought.",
            ["AskFirst", "Confirm"]),
        new(GalleryPage.Windows, "Overlays", "Windows", "This window as a document's, windows of other shapes (panels, borderless, see-through, tabs), a file as the system shows it, the app as a whole, and the computer.",
            ["Window", "Panel", "Utility", "Borderless", "Transparent", "Backdrop", "Tabs", "Beep", "Opacity", "Kiosk", "File icon", "Thumbnail", "Quick Look", "Default app", "Idle time", "Printers", "Location", "UseLocation", "Restart"]),
        new(GalleryPage.Drawing, "Drawing", "Drawing", "What the app draws itself, with the same drawing the controls use.", ["Paint", "Clock"]),
        new(GalleryPage.Cursor, "Drawing", "Pointer", "What the mouse pointer looks like over an element, and the pointer held while a drag goes on.",
            ["PointerCursor", "Cursor", "LockPointer", "ConfinePointer", "Mouse"]),
        new(GalleryPage.Animation, "Drawing", "Animation", "Values that move to where their target goes, eased or on a spring, and views that fade into each other.",
            ["Animate", "Easing", "Spring", "Transition"]),
        new(GalleryPage.DocumentReader, "Drawing", "Document reader", "A document laid out by Cis, read a page at a time or as one scrolling column.",
            ["FlowDocumentReader", "FlowDocument"]),
    ];

    /// <summary>The entry of <paramref name="page"/>.</summary>
    public static PageInfo Of(GalleryPage page)
    {
        foreach (var info in Pages)
        {
            if (info.Page == page) return info;
        }
        throw new ArgumentOutOfRangeException(nameof(page), page, "Not a page of the gallery.");
    }

    /// <summary>
    /// Whether finding <paramref name="search"/> shows <paramref name="info"/>: every word of it in the page's title,
    /// its group or the names of its controls, ignoring case. Nothing to find shows every page.
    /// </summary>
    public static bool Matches(PageInfo info, string search)
    {
        foreach (var word in search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Contains(info.Title, word) && !Contains(info.Group, word) && !info.Controls.Any(control => Contains(control, word))) return false;
        }
        return true;
    }

    /// <summary>Builds <paramref name="page"/>, which keeps what it shares with the window's other pages in <paramref name="state"/>.</summary>
    public static void Build(GalleryPage page, GalleryState state)
    {
        switch (page)
        {
            case GalleryPage.Label:
                LabelPage.Build();
                break;
            case GalleryPage.Link:
                LinkPage.Build();
                break;
            case GalleryPage.Icon:
                IconPage.Build();
                break;
            case GalleryPage.Badge:
                BadgePage.Build();
                break;
            case GalleryPage.Image:
                ImagePage.Build();
                break;
            case GalleryPage.Button:
                ButtonPage.Build();
                break;
            case GalleryPage.ToggleButton:
                ToggleButtonPage.Build();
                break;
            case GalleryPage.CheckBox:
                CheckBoxPage.Build();
                break;
            case GalleryPage.RadioButton:
                RadioButtonPage.Build();
                break;
            case GalleryPage.SegmentedControl:
                SegmentedControlPage.Build();
                break;
            case GalleryPage.TextBox:
                TextBoxPage.Build(state.Name);
                break;
            case GalleryPage.SearchBox:
                SearchBoxPage.Build();
                break;
            case GalleryPage.NumberBox:
                NumberBoxPage.Build();
                break;
            case GalleryPage.ComboBox:
                ComboBoxPage.Build();
                break;
            case GalleryPage.Slider:
                SliderPage.Build(state.Level);
                break;
            case GalleryPage.SwatchPicker:
                SwatchPickerPage.Build();
                break;
            case GalleryPage.ColorPicker:
                ColorPickerPage.Build();
                break;
            case GalleryPage.FontPicker:
                FontPickerPage.Build();
                break;
            case GalleryPage.Calendar:
                CalendarPage.Build();
                break;
            case GalleryPage.DatePicker:
                DatePickerPage.Build();
                break;
            case GalleryPage.TimePicker:
                TimePickerPage.Build();
                break;
            case GalleryPage.ListBox:
                ListBoxPage.Build();
                break;
            case GalleryPage.Table:
                TablePage.Build();
                break;
            case GalleryPage.TreeView:
                TreeViewPage.Build();
                break;
            case GalleryPage.NavigationList:
                NavigationListPage.Build();
                break;
            case GalleryPage.Changes:
                ChangesPage.Build(state.Tasks);
                break;
            case GalleryPage.List:
                ListPage.Build();
                break;
            case GalleryPage.Layout:
                LayoutPage.Build();
                break;
            case GalleryPage.SplitView:
                SplitViewPage.Build();
                break;
            case GalleryPage.Separator:
                SeparatorPage.Build();
                break;
            case GalleryPage.Expander:
                ExpanderPage.Build();
                break;
            case GalleryPage.Tabs:
                TabsPage.Build();
                break;
            case GalleryPage.Drawer:
                DrawerPage.Build();
                break;
            case GalleryPage.Toolbar:
                ToolbarPage.Build();
                break;
            case GalleryPage.Card:
                CardPage.Build();
                break;
            case GalleryPage.Group:
                GroupPage.Build();
                break;
            case GalleryPage.KeyValueList:
                KeyValueListPage.Build();
                break;
            case GalleryPage.PageHeader:
                PageHeaderPage.Build();
                break;
            case GalleryPage.EmptyState:
                EmptyStatePage.Build();
                break;
            case GalleryPage.Media:
                MediaPage.Build();
                break;
            case GalleryPage.Sound:
                SoundPage.Build();
                break;
            case GalleryPage.WebView:
                WebViewPage.Build();
                break;
            case GalleryPage.Devices:
                DevicesPage.Build();
                break;
            case GalleryPage.ProgressBar:
                ProgressBarPage.Build(state.Busy);
                break;
            case GalleryPage.ProgressRing:
                ProgressRingPage.Build();
                break;
            case GalleryPage.InfoBar:
                InfoBarPage.Build();
                break;
            case GalleryPage.Toast:
                ToastPage.Build();
                break;
            case GalleryPage.ToolTip:
                ToolTipPage.Build();
                break;
            case GalleryPage.Popover:
                PopoverPage.Build();
                break;
            case GalleryPage.Menu:
                MenuPage.Build();
                break;
            case GalleryPage.Dialog:
                DialogPage.Build();
                break;
            case GalleryPage.AskFirst:
                AskFirstPage.Build();
                break;
            case GalleryPage.Windows:
                WindowsPage.Build();
                break;
            case GalleryPage.Cursor:
                PointerPage.Build();
                break;
            case GalleryPage.Drawing:
                DrawingPage.Build(state.Animating);
                break;
            case GalleryPage.Animation:
                AnimationPage.Build();
                break;
            case GalleryPage.DocumentReader:
                DocumentReaderPage.Build();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(page), page, "Not a page of the gallery.");
        }
    }

    private static bool Contains(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
}
