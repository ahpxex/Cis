using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The taskbar's parts that need no running platform: the app's user model id, the runs a jump list's entries start and
/// the values they carry, what the list shows of the commands, and the badge's icon.
/// </summary>
public sealed class TaskbarTests
{
    [Theory]
    [InlineData("io.github.ahpxex.cis.todo", "io.github.ahpxex.cis.todo")]
    [InlineData("Contoso.App", "Contoso.App")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("has space", null)]
    [InlineData("has\ttab", null)]
    public void An_identifier_is_the_apps_user_model_id_when_it_can_be_one(string? identifier, string? expected) =>
        Assert.Equal(expected, WinPlatform.AppIdOf(identifier));

    [Fact]
    public void A_user_model_id_is_at_most_128_characters()
    {
        Assert.NotNull(WinPlatform.AppIdOf(new string('a', 128)));
        Assert.Null(WinPlatform.AppIdOf(new string('a', 129)));
    }

    [Fact]
    public void A_jump_list_entrys_run_reads_as_the_systems_with_its_value_and_opens_nothing()
    {
        var value = WinPlatform.TileCommandValue(7);
        var commandLine = $"\"C:\\Program Files\\Cis Example\\Cis Example.exe\" {WinJumpList.Arguments(7)}";
        Assert.Equal((WinSystemRun.TileCommandSwitch, value), WinSystemRun.Read(commandLine));
        Assert.True(WinPlatform.OpenedBySystem([WinSystemRun.TileCommandSwitch, value], out var files, out var links));
        Assert.Empty(files);
        Assert.Empty(links);
        // An entry of another run's (a list left by a run that ended) is the system's run as well: the app's arguments are none.
        Assert.True(WinPlatform.OpenedBySystem([WinSystemRun.TileCommandSwitch, "0123456789abcdef-7"], out _, out _));
        Assert.True(WinPlatform.OpenedBySystem([WinSystemRun.TileCommandSwitch], out _, out _));
    }

    [Fact]
    public void A_value_names_a_command_only_of_this_process()
    {
        Assert.Equal(7, WinPlatform.TileCommandId(WinPlatform.TileCommandValue(7)));
        Assert.Equal(int.MaxValue, WinPlatform.TileCommandId(WinPlatform.TileCommandValue(int.MaxValue)));
        var token = WinPlatform.TileCommandToken;
        Assert.Equal(16, token.Length);
        var other = token[0] == '0' ? "1" + token[1..] : "0" + token[1..];
        foreach (var value in (string[])[$"{other}-7", $"{token}7", $"{token}-", $"{token}--7", $"{token}-+7", $"{token}- 7", $"{token}-7 ",
            $"{token}-2147483648", $"{token}-7x", "7", "", token])
        {
            Assert.Null(WinPlatform.TileCommandId(value));
        }
    }

    [Fact]
    public void The_jump_list_shows_the_commands_shown_and_enabled_and_each_submenu_as_a_category()
    {
        var dispatcher = new Dispatcher(() => { });
        var changes = 0;
        var menu = new WinShellMenu(dispatcher, () => changes++);
        Assert.Throws<ArgumentException>(() => menu.Insert(0, NativeMenuItemKind.EditMenu));
        Assert.Equal(0, changes);

        var chosen = new List<string>();
        var add = Command(menu, "Add", chosen);
        _ = menu.Insert(1, NativeMenuItemKind.Separator);
        var hidden = Command(menu, "Hidden", chosen);
        hidden.IsVisible = false;
        _ = menu.Insert(3, NativeMenuItemKind.Separator);
        var disabled = Command(menu, "Disabled", chosen);
        disabled.IsEnabled = false;
        var today = (WinShellMenuItem)menu.Insert(menu.Count, NativeMenuItemKind.Submenu);
        today.Text = "Today";
        var buy = Command((WinShellMenu)today.Submenu!, "Buy milk", chosen);
        var deeper = (WinShellMenuItem)today.Submenu!.Insert(1, NativeMenuItemKind.Submenu);
        var call = Command((WinShellMenu)deeper.Submenu!, "Call Ann", chosen);
        var off = (WinShellMenuItem)menu.Insert(menu.Count, NativeMenuItemKind.Submenu);
        off.Text = "Off";
        var unreachable = Command((WinShellMenu)off.Submenu!, "Unreachable", chosen);
        off.IsEnabled = false;
        var empty = (WinShellMenuItem)menu.Insert(menu.Count, NativeMenuItemKind.Submenu);
        empty.Text = "Empty";
        Assert.True(changes > 10);

        var content = WinAppTile.ContentOf(menu);
        // The separators fall together where the hidden command was, and none ends the tasks.
        Assert.Equal([new JumpListEntry("Add", add.Id)], content.Tasks);
        var category = Assert.Single(content.Categories);
        Assert.Equal("Today", category.Name);
        Assert.Equal([new JumpListEntry("Buy milk", buy.Id), new JumpListEntry("Call Ann", call.Id)], category.Entries);

        // Chosen by id as the jump list shows them: not hidden, disabled, or in a disabled submenu.
        menu.Find(add.Id)?.Choose();
        menu.Find(call.Id)?.Choose();
        Assert.Null(menu.Find(hidden.Id));
        Assert.Null(menu.Find(disabled.Id));
        Assert.Null(menu.Find(unreachable.Id));
        Assert.Null(menu.Find(int.MaxValue));
        Assert.Equal(["Add", "Call Ann"], chosen);

        // A check and a shortcut change nothing the list shows.
        var before = changes;
        add.IsChecked = true;
        add.Shortcut = new MenuShortcut(Key.N, KeyModifiers.Control);
        Assert.Equal(before, changes);
        add.Text = "Add";
        Assert.Equal(before, changes);
        add.Text = "New";
        Assert.Equal(before + 1, changes);
        add.ToolTip = "Opens an empty note";
        Assert.Equal(before + 2, changes);
        Assert.Equal([new JumpListEntry("New", add.Id, "Opens an empty note")], WinAppTile.ContentOf(menu).Tasks);

        menu.RemoveAt(0);
        content = WinAppTile.ContentOf(menu);
        Assert.Empty(content.Tasks);
        Assert.False(content.IsEmpty);
    }

    private static WinShellMenuItem Command(WinShellMenu menu, string text, List<string> chosen)
    {
        var item = (WinShellMenuItem)menu.Insert(menu.Count, NativeMenuItemKind.Command, () => chosen.Add(text));
        item.Text = text;
        return item;
    }

    [Fact]
    public void The_badge_is_a_red_disc_with_its_text_in_white_over_it()
    {
        const int Size = 16;
        var text = new uint[Size * Size];
        var pixels = new uint[Size * Size];
        WinAppTile.Compose(text, pixels, Size);
        var center = pixels[(8 * Size) + 8];
        Assert.Equal(0xFFu, center >> 24);
        Assert.Equal(0xE8u, (center >> 16) & 0xFF);
        Assert.Equal(0x11u, (center >> 8) & 0xFF);
        Assert.Equal(0x23u, center & 0xFF);
        Assert.Equal(0u, pixels[0]);
        // The edge is anti-aliased: partly covered, the disc's red with straight alpha, as the system reads icons.
        var edge = pixels[(3 * Size) + 1];
        var alpha = edge >> 24;
        Assert.InRange(alpha, 1u, 254u);
        Assert.Equal(0xE81123u, edge & 0xFFFFFF);

        // Where the text covers the pixel, it is white.
        text[(8 * Size) + 8] = 0x00FFFFFF;
        WinAppTile.Compose(text, pixels, Size);
        Assert.Equal(0xFFFFFFFFu, pixels[(8 * Size) + 8]);
    }

    [Theory]
    [InlineData("3", 16)]
    [InlineData("12", 24)]
    [InlineData("999+", 32)]
    public void The_badges_icon_is_made_at_the_size_asked(string badge, int size)
    {
        var icon = WinAppTile.DrawBadge(badge, size);
        Assert.NotEqual(0, icon);
        Assert.NotEqual(0, Taskbar.DestroyIcon(icon));
    }
}
