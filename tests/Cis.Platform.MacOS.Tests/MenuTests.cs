namespace Cis.Platform.MacOS.Tests;

/// <summary>What AppKit's menus are given for the app's menus: where they go among the platform's, and their key equivalents.</summary>
public class MenuTests
{
    [Theory]
    [InlineData(Key.N, KeyModifiers.Meta, "n", "Command")]
    [InlineData(Key.N, KeyModifiers.Meta | KeyModifiers.Shift, "N", "Command Shift")]
    [InlineData(Key.Equal, KeyModifiers.Meta | KeyModifiers.Shift, "+", "Command Shift")]
    [InlineData(Key.Digit3, KeyModifiers.Meta | KeyModifiers.Shift, "#", "Command Shift")]
    [InlineData(Key.BracketRight, KeyModifiers.Meta | KeyModifiers.Shift, "}", "Command Shift")]
    [InlineData(Key.Backspace, KeyModifiers.Meta | KeyModifiers.Shift, "\u007F", "Command Shift")]
    [InlineData(Key.Digit1, KeyModifiers.Meta | KeyModifiers.Alt, "1", "Command Option")]
    [InlineData(Key.Comma, KeyModifiers.Meta, ",", "Command")]
    [InlineData(Key.BracketLeft, KeyModifiers.Meta | KeyModifiers.Control, "[", "Command Control")]
    [InlineData(Key.Backspace, KeyModifiers.Meta, "\u007F", "Command")]
    [InlineData(Key.Enter, KeyModifiers.Meta, "\r", "Command")]
    [InlineData(Key.ArrowUp, KeyModifiers.Meta, "\uF700", "Command")]
    [InlineData(Key.F5, KeyModifiers.None, "\uF708", "")]
    public void A_shortcut_is_the_key_equivalent_and_mask_AppKits_menus_write(Key key, KeyModifiers modifiers, string equivalent, string mask)
    {
        var (characters, flags) = MenuKeys.Equivalent(new MenuShortcut(key, modifiers));
        Assert.Equal(equivalent, characters);
        nint expected = 0;
        foreach (var name in mask.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            expected |= name switch
            {
                "Command" => NS.ModifierCommand,
                "Shift" => NS.ModifierShift,
                "Option" => NS.ModifierOption,
                "Control" => NS.ModifierControl,
                _ => throw new ArgumentException(name, nameof(mask)),
            };
        }
        Assert.Equal(expected, flags);
    }

    [Fact]
    public void A_key_a_mac_menu_cant_show_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => MenuKeys.Equivalent(new MenuShortcut(Key.ShiftLeft, KeyModifiers.Meta)));
        Assert.Contains("ShiftLeft", error.Message);
    }

    private static string Arranged(params NativeMenuItemKind[] kinds)
    {
        var entries = kinds.Select((kind, i) => (Kind: kind, Name: kind switch
        {
            NativeMenuItemKind.EditMenu => "Edit",
            NativeMenuItemKind.WindowMenu => "Window",
            _ => $"M{i}",
        })).ToList();
        var order = MacMenuBar.Arrange(entries, e => e.Kind, (Kind: NativeMenuItemKind.EditMenu, Name: "Edit"), (Kind: NativeMenuItemKind.WindowMenu, Name: "Window"));
        return string.Join(" ", order.Select(e => e.Name));
    }

    [Fact]
    public void Edit_goes_after_the_apps_first_menu_and_Window_after_its_last_unless_the_app_places_them()
    {
        const NativeMenuItemKind Menu = NativeMenuItemKind.Submenu;
        Assert.Equal("Edit Window", Arranged());
        Assert.Equal("M0 Edit Window", Arranged(Menu));
        Assert.Equal("M0 Edit M1 M2 Window", Arranged(Menu, Menu, Menu));
        Assert.Equal("Edit M1 M2 Window", Arranged(NativeMenuItemKind.EditMenu, Menu, Menu));
        Assert.Equal("M0 Edit Window M2", Arranged(Menu, NativeMenuItemKind.WindowMenu, Menu));
        Assert.Equal("Window M1 Edit", Arranged(NativeMenuItemKind.WindowMenu, Menu, NativeMenuItemKind.EditMenu));
    }
}
