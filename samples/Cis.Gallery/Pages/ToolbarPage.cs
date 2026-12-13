using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Toolbars: a row of commands that keeps the keyboard where it was, and puts away what doesn't fit behind “More”.</summary>
public static class ToolbarPage
{
    public static void Build() =>
        Page(GalleryPage.Toolbar, () =>
        {
            Example("Commands", () =>
            {
                var last = new Signal<string>("");
                var bold = new Signal<bool>(false);
                var text = new Signal<string>("Click a command: the keyboard stays in this box.");
                StackPanel(spacing: 10, content: () =>
                {
                    Toolbar(accessibilityLabel: "Formatting", content: () =>
                    {
                        Command("Undo", Icons.ChevronLeft, last);
                        Command("Redo", Icons.ChevronRight, last);
                        Separator(Orientation.Vertical);
                        ToggleButton(bold, text: "Bold", style: ButtonStyle.Borderless);
                        Command("Copy", Icons.Copy, last);
                        Command("Share", Icons.Share, last);
                        Command("Bookmark", Icons.Bookmark, last);
                        Command("Delete", Icons.Trash, last);
                        Separator(Orientation.Vertical);
                        ComboBox(new Signal<string>("Body"), ["Title", "Heading", "Body", "Caption"], accessibilityLabel: "Style");
                    });
                    TextBox(text, accessibilityLabel: "Text to format");
                    Note(() => last.Value.Length == 0 ? "Narrow the window: commands that don't fit go behind “More” at the end." : $"{last.Value} pressed.");
                });
            });
            Keyboard(
                ("Tab", "Stops at each command in turn, and at “More” once some are put away."),
                ("Space or Enter", "Runs the command with the keyboard."),
                ("Pressing with the pointer", "Runs it without taking the keyboard from where it was."));
            ScreenReader("A toolbar reads as a toolbar of its name; each command reads as its control does, a command showing " +
                "only an icon by its name. Commands put away are in “More”'s menu: buttons as items, toggles ticked, menus as submenus.");
        });

    /// <summary>A command showing its icon, named and with a tool tip, that says it was pressed.</summary>
    private static void Command(string name, VectorIcon icon, Signal<string> last) =>
        Button(style: ButtonStyle.Borderless, accessibilityLabel: name, toolTip: name, onClick: () => last.Value = name,
            content: () => Icon(icon, verticalAlignment: Alignment.Center));
}
