using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The AT-SPI bridge as assistive technology reads it: on a private bus with the launcher and registry played as
/// at-spi2-core answers, an application of fake windows and nodes, and a client making libatspi's calls and receiving
/// the events.
/// </summary>
public class AtspiBridgeTests
{
    private const string Accessible = Atspi.AccessibleInterface;
    private const string Component = Atspi.ComponentInterface;
    private const string Action = Atspi.ActionInterface;
    private const string Text = Atspi.TextInterface;
    private const string EditableText = Atspi.EditableTextInterface;

    // ---- being served -----------------------------------------------------------------------------------------

    [Fact]
    public async Task The_application_is_served_while_the_desktop_says_assistive_technology_wants_it()
    {
        await using var rig = await AtspiRig.StartAsync(AtspiMode.Auto, enabled: false);
        var desktop = rig.Desktop!;
        // The status was read; nothing asked where the bus is, nothing embedded.
        await desktop.Calls.WaitAsync(call => call.Member == "Status");
        await PingAsync(desktop.Connection, rig.SessionBus.UniqueName!);
        Assert.DoesNotContain(desktop.Calls.Items, call => call.Member is "GetAddress" or "Embed");
        Assert.False(await rig.IsServingAsync());

        desktop.SetStatus(enabled: true, screenReader: false);
        await rig.WaitEmbeddedAsync();
        Assert.True(await rig.IsServingAsync());
        var first = rig.AppName;

        // A screen reader alone wants it too.
        desktop.SetStatus(enabled: false, screenReader: true);
        await PingAsync(desktop.Connection, rig.SessionBus.UniqueName!);
        Assert.True(await rig.IsServingAsync());

        // Neither: the application leaves the desktop and the accessibility bus.
        desktop.SetStatus(enabled: false, screenReader: false);
        await desktop.Calls.WaitAsync(call => call == ("Unembed", first));
        Assert.False(await rig.IsServingAsync());
        await rig.Client.FailAsync(rig.Root, Accessible, "GetRole");

        // And comes back on a new connection when wanted again.
        desktop.SetStatus(enabled: true, screenReader: false);
        await rig.WaitEmbeddedAsync(times: 2);
        Assert.NotEqual(first, rig.AppName);
        Assert.Equal(AtspiRole.Application, await rig.Client.RoleAsync(rig.Root));
        Assert.Empty(rig.Logged.Items);
    }

    [Fact]
    public async Task A_launcher_starting_after_the_application_is_followed()
    {
        await using var rig = await AtspiRig.StartAsync(AtspiMode.Auto, desktop: false);
        Assert.False(await rig.IsServingAsync());
        await rig.StartDesktopAsync(enabled: true);
        await rig.WaitEmbeddedAsync();
        Assert.True(await rig.IsServingAsync());
        // No launcher is the usual way of saying nobody wants the bus: not worth a log line.
        Assert.Empty(rig.Logged.Items);
    }

    [Fact]
    public async Task Off_serves_nothing_and_on_serves_whatever_the_status_says()
    {
        await using (var off = await AtspiRig.StartAsync(AtspiMode.Off))
        {
            await PingAsync(off.Desktop!.Connection, off.SessionBus.UniqueName!);
            Assert.Empty(off.Desktop.Calls.Items);
            Assert.False(await off.IsServingAsync());
        }
        await using var on = await AtspiRig.StartAsync(AtspiMode.On, enabled: false);
        Assert.True(await on.IsServingAsync());
        Assert.DoesNotContain(on.Desktop!.Calls.Items, call => call.Member == "Status");
    }

    [Fact]
    public async Task A_registry_starting_again_has_the_application_embed_again()
    {
        await using var rig = await AtspiRig.StartAsync();
        var name = rig.AppName;
        rig.Desktop!.Dispose();
        await rig.StartDesktopAsync(enabled: true);
        await rig.WaitEmbeddedAsync();
        Assert.Equal(name, rig.AppName);
        Assert.Equal(new AtRef(rig.Desktop.Connection.UniqueName!, Atspi.RootPath), await rig.Client.ParentAsync(rig.Root));
    }

    // ---- reading the tree -------------------------------------------------------------------------------------

    [Fact]
    public async Task The_root_frames_and_nodes_read_as_their_roles_and_nothing_is_read_before_they_are()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var title = tree.Add(new FakeNode(AccessibilityRole.TextField, "Title")
        {
            Text = new FakeText("Draft"),
            States = AccessibilityStates.Focusable,
            Actions = AccessibilityActions.SetValue | AccessibilityActions.Focus,
        });
        tree.Add(new FakeNode(AccessibilityRole.Button, "Save") { States = AccessibilityStates.Focusable, Actions = AccessibilityActions.Press | AccessibilityActions.Focus });
        var list = tree.Add(new FakeNode(AccessibilityRole.List, "Recent") { ItemCount = 3, Bounds = new Rect(10, 70, 200, 100) });
        var item = list.Add(new FakeNode(AccessibilityRole.ListItem) { ItemIndex = 1, States = AccessibilityStates.Selected, Actions = AccessibilityActions.Press });
        item.Add(new FakeNode(AccessibilityRole.Text, "Groceries"));

        // Embedding reads nothing of the windows' trees.
        Assert.Equal(0, tree.Reads);

        var root = rig.Root;
        Assert.Equal(AtspiRole.Application, await client.RoleAsync(root));
        Assert.Equal("Notes", await client.NameAsync(root));
        Assert.Equal(new AtRef(rig.Desktop!.Connection.UniqueName!, Atspi.RootPath), await client.ParentAsync(root));
        Assert.Equal([Accessible, Atspi.ApplicationInterface], await client.InterfacesAsync(root));
        Assert.Equal("Cis", (await client.GetAsync(root, Atspi.ApplicationInterface, "ToolkitName")).AsString());
        Assert.Equal(Atspi.Version, (await client.GetAsync(root, Atspi.ApplicationInterface, "AtspiVersion")).AsString());
        Assert.Equal(AtspiDesktop.ApplicationId, (await client.GetAsync(root, Atspi.ApplicationInterface, "Id")).AsInt32());
        Assert.Equal(1, (await client.GetAsync(root, Accessible, "ChildCount")).AsInt32());

        var frame = await rig.FrameAsync();
        Assert.Equal(AtspiRole.Frame, await client.RoleAsync(frame));
        Assert.Equal("Notes", await client.NameAsync(frame));
        Assert.Equal(root, await client.ParentAsync(frame));
        Assert.Equal(0, (await client.CallAsync(frame, Accessible, "GetIndexInParent")).AsInt32());
        Assert.Superset(Set(AtspiState.Active, AtspiState.Enabled, AtspiState.Sensitive, AtspiState.Visible, AtspiState.Showing, AtspiState.Resizable),
            await client.StatesAsync(frame));
        Assert.Equal([Accessible, Component], await client.InterfacesAsync(frame));
        Assert.Equal((0, 0, 400, 300), Rect4(await client.CallAsync(frame, Component, "GetExtents", "u", call => call.WriteUInt32(0))));
        Assert.Equal((uint)AtspiLayer.Window, (await client.CallAsync(frame, Component, "GetLayer")).AsUInt32());
        Assert.Equal(0, tree.Reads);

        var children = await client.ChildrenAsync(frame);
        Assert.NotEqual(0, tree.Reads);
        Assert.Equal(3, children.Length);
        Assert.Equal(children, await client.ChildrenAsync(frame));

        var entry = children[0];
        Assert.Equal(AtspiRole.Entry, await client.RoleAsync(entry));
        Assert.Equal("Title", await client.NameAsync(entry));
        Assert.Equal(frame, await client.ParentAsync(entry));
        Assert.Superset(Set(AtspiState.Editable, AtspiState.SingleLine, AtspiState.SelectableText, AtspiState.Focusable, AtspiState.Enabled, AtspiState.Showing),
            await client.StatesAsync(entry));
        Assert.Equal([Accessible, Component, Text, EditableText], await client.InterfacesAsync(entry));

        var save = children[1];
        Assert.Equal(save, await client.ChildAtIndexAsync(frame, 1));
        Assert.Equal(1, (await client.CallAsync(save, Accessible, "GetIndexInParent")).AsInt32());
        Assert.Equal(AtspiRole.PushButton, await client.RoleAsync(save));
        Assert.Equal("push button", (await client.CallAsync(save, Accessible, "GetRoleName")).AsString());
        Assert.Equal([Accessible, Component, Action], await client.InterfacesAsync(save));
        Assert.Equal(root, AtRef.Read(await client.CallAsync(save, Accessible, "GetApplication")));
        Assert.Equal("Cis", Attributes(await client.CallAsync(save, Accessible, "GetAttributes"))["toolkit"]);

        // A list's item is named by what it holds, and says where it is in the list.
        var recent = children[2];
        Assert.Equal(AtspiRole.ListBox, await client.RoleAsync(recent));
        Assert.Contains(Atspi.SelectionInterface, await client.InterfacesAsync(recent));
        var row = (await client.ChildrenAsync(recent))[0];
        Assert.Equal("Groceries", await client.NameAsync(row));
        Assert.Superset(Set(AtspiState.Selectable, AtspiState.Selected), await client.StatesAsync(row));
        var attributes = Attributes(await client.CallAsync(row, Accessible, "GetAttributes"));
        Assert.Equal("2", attributes["posinset"]);
        Assert.Equal("3", attributes["setsize"]);
        // So does the list itself, of which only one item is made.
        Assert.Equal("3", Attributes(await client.CallAsync(recent, Accessible, "GetAttributes"))["setsize"]);
        Assert.Equal(1, (await client.GetAsync(recent, Atspi.SelectionInterface, "NSelectedChildren")).AsInt32());
        Assert.Equal(row, AtRef.Read(await client.CallAsync(recent, Atspi.SelectionInterface, "GetSelectedChild", "i", call => call.WriteInt32(0))));
        Assert.True(AtRef.Read(await client.CallAsync(recent, Atspi.SelectionInterface, "GetSelectedChild", "i", call => call.WriteInt32(1))).IsNull);
        // Choosing the item it holds already chooses nothing new.
        Assert.True((await client.CallAsync(recent, Atspi.SelectionInterface, "SelectChild", "i", call => call.WriteInt32(0))).AsBoolean());
        Assert.Empty(item.Performed);

        // The cache libatspi reads first is empty: objects are read as they are met.
        var cache = await client.CallAsync(new AtRef(rig.AppName, Atspi.CachePath), Atspi.CacheInterface, "GetItems");
        Assert.Equal(0, cache.Count);
        _ = title;
    }

    [Fact]
    public async Task Objects_that_are_gone_and_numbers_out_of_range_are_refused()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var save = tree.Add(new FakeNode(AccessibilityRole.Button, "Save") { Actions = AccessibilityActions.Press });
        var field = tree.Add(new FakeNode(AccessibilityRole.TextField, "Title") { Text = new FakeText("Draft") });
        var frame = await rig.FrameAsync();
        var children = await client.ChildrenAsync(frame);

        // Indices out of range: nothing (the null reference), or nothing done.
        Assert.True((await client.ChildAtIndexAsync(frame, 9)).IsNull);
        Assert.True((await client.ChildAtIndexAsync(frame, -1)).IsNull);
        Assert.False((await client.CallAsync(children[0], Action, "DoAction", "i", call => call.WriteInt32(7))).AsBoolean());
        Assert.Equal("", (await client.CallAsync(children[0], Action, "GetName", "i", call => call.WriteInt32(-1))).AsString());
        Assert.Empty(save.Performed);

        // Offsets out of the text are kept within it.
        Assert.Equal("Draft", (await client.CallAsync(children[1], Text, "GetText", "ii", call =>
        {
            call.WriteInt32(-5);
            call.WriteInt32(1000);
        })).AsString());
        Assert.Equal(0, (await client.CallAsync(children[1], Text, "GetCharacterAtOffset", "i", call => call.WriteInt32(500))).AsInt32());

        // Numbers that name nothing are invalid arguments.
        await ExpectErrorAsync(DBusErrors.InvalidArgs, client.FailAsync(frame, Component, "GetExtents", "u", call => call.WriteUInt32(3)));
        await ExpectErrorAsync(DBusErrors.InvalidArgs, client.FailAsync(rig.Root, Atspi.ApplicationInterface, "GetLocale", "u", call => call.WriteUInt32(9)));
        await ExpectErrorAsync(DBusErrors.InvalidArgs, client.FailAsync(children[1], Text, "GetStringAtOffset", "iu", call =>
        {
            call.WriteInt32(0);
            call.WriteUInt32(7);
        }));
        await ExpectErrorAsync(DBusErrors.InvalidArgs, client.FailAsync(children[1], Text, "GetTextAtOffset", "iu", call =>
        {
            call.WriteInt32(0);
            call.WriteUInt32(9);
        }));
        // As are arguments of the wrong types.
        await ExpectErrorAsync(DBusErrors.InvalidArgs, client.FailAsync(frame, Accessible, "GetChildAtIndex", "s", call => call.WriteString("first")));

        // Paths that name no object, and the objects of nodes that died.
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(new AtRef(rig.AppName, Atspi.ObjectsPath + "/4242"), Accessible, "GetRole"));
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(new AtRef(rig.AppName, Atspi.ObjectsPath + "/x1"), Accessible, "GetRole"));
        await rig.OnUi(() =>
        {
            save.IsAlive = false;
            tree.Top.Remove(save);
            rig.Bridge.Notify(rig.Window, save, AccessibilityChanges.Removed);
            rig.Bridge.Notify(rig.Window, null, AccessibilityChanges.Children);
        });
        await rig.SyncAsync();
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(children[0], Accessible, "GetRole"));
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(children[0], DBusConnection.PropertiesInterface, "Get", "ss", call =>
        {
            call.WriteString(Accessible);
            call.WriteString("Name");
        }));
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(children[0], Action, "DoAction", "i", call => call.WriteInt32(0)));
        Assert.Equal([children[1]], await client.ChildrenAsync(frame));

        // A node that dies without a notice yet answers as gone all the same.
        await rig.OnUi(() => field.IsAlive = false);
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(children[1], Text, "GetText", "ii", call =>
        {
            call.WriteInt32(0);
            call.WriteInt32(-1);
        }));

        // Once the application failed, nothing of it is read.
        await rig.OnUi(() => rig.App.IsRunning = false);
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(frame, Accessible, "GetRole"));
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(rig.Root, Accessible, "GetChildren"));
    }

    [Fact]
    public async Task A_handler_that_throws_is_answered_as_a_failure_without_its_message_and_fails_the_application()
    {
        await using var rig = await AtspiRig.StartAsync();
        rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.Button, "Save")
        {
            Actions = AccessibilityActions.Press,
            OnPerform = _ => throw new InvalidOperationException("Something private: /home/someone/secret.txt"),
        });
        var save = (await rig.Client.ChildrenAsync(await rig.FrameAsync()))[0];
        var error = await rig.Client.FailAsync(save, Action, "DoAction", "i", call => call.WriteInt32(0));
        Assert.Equal(DBusErrors.Failed, error.ErrorName);
        Assert.Equal("The method failed.", error.ErrorMessage);
        Assert.IsType<InvalidOperationException>(await rig.Ui.Failures.WaitAsync(_ => true));
        // Calls go on being answered.
        Assert.Equal(AtspiRole.PushButton, await rig.Client.RoleAsync(save));
    }

    // ---- text -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Text_is_read_by_characters_not_UTF16_units()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        // 26 UTF-16 units, 25 characters: the emoji is two units at 6 and 7, one character at 6.
        var text = new FakeText("héllo 😀 world\nsecond line") { Selection = new TextRange(9, 9) };
        rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.TextField, "Note") { Text = text, Actions = AccessibilityActions.SetValue });
        rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.Text, "Groceries"));
        var children = await client.ChildrenAsync(await rig.FrameAsync());
        var note = children[0];

        Assert.Equal(25, (await client.GetAsync(note, Text, "CharacterCount")).AsInt32());
        Assert.Equal(8, (await client.GetAsync(note, Text, "CaretOffset")).AsInt32());
        Assert.Equal(text.Content, (await client.CallAsync(note, Text, "GetText", "ii", Args(0, -1))).AsString());
        Assert.Equal("😀", (await client.CallAsync(note, Text, "GetText", "ii", Args(6, 7))).AsString());
        Assert.Equal(0x1F600, (await client.CallAsync(note, Text, "GetCharacterAtOffset", "i", Args(6))).AsInt32());
        Assert.Equal(' ', (await client.CallAsync(note, Text, "GetCharacterAtOffset", "i", Args(7))).AsInt32());

        Assert.Equal(("😀", 6, 7), Unit(await client.CallAsync(note, Text, "GetStringAtOffset", "iu", Args(6, (uint)AtspiGranularity.Char))));
        Assert.Equal(("héllo ", 0, 6), Unit(await client.CallAsync(note, Text, "GetStringAtOffset", "iu", Args(2, (uint)AtspiGranularity.Word))));
        Assert.Equal(("world", 8, 13), Unit(await client.CallAsync(note, Text, "GetStringAtOffset", "iu", Args(9, (uint)AtspiGranularity.Word))));
        Assert.Equal(("héllo 😀 world\n", 0, 14), Unit(await client.CallAsync(note, Text, "GetStringAtOffset", "iu", Args(3, (uint)AtspiGranularity.Line))));
        Assert.Equal(("second line", 14, 25), Unit(await client.CallAsync(note, Text, "GetStringAtOffset", "iu", Args(20, (uint)AtspiGranularity.Line))));
        // ATK's boundaries: the word after the emoji, from its start; the word before, from its start.
        Assert.Equal(("world", 8, 13), Unit(await client.CallAsync(note, Text, "GetTextAfterOffset", "iu", Args(6, (uint)AtspiBoundary.WordStart))));
        Assert.Equal(("héllo ", 0, 6), Unit(await client.CallAsync(note, Text, "GetTextBeforeOffset", "iu", Args(6, (uint)AtspiBoundary.WordStart))));

        // Where characters are, in the window: 'w' is the tenth unit on the first line.
        Assert.Equal((90, 0, 10, 20), Rect4(await client.CallAsync(note, Text, "GetCharacterExtents", "iu", Args(8, (uint)AtspiCoordType.Window))));
        Assert.Equal((0, 0, 0, 0), Rect4(await client.CallAsync(note, Text, "GetCharacterExtents", "iu", Args(99, (uint)AtspiCoordType.Window))));
        Assert.Equal(23, (await client.CallAsync(note, Text, "GetOffsetAtPoint", "iiu", Args(95, 25, (uint)AtspiCoordType.Window))).AsInt32());

        // The caret and selection are set in characters.
        Assert.True((await client.CallAsync(note, Text, "SetCaretOffset", "i", Args(7))).AsBoolean());
        Assert.Equal(new TextRange(8, 8), await rig.OnUi(() => text.Selection));
        Assert.Equal(0, (await client.CallAsync(note, Text, "GetNSelections")).AsInt32());
        Assert.True((await client.CallAsync(note, Text, "SetSelection", "iii", Args(0, 8, 13))).AsBoolean());
        Assert.Equal(new TextRange(9, 14), await rig.OnUi(() => text.Selection));
        Assert.Equal(1, (await client.CallAsync(note, Text, "GetNSelections")).AsInt32());
        var selection = await client.CallAsync(note, Text, "GetSelection", "i", Args(0));
        Assert.Equal((8, 13), (selection[0].AsInt32(), selection[1].AsInt32()));
        Assert.False((await client.CallAsync(note, Text, "SetSelection", "iii", Args(1, 0, 1))).AsBoolean());

        // A label's words are read as its text, which can't be edited or selected.
        var label = children[1];
        Assert.Equal(AtspiRole.Label, await client.RoleAsync(label));
        Assert.Equal([Accessible, Component, Text], await client.InterfacesAsync(label));
        Assert.Equal("Groceries", (await client.CallAsync(label, Text, "GetText", "ii", Args(0, -1))).AsString());
        Assert.False((await client.CallAsync(label, Text, "SetCaretOffset", "i", Args(3))).AsBoolean());
    }

    [Fact]
    public async Task Edits_set_the_whole_new_text_and_a_password_is_only_replaced()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var clipboard = new Cis.Platform.Headless.HeadlessClipboard();
        rig.App.Clipboard = clipboard;
        var text = new FakeText("Draft");
        var field = rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.TextField, "Title") { Text = text, Actions = AccessibilityActions.SetValue });
        var secret = new FakeText("");
        var password = rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.TextField, "Password")
        {
            Text = secret,
            States = AccessibilityStates.Protected,
            Actions = AccessibilityActions.SetValue,
        });
        var children = await client.ChildrenAsync(await rig.FrameAsync());
        var title = children[0];

        async Task<bool> Edit(string member, string signature, Action<DBusMessageWriter> write)
        {
            var done = (await client.CallAsync(title, EditableText, member, signature, write)).AsBoolean();
            await rig.NotifyAsync(field, AccessibilityChanges.Value);
            return done;
        }

        Assert.True(await Edit("InsertText", "isi", call =>
        {
            call.WriteInt32(5);
            call.WriteString(" two");
            call.WriteInt32(-1);
        }));
        Assert.Equal("Draft two", text.Content);
        // A length takes that many characters of what is inserted.
        Assert.True(await Edit("InsertText", "isi", call =>
        {
            call.WriteInt32(0);
            call.WriteString("😀ab");
            call.WriteInt32(2);
        }));
        Assert.Equal("😀aDraft two", text.Content);
        Assert.True(await Edit("DeleteText", "ii", Args(0, 2)));
        Assert.Equal("Draft two", text.Content);
        Assert.True(await Edit("SetTextContents", "s", call => call.WriteString("Final")));
        Assert.Equal("Final", text.Content);
        await client.CallAsync(title, EditableText, "CopyText", "ii", Args(0, 3));
        Assert.Equal("Fin", clipboard.Text);
        Assert.True(await Edit("CutText", "ii", Args(0, 1)));
        Assert.Equal("inal", text.Content);
        Assert.Equal("F", clipboard.Text);
        Assert.True(await Edit("PasteText", "i", Args(4)));
        Assert.Equal("inalF", text.Content);
        Assert.Equal(["Draft two", "😀aDraft two", "Draft two", "Final", "inal", "inalF"], field.Set);

        // A password reads as one, and only setting all of it (or pasting into it empty) works.
        var hidden = children[1];
        Assert.Equal(AtspiRole.PasswordText, await client.RoleAsync(hidden));
        Assert.True((await client.CallAsync(hidden, EditableText, "PasteText", "i", Args(0))).AsBoolean());
        Assert.Equal("F", secret.Content);
        await rig.NotifyAsync(password, AccessibilityChanges.Value);
        Assert.False((await client.CallAsync(hidden, EditableText, "PasteText", "i", Args(1))).AsBoolean());
        Assert.False((await client.CallAsync(hidden, EditableText, "InsertText", "isi", call =>
        {
            call.WriteInt32(0);
            call.WriteString("x");
            call.WriteInt32(-1);
        })).AsBoolean());
        clipboard.Text = "kept";
        await client.CallAsync(hidden, EditableText, "CopyText", "ii", Args(0, 1));
        Assert.Equal("kept", clipboard.Text);
        Assert.True((await client.CallAsync(hidden, EditableText, "SetTextContents", "s", call => call.WriteString("hunter2"))).AsBoolean());
        Assert.Equal(["F", "hunter2"], password.Set);
    }

    // ---- actions, values, tables ------------------------------------------------------------------------------

    [Fact]
    public async Task Actions_are_listed_by_name_and_done_and_values_are_numbers()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var saveNode = tree.Add(new FakeNode(AccessibilityRole.Button, "Save") { Actions = AccessibilityActions.Press | AccessibilityActions.Focus });
        var offNode = tree.Add(new FakeNode(AccessibilityRole.Button, "Off") { Actions = AccessibilityActions.Press, States = AccessibilityStates.Disabled });
        tree.Add(new FakeNode(AccessibilityRole.CheckBox, "Wi-Fi") { Actions = AccessibilityActions.Press, States = AccessibilityStates.Checked });
        var volumeNode = tree.Add(new FakeNode(AccessibilityRole.Slider, "Volume")
        {
            Range = new AccessibilityRange(30, 0, 100) { SmallChange = 5 },
            Actions = AccessibilityActions.SetValue | AccessibilityActions.Increment | AccessibilityActions.Decrement,
        });
        var children = await client.ChildrenAsync(await rig.FrameAsync());
        var (save, off, wifi, volume) = (children[0], children[1], children[2], children[3]);

        var actions = await client.CallAsync(save, Action, "GetActions");
        Assert.Equal(1, actions.Count);
        Assert.Equal(("click", "Presses it", ""), (actions[0][0].AsString(), actions[0][1].AsString(), actions[0][2].AsString()));
        Assert.Equal(1, (await client.GetAsync(save, Action, "NActions")).AsInt32());
        Assert.Equal("Click", (await client.CallAsync(save, Action, "GetLocalizedName", "i", Args(0))).AsString());
        Assert.True((await client.CallAsync(save, Action, "DoAction", "i", Args(0))).AsBoolean());
        Assert.True((await client.CallAsync(save, Component, "GrabFocus")).AsBoolean());
        Assert.Equal([AccessibilityActions.Press, AccessibilityActions.Focus], saveNode.Performed);

        // What is disabled does nothing.
        Assert.False((await client.CallAsync(off, Action, "DoAction", "i", Args(0))).AsBoolean());
        Assert.Empty(offNode.Performed);
        Assert.DoesNotContain(AtspiState.Enabled, await client.StatesAsync(off));

        Assert.Equal("toggle", (await client.CallAsync(wifi, Action, "GetName", "i", Args(0))).AsString());
        Assert.Superset(Set(AtspiState.Checkable, AtspiState.Checked), await client.StatesAsync(wifi));

        // A slider's number, its bounds and step; set as a number, told as one.
        Assert.Contains(Atspi.ValueInterface, await client.InterfacesAsync(volume));
        Assert.Equal(0, (await client.GetAsync(volume, Atspi.ValueInterface, "MinimumValue")).AsDouble());
        Assert.Equal(100, (await client.GetAsync(volume, Atspi.ValueInterface, "MaximumValue")).AsDouble());
        Assert.Equal(5, (await client.GetAsync(volume, Atspi.ValueInterface, "MinimumIncrement")).AsDouble());
        Assert.Equal(30, (await client.GetAsync(volume, Atspi.ValueInterface, "CurrentValue")).AsDouble());
        Assert.Equal(["increment", "decrement"], await NamesAsync(client, volume));
        await rig.ListenAsync("object:property-change:accessible-value");
        await client.SetAsync(volume, Atspi.ValueInterface, "CurrentValue", DBusValue.Double(45));
        Assert.Equal([45.0], volumeNode.Set);
        await rig.NotifyAsync(volumeNode, AccessibilityChanges.Value);
        var told = await client.Events.WaitAsync(e => e.Is(volume, "PropertyChange", "accessible-value"));
        Assert.Equal(45, told.Value.AsDouble());
        await ExpectErrorAsync(DBusErrors.InvalidArgs, Assert.ThrowsAsync<DBusException>(() => client.SetAsync(volume, Atspi.ValueInterface, "CurrentValue", DBusValue.Double(double.NaN))));
    }

    [Fact]
    public async Task A_combo_box_says_its_choice_in_words_and_a_menu_button_reads_as_a_button_with_a_popup()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        tree.Add(new FakeNode(AccessibilityRole.PopUpButton, "Country") { Value = "Norway", Actions = AccessibilityActions.Press });
        tree.Add(new FakeNode(AccessibilityRole.PopUpButton, "City") { Actions = AccessibilityActions.Press });
        tree.Add(new FakeNode(AccessibilityRole.Slider, "Speed") { Value = "2×", Range = new AccessibilityRange(2, 1, 4) });
        var editNode = tree.Add(new FakeNode(AccessibilityRole.MenuButton, "Edit") { Actions = AccessibilityActions.Press });
        var children = await client.ChildrenAsync(await rig.FrameAsync());
        var (country, city, speed, edit) = (children[0], children[1], children[2], children[3]);

        Assert.Equal("Norway", Attributes(await client.CallAsync(country, Accessible, "GetAttributes"))["valuetext"]);
        Assert.DoesNotContain("valuetext", Attributes(await client.CallAsync(city, Accessible, "GetAttributes")));
        Assert.Equal("2×", Attributes(await client.CallAsync(speed, Accessible, "GetAttributes"))["valuetext"]);
        Assert.Equal(AtspiRole.ComboBox, (AtspiRole)(await client.CallAsync(country, Accessible, "GetRole")).AsUInt32());

        Assert.Equal(AtspiRole.PushButton, (AtspiRole)(await client.CallAsync(edit, Accessible, "GetRole")).AsUInt32());
        var states = await client.StatesAsync(edit);
        Assert.Superset(Set(AtspiState.HasPopup, AtspiState.Expandable), states);
        Assert.DoesNotContain(AtspiState.Expanded, states);
        await rig.ListenAsync("object:state-changed:expanded");
        editNode.States |= AccessibilityStates.Expanded;
        await rig.NotifyAsync(editNode, AccessibilityChanges.States);
        await client.Events.WaitAsync(e => e.Is(edit, "StateChanged", "expanded") && e.Detail1 == 1);
    }

    [Fact]
    public async Task The_first_choice_of_an_item_not_read_yet_is_told_in_a_container_that_was()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var listNode = rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.List, "Files"));
        var first = listNode.Add(new FakeNode(AccessibilityRole.ListItem, "First") { Actions = AccessibilityActions.Press });
        var second = listNode.Add(new FakeNode(AccessibilityRole.ListItem, "Second") { Actions = AccessibilityActions.Press });
        var unreadNode = rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.Group, "Unread"));
        var elsewhere = unreadNode.Add(new FakeNode(AccessibilityRole.List)).Add(new FakeNode(AccessibilityRole.ListItem, "Elsewhere"));
        var list = (await client.ChildrenAsync(await rig.FrameAsync()))[0];
        await rig.ListenAsync("object:state-changed:selected", "object:selection-changed", "object:state-changed:focusable");

        // What changes of an item nobody read is no news unless it is chosen, nor is a choice in a list nobody read.
        first.States = AccessibilityStates.Focusable;
        await rig.NotifyAsync(first, AccessibilityChanges.States);
        elsewhere.States = AccessibilityStates.Selected;
        await rig.NotifyAsync(elsewhere, AccessibilityChanges.States);
        await rig.SyncAsync();
        Assert.Empty(client.Events.Items);

        second.States = AccessibilityStates.Selected;
        await rig.NotifyAsync(second, AccessibilityChanges.States);
        await rig.SyncAsync();
        var items = await client.ChildrenAsync(list);
        Assert.Equal([("StateChanged", "selected", 1, items[1].Path), ("SelectionChanged", "", 0, list.Path)], Told(client));

        // Met now, it is told of as any item: once each way.
        client.Events.Clear();
        second.States = AccessibilityStates.None;
        await rig.NotifyAsync(second, AccessibilityChanges.States);
        await rig.SyncAsync();
        Assert.Contains(("StateChanged", "selected", 0, items[1].Path), Told(client));
        Assert.Single(client.Events.Items, e => e.Is(items[1], "StateChanged", "selected"));
    }

    [Fact]
    public async Task Tables_read_by_rows_columns_and_headers_and_radio_buttons_by_group()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var table = tree.Add(new FakeNode(AccessibilityRole.Table, "Files") { ItemCount = 2, ColumnCount = 2 });
        table.Add(new FakeNode(AccessibilityRole.ColumnHeader, "Name") { ColumnIndex = 0, SortDirection = AccessibilitySortDirection.Ascending });
        table.Add(new FakeNode(AccessibilityRole.ColumnHeader, "Size") { ColumnIndex = 1 });
        for (var i = 0; i < 2; i++)
        {
            var row = table.Add(new FakeNode(AccessibilityRole.TableRow) { ItemIndex = i, States = i == 0 ? AccessibilityStates.Selected : 0 });
            row.Add(new FakeNode(AccessibilityRole.Cell, i == 0 ? "a.txt" : "b.txt") { ColumnIndex = 0 });
            row.Add(new FakeNode(AccessibilityRole.Cell, i == 0 ? "1 KB" : "2 KB") { ColumnIndex = 1 });
        }
        var group = tree.Add(new FakeNode(AccessibilityRole.RadioGroup, "Size"));
        group.Add(new FakeNode(AccessibilityRole.RadioButton, "Small") { States = AccessibilityStates.Checked });
        group.Add(new FakeNode(AccessibilityRole.RadioButton, "Large"));
        var top = await client.ChildrenAsync(await rig.FrameAsync());
        var files = top[0];

        Assert.Contains(Atspi.TableInterface, await client.InterfacesAsync(files));
        Assert.Equal(2, (await client.GetAsync(files, Atspi.TableInterface, "NRows")).AsInt32());
        Assert.Equal(2, (await client.GetAsync(files, Atspi.TableInterface, "NColumns")).AsInt32());
        var cell = AtRef.Read(await client.CallAsync(files, Atspi.TableInterface, "GetAccessibleAt", "ii", Args(1, 1)));
        Assert.Equal("2 KB", await client.NameAsync(cell));
        Assert.Equal(AtspiRole.TableCell, await client.RoleAsync(cell));
        Assert.True(AtRef.Read(await client.CallAsync(files, Atspi.TableInterface, "GetAccessibleAt", "ii", Args(5, 0))).IsNull);
        Assert.Equal(3, (await client.CallAsync(files, Atspi.TableInterface, "GetIndexAt", "ii", Args(1, 1))).AsInt32());
        Assert.Equal(1, (await client.CallAsync(files, Atspi.TableInterface, "GetRowAtIndex", "i", Args(3))).AsInt32());
        Assert.Equal(1, (await client.CallAsync(files, Atspi.TableInterface, "GetColumnAtIndex", "i", Args(3))).AsInt32());
        Assert.Equal(-1, (await client.CallAsync(files, Atspi.TableInterface, "GetRowAtIndex", "i", Args(4))).AsInt32());
        Assert.Equal("Size", (await client.CallAsync(files, Atspi.TableInterface, "GetColumnDescription", "i", Args(1))).AsString());
        var nameHeader = AtRef.Read(await client.CallAsync(files, Atspi.TableInterface, "GetColumnHeader", "i", Args(0)));
        Assert.Equal("ascending", Attributes(await client.CallAsync(nameHeader, Accessible, "GetAttributes"))["sort"]);
        var selected = await client.CallAsync(files, Atspi.TableInterface, "GetSelectedRows");
        Assert.Equal([0], Enumerable.Range(0, selected.Count).Select(i => selected[i].AsInt32()));
        Assert.True((await client.CallAsync(files, Atspi.TableInterface, "IsRowSelected", "i", Args(0))).AsBoolean());
        Assert.False((await client.CallAsync(files, Atspi.TableInterface, "IsRowSelected", "i", Args(1))).AsBoolean());

        Assert.Contains(Atspi.TableCellInterface, await client.InterfacesAsync(cell));
        var position = await client.GetAsync(cell, Atspi.TableCellInterface, "Position");
        Assert.Equal((1, 1), (position[0].AsInt32(), position[1].AsInt32()));
        Assert.Equal(files, AtRef.Read(await client.GetAsync(cell, Atspi.TableCellInterface, "Table")));
        var headers = await client.CallAsync(cell, Atspi.TableCellInterface, "GetColumnHeaderCells");
        Assert.Equal("Size", await client.NameAsync(AtRef.Read(headers[0])));

        // A radio button is a member of its group's radio buttons.
        var radios = await client.ChildrenAsync(top[1]);
        Assert.Equal(AtspiRole.Grouping, await client.RoleAsync(top[1]));
        Assert.Equal("radio group", (await client.CallAsync(top[1], Accessible, "GetLocalizedRoleName")).AsString());
        var relations = await client.CallAsync(radios[1], Accessible, "GetRelationSet");
        Assert.Equal(1, relations.Count);
        Assert.Equal((uint)AtspiRelation.MemberOf, relations[0][0].AsUInt32());
        Assert.Equal(radios, Enumerable.Range(0, relations[0][1].Count).Select(i => AtRef.Read(relations[0][1][i])));
        Assert.Superset(Set(AtspiState.Checked, AtspiState.Selected), await client.StatesAsync(radios[0]));
    }

    [Fact]
    public async Task Extents_are_in_the_windows_coordinates_and_a_point_finds_the_child_holding_it()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var button = tree.Add(new FakeNode(AccessibilityRole.Button, "Go") { Bounds = new Rect(10.5f, 20, 30, 40.2f) });
        var panel = tree.Add(new FakeNode(AccessibilityRole.Group, "Tools") { Bounds = new Rect(100, 50, 200, 100) });
        var inner = panel.Add(new FakeNode(AccessibilityRole.Button, "Cut") { Bounds = new Rect(110, 60, 20, 10) });
        tree.At = point => inner.Bounds.Contains(point) ? inner : panel.Bounds.Contains(point) ? panel : null;
        var frame = await rig.FrameAsync();
        var top = await client.ChildrenAsync(frame);
        var cut = (await client.ChildrenAsync(top[1]))[0];

        // Whole numbers covering the bounds; screen coordinates are the window's, as GTK 4 gives them on Wayland.
        foreach (var type in new[] { AtspiCoordType.Screen, AtspiCoordType.Window })
        {
            Assert.Equal((10, 20, 31, 41), Rect4(await client.CallAsync(top[0], Component, "GetExtents", "u", Args((uint)type))));
        }
        var position = await client.CallAsync(top[0], Component, "GetPosition", "u", Args(0u));
        Assert.Equal((10, 20), (position[0].AsInt32(), position[1].AsInt32()));
        var size = await client.CallAsync(top[0], Component, "GetSize");
        Assert.Equal((31, 41), (size[0].AsInt32(), size[1].AsInt32()));
        Assert.Equal((10, 10, 20, 10), Rect4(await client.CallAsync(cut, Component, "GetExtents", "u", Args((uint)AtspiCoordType.Parent))));
        Assert.True((await client.CallAsync(frame, Component, "Contains", "iiu", Args(15, 25, 0u))).AsBoolean());
        Assert.False((await client.CallAsync(top[0], Component, "Contains", "iiu", Args(5, 25, 0u))).AsBoolean());

        // Each object answers with its child holding what is at the point.
        Assert.Equal(top[1], AtRef.Read(await client.CallAsync(frame, Component, "GetAccessibleAtPoint", "iiu", Args(115, 65, 0u))));
        Assert.Equal(cut, AtRef.Read(await client.CallAsync(top[1], Component, "GetAccessibleAtPoint", "iiu", Args(115, 65, 1u))));
        Assert.True(AtRef.Read(await client.CallAsync(frame, Component, "GetAccessibleAtPoint", "iiu", Args(500, 500, 0u))).IsNull);

        // Things that moved are told, when a listener wants them.
        await rig.ListenAsync("object:bounds-changed");
        await rig.OnUi(() =>
        {
            button.Bounds = new Rect(12, 20, 30, 40);
            rig.Bridge.Notify(rig.Window, null, AccessibilityChanges.Layout);
        });
        var moved = await client.Events.WaitAsync(e => e.Is(top[0], "BoundsChanged"));
        Assert.Equal((12, 20, 30, 40), Rect4(moved.Value));
        await rig.SyncAsync();
        Assert.Single(client.Events.Items);
    }

    // ---- events -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Events_go_out_only_once_the_tree_was_read_and_only_as_listeners_want_them()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var open = tree.Add(new FakeNode(AccessibilityRole.Button, "Open") { States = AccessibilityStates.Focusable });
        var close = tree.Add(new FakeNode(AccessibilityRole.Button, "Close") { States = AccessibilityStates.Focusable });

        // Before assistive technology read the window, notices tell nothing and read nothing.
        await rig.ListenAsync("object:");
        await rig.OnUi(() =>
        {
            close.Label = "Shut";
            rig.Bridge.Notify(rig.Window, close, AccessibilityChanges.Label);
            rig.Bridge.Notify(rig.Window, null, AccessibilityChanges.Children | AccessibilityChanges.Layout);
        });
        await rig.SyncAsync();
        Assert.Empty(client.Events.Items);
        Assert.Equal(0, tree.Reads);
        rig.Desktop!.StopListening(client.Name, "object:");

        var children = await client.ChildrenAsync(await rig.FrameAsync());
        await rig.OnUi(() =>
        {
            close.Label = "Close";
            rig.Bridge.Notify(rig.Window, close, AccessibilityChanges.Label);
        });
        await rig.SyncAsync();
        Assert.Empty(client.Events.Items);

        await rig.ListenAsync("object:state-changed:focused");
        await Focus(close);
        await rig.SyncAsync();
        Assert.Equal([("StateChanged", "focused", 1, children[1].Path)], Told(client));

        // Both spellings of a name are heard; focus: is the old focus event.
        client.Events.Clear();
        await rig.ListenAsync("Object:PropertyChange:AccessibleName", "focus:");
        await rig.OnUi(() =>
        {
            open.Label = "Opened";
            rig.Bridge.Notify(rig.Window, open, AccessibilityChanges.Label);
        });
        await Focus(open);
        await rig.SyncAsync();
        Assert.Equal(
            [
                ("PropertyChange", "accessible-name", 0, children[0].Path),
                ("StateChanged", "focused", 0, children[1].Path),
                ("StateChanged", "focused", 1, children[0].Path),
                ("Focus", "", 0, children[0].Path),
            ],
            Told(client));
        Assert.Equal("Opened", client.Events.Items[0].Value.AsString());
        Assert.Equal("org.a11y.atspi.Event.Focus", client.Events.Items[3].Interface);

        // A listener gone is heard as gone.
        client.Events.Clear();
        rig.Desktop.StopListening(client.Name, "Object:PropertyChange:AccessibleName");
        await rig.ListenAsync();
        await rig.OnUi(() =>
        {
            open.Label = "Open";
            rig.Bridge.Notify(rig.Window, open, AccessibilityChanges.Label);
        });
        await rig.SyncAsync();
        Assert.Empty(client.Events.Items);

        Task Focus(FakeNode node) => rig.OnUi(() =>
        {
            open.States = close.States = AccessibilityStates.Focusable;
            node.States |= AccessibilityStates.Focused;
            tree.FocusedNode = node;
            rig.Bridge.Notify(rig.Window, node, AccessibilityChanges.Focus | AccessibilityChanges.States);
        });
    }

    /// <summary>
    /// A control that is one stop for Tab keeps the keyboard while its keys move among what it holds: the item is told
    /// as the one with focus, or Orca would say nothing of a day of a calendar or a row that isn't selected.
    /// </summary>
    [Fact]
    public async Task The_item_the_keys_act_on_is_told_as_the_one_with_focus()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var calendar = tree.Add(new FakeNode(AccessibilityRole.Group, "Departure") { States = AccessibilityStates.Focusable | AccessibilityStates.Focused });
        var first = calendar.Add(new FakeNode(AccessibilityRole.Button, "14 March"));
        var second = calendar.Add(new FakeNode(AccessibilityRole.Button, "15 March"));
        tree.FocusedNode = calendar;
        tree.ItemNode = first;
        var frame = await rig.FrameAsync();
        var group = (await client.ChildrenAsync(frame))[0];
        var days = await client.ChildrenAsync(group);
        // What has focus can have it, though only the control takes it from the app.
        Assert.Superset(Set(AtspiState.Focused, AtspiState.Focusable), (await client.StatesAsync(days[0])).ToHashSet());
        Assert.DoesNotContain(AtspiState.Focused, await client.StatesAsync(group));
        Assert.DoesNotContain(AtspiState.Focused, await client.StatesAsync(days[1]));
        await rig.ListenAsync("object:state-changed:focused");

        await Move(second);
        Assert.Equal([("StateChanged", "focused", 0, days[0].Path), ("StateChanged", "focused", 1, days[1].Path)], Told(client));
        Assert.Contains(AtspiState.Focused, await client.StatesAsync(days[1]));
        Assert.DoesNotContain(AtspiState.Focused, await client.StatesAsync(days[0]));

        // A row scrolled out of sight has no node: the control itself has focus.
        client.Events.Clear();
        await Move(null);
        Assert.Equal([("StateChanged", "focused", 0, days[1].Path), ("StateChanged", "focused", 1, group.Path)], Told(client));

        client.Events.Clear();
        await Move(first);
        client.Events.Clear();
        await rig.OnUi(() =>
        {
            rig.Window.IsActive = false;
            rig.Bridge.OnWindowChanged(rig.Window);
        });
        await rig.SyncAsync();
        Assert.Equal([("StateChanged", "focused", 0, days[0].Path)], Told(client));
        Assert.DoesNotContain(AtspiState.Focused, await client.StatesAsync(days[0]));

        async Task Move(FakeNode? item)
        {
            await rig.OnUi(() =>
            {
                tree.ItemNode = item;
                rig.Bridge.Notify(rig.Window, calendar, AccessibilityChanges.Focus);
            });
            await rig.SyncAsync();
        }
    }

    [Fact]
    public async Task A_registry_that_cant_say_what_is_listened_for_is_sent_every_event()
    {
        await using var rig = await AtspiRig.StartAsync(saysEvents: false);
        var save = rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.Button, "Save"));
        var children = await rig.Client.ChildrenAsync(await rig.FrameAsync());
        await rig.OnUi(() =>
        {
            save.Label = "Save as";
            rig.Bridge.Notify(rig.Window, save, AccessibilityChanges.Label);
        });
        var renamed = await rig.Client.Events.WaitAsync(e => e.Is(children[0], "PropertyChange", "accessible-name"));
        Assert.Equal("Save as", renamed.Value.AsString());
    }

    [Fact]
    public async Task Children_coming_and_going_are_told_with_their_indices_and_the_gone_answer_as_gone()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var tree = rig.Window.FakeTree;
        var first = tree.Add(new FakeNode(AccessibilityRole.Button, "First"));
        tree.Add(new FakeNode(AccessibilityRole.Button, "Second"));
        var frame = await rig.FrameAsync();
        var was = await client.ChildrenAsync(frame);
        await rig.ListenAsync("object:children-changed", "object:state-changed:defunct");

        await rig.OnUi(() =>
        {
            first.IsAlive = false;
            tree.Top.Remove(first);
            tree.Add(new FakeNode(AccessibilityRole.Button, "Third"));
            rig.Bridge.Notify(rig.Window, first, AccessibilityChanges.Removed);
            rig.Bridge.Notify(rig.Window, null, AccessibilityChanges.Children);
        });
        await rig.SyncAsync();
        Assert.Equal(
            [
                ("StateChanged", "defunct", 1, was[0].Path),
                ("ChildrenChanged", "remove", 0, frame.Path),
                ("ChildrenChanged", "add", 1, frame.Path),
            ],
            Told(client));
        var events = client.Events.Items;
        // The removed child is named by the object it was; the added one is a new object.
        Assert.Equal(was[0], AtRef.Read(events[1].Value));
        var added = AtRef.Read(events[2].Value);
        Assert.Equal("Third", await client.NameAsync(added));
        Assert.Equal([was[1], added], await client.ChildrenAsync(frame));
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(was[0], Accessible, "GetRole"));
    }

    [Fact]
    public async Task Text_changes_and_caret_moves_are_told_in_characters()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var text = new FakeText("hello") { Selection = new TextRange(5, 5) };
        var field = rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.TextField, "Note") { Text = text });
        var note = (await client.ChildrenAsync(await rig.FrameAsync()))[0];
        await rig.ListenAsync("object:text-changed", "object:text-caret-moved", "object:text-selection-changed");

        await rig.OnUi(() =>
        {
            text.Content = "help!";
            rig.Bridge.Notify(rig.Window, field, AccessibilityChanges.Value);
        });
        await rig.SyncAsync();
        Assert.Equal([("TextChanged", "delete", 3, note.Path), ("TextChanged", "insert", 3, note.Path)], Told(client));
        Assert.Equal((2, "lo"), (client.Events.Items[0].Detail2, client.Events.Items[0].Value.AsString()));
        Assert.Equal((2, "p!"), (client.Events.Items[1].Detail2, client.Events.Items[1].Value.AsString()));

        client.Events.Clear();
        await rig.OnUi(() =>
        {
            text.Content = "😀help!";
            text.Selection = new TextRange(7, 7);
            rig.Bridge.Notify(rig.Window, field, AccessibilityChanges.Value | AccessibilityChanges.Selection);
        });
        await rig.SyncAsync();
        Assert.Equal([("TextChanged", "insert", 0, note.Path), ("TextCaretMoved", "", 6, note.Path)], Told(client));
        Assert.Equal((1, "😀"), (client.Events.Items[0].Detail2, client.Events.Items[0].Value.AsString()));

        client.Events.Clear();
        await rig.OnUi(() =>
        {
            text.Selection = new TextRange(2, 7);
            rig.Bridge.Notify(rig.Window, field, AccessibilityChanges.Selection);
        });
        await rig.SyncAsync();
        // The selection grew from the caret, which stayed: only the selection changed.
        Assert.Equal([("TextSelectionChanged", "", 0, note.Path)], Told(client));
    }

    [Fact]
    public async Task Announcements_are_read_from_the_window_once_its_tree_was_read()
    {
        await using var rig = await AtspiRig.StartAsync();
        await rig.ListenAsync("object:announcement");
        await rig.OnUi(() => rig.Bridge.Announce(rig.Window, "Not yet", AnnouncementPriority.Polite));
        await rig.SyncAsync();
        Assert.Empty(rig.Client.Events.Items);

        var frame = await rig.FrameAsync();
        await rig.Client.ChildrenAsync(frame);
        await rig.OnUi(() => rig.Bridge.Announce(rig.Window, "Saved", AnnouncementPriority.Assertive));
        await rig.OnUi(() => rig.Bridge.Announce(rig.Window, "Synced", AnnouncementPriority.Polite));
        await rig.SyncAsync();
        Assert.Equal([("Announcement", "", (int)AtspiLive.Assertive, frame.Path), ("Announcement", "", (int)AtspiLive.Polite, frame.Path)], Told(rig.Client));
        Assert.Equal(["Saved", "Synced"], rig.Client.Events.Items.Select(e => e.Value.AsString()));
    }

    [Fact]
    public async Task Windows_activating_opening_and_closing_are_told()
    {
        await using var rig = await AtspiRig.StartAsync();
        var client = rig.Client;
        var field = rig.Window.FakeTree.Add(new FakeNode(AccessibilityRole.TextField, "Note")
        {
            Text = new FakeText(""),
            States = AccessibilityStates.Focusable | AccessibilityStates.Focused,
        });
        rig.Window.FakeTree.FocusedNode = field;
        var frame = await rig.FrameAsync();
        var note = (await client.ChildrenAsync(frame))[0];
        Assert.Contains(AtspiState.Focused, await client.StatesAsync(note));
        await rig.ListenAsync("window:", "object:state-changed:active", "object:state-changed:focused", "object:children-changed");

        // Focus follows the keyboard: a window without it has nothing focused.
        await rig.OnUi(() =>
        {
            rig.Window.IsActive = false;
            rig.Bridge.OnWindowChanged(rig.Window);
        });
        await rig.SyncAsync();
        Assert.Equal([("StateChanged", "active", 0, frame.Path), ("Deactivate", "", 0, frame.Path), ("StateChanged", "focused", 0, note.Path)], Told(client));
        Assert.DoesNotContain(AtspiState.Focused, await client.StatesAsync(note));
        client.Events.Clear();
        await rig.OnUi(() =>
        {
            rig.Window.IsActive = true;
            rig.Bridge.OnWindowChanged(rig.Window);
        });
        await rig.SyncAsync();
        Assert.Equal([("StateChanged", "active", 1, frame.Path), ("Activate", "", 0, frame.Path), ("StateChanged", "focused", 1, note.Path)], Told(client));

        client.Events.Clear();
        var second = new FakeWindow("Preferences");
        await rig.OnUi(() =>
        {
            rig.App.WindowList.Add(second);
            rig.Bridge.OnWindowsChanged();
        });
        await rig.SyncAsync();
        Assert.Equal([("ChildrenChanged", "add", 1, Atspi.RootPath)], Told(client));
        var preferences = AtRef.Read(client.Events.Items[0].Value);
        Assert.Equal("Preferences", await client.NameAsync(preferences));

        client.Events.Clear();
        await rig.OnUi(() =>
        {
            second.IsOpen = false;
            rig.App.WindowList.Remove(second);
            rig.Bridge.OnWindowsChanged();
        });
        await rig.SyncAsync();
        Assert.Equal([("ChildrenChanged", "remove", 1, Atspi.RootPath)], Told(client));
        await ExpectErrorAsync(DBusErrors.UnknownObject, client.FailAsync(preferences, Accessible, "GetRole"));
        Assert.Equal([frame], await client.ChildrenAsync(rig.Root));
    }

    // ---- listeners --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("object:state-changed:focused", "object", "statechanged", "focused", true)]
    [InlineData("Object:StateChanged:Focused", "object", "statechanged", "focused", true)]
    [InlineData("object:state-changed", "object", "statechanged", "checked", true)]
    [InlineData("object:", "object", "textchanged", "insert", true)]
    [InlineData("object", "object", "boundschanged", "", true)]
    [InlineData("", "window", "activate", "", true)]
    [InlineData("object:state-changed:focused", "object", "statechanged", "checked", false)]
    [InlineData("window:activate", "window", "deactivate", "", false)]
    [InlineData("focus:", "object", "statechanged", "focused", false)]
    public void A_listener_wants_the_events_its_name_covers(string registered, string category, string type, string detail, bool wanted) =>
        Assert.Equal(wanted, AtspiBridge.Listener.Parse(":1.5", registered).Wants(category, type, detail));

    // ---- helpers ----------------------------------------------------------------------------------------------

    private static HashSet<AtspiState> Set(params AtspiState[] states) => [.. states];

    private static Task PingAsync(DBusConnection from, string to) =>
        from.CallAsync(DBusMessageWriter.MethodCall(to, "/", DBusConnection.PeerInterface, "Ping")).Within();

    private static async Task ExpectErrorAsync(string name, Task<DBusException> failing) => Assert.Equal(name, (await failing).ErrorName);

    /// <summary>Writes numbers as a call's arguments: each <see cref="uint"/> as a <c>u</c>, each <see cref="int"/> as an <c>i</c>.</summary>
    private static Action<DBusMessageWriter> Args(params object[] values) => call =>
    {
        foreach (var value in values)
        {
            if (value is uint unsigned) call.WriteUInt32(unsigned);
            else call.WriteInt32((int)value);
        }
    };

    private static (int X, int Y, int Width, int Height) Rect4(DBusValue value) =>
        (value[0].AsInt32(), value[1].AsInt32(), value[2].AsInt32(), value[3].AsInt32());

    private static (string Text, int Start, int End) Unit(DBusValue value) => (value[0].AsString(), value[1].AsInt32(), value[2].AsInt32());

    private static Dictionary<string, string> Attributes(DBusValue value) =>
        Enumerable.Range(0, value.Count).ToDictionary(i => value[i][0].AsString(), i => value[i][1].AsString());

    private static async Task<string[]> NamesAsync(AtClient client, AtRef target)
    {
        var actions = await client.CallAsync(target, Action, "GetActions");
        return [.. Enumerable.Range(0, actions.Count).Select(i => actions[i][0].AsString())];
    }

    /// <summary>The events received: what, its detail, its first number, and the object it is from.</summary>
    private static List<(string Member, string Detail, int Detail1, string Path)> Told(AtClient client) =>
        [.. client.Events.Items.Select(e => (e.Member, e.Detail, e.Detail1, e.Path))];
}
