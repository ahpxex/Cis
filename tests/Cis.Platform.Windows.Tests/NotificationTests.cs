using System.Xml.Linq;
using Cis.Interop.Windows;
using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Notifications' parts that need no notification platform: a toast's XML, its tag, the arguments a response comes back
/// with, the activator's class id and COM calling it, the executable's icon as an <c>.ico</c> file, and the keys, against
/// the registry itself but in a key of the tests' own under the user's (deleted after) standing for the user's classes:
/// nothing is really registered.
/// </summary>
public sealed class NotificationTests : IDisposable
{
    private const string App = "Cis Todo";
    private const string AppId = "io.github.ahpxex.cis.todo";
    private readonly string _classes = $@"Software\Cis tests {Guid.NewGuid():N}";
    private readonly string _icons = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-tests-{Guid.NewGuid():N}");

    private static string Explorer => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_classes, throwOnMissingSubKey: false);
        if (Directory.Exists(_icons)) Directory.Delete(_icons, recursive: true);
    }

    [Fact]
    public void A_toast_holds_the_title_subtitle_and_body_its_buttons_and_silence_unless_it_plays_a_sound()
    {
        var xml = XElement.Parse(WinNotifications.XmlOf(new Notification("id 1", "Title & <more>")
        {
            Subtitle = "Sub \"quoted\"",
            Body = "Line one\nline two",
            Actions = [new("done", "Done"), new("delete", "Delete it", IsDestructive: true)],
        }));
        Assert.Equal("toast", xml.Name.LocalName);
        Assert.Equal(WinNotifications.ArgumentsOf("id 1", null), (string?)xml.Attribute("launch"));
        Assert.Equal("true", (string?)xml.Attribute("useButtonStyle"));
        Assert.Equal(["Title & <more>", "Sub \"quoted\"", "Line one\nline two"], xml.Descendants("text").Select(t => t.Value));
        Assert.Equal("ToastGeneric", (string?)xml.Element("visual")!.Element("binding")!.Attribute("template"));
        var actions = xml.Element("actions")!.Elements("action").ToList();
        Assert.Equal(["Done", "Delete it"], actions.Select(a => (string?)a.Attribute("content")));
        Assert.Equal([WinNotifications.ArgumentsOf("id 1", "done"), WinNotifications.ArgumentsOf("id 1", "delete")], actions.Select(a => (string?)a.Attribute("arguments")));
        Assert.Equal([null, "Critical"], actions.Select(a => (string?)a.Attribute("hint-buttonStyle")));
        Assert.Equal("true", (string?)xml.Element("audio")!.Attribute("silent"));
    }

    [Fact]
    public void A_toast_with_only_a_title_has_one_line_no_buttons_and_plays_the_sound_it_asks_for()
    {
        var xml = XElement.Parse(WinNotifications.XmlOf(new Notification("id", "Only") { PlaysSound = true }));
        Assert.Equal(["Only"], xml.Descendants("text").Select(t => t.Value));
        Assert.Null(xml.Element("actions"));
        Assert.Null(xml.Element("audio"));
        Assert.Null(xml.Attribute("useButtonStyle"));
    }

    [Fact]
    public void A_toast_has_its_picture_its_field_with_the_button_that_sends_it_and_its_urgency_where_windows_has_it()
    {
        var notification = new Notification("lunch", "Lunch?")
        {
            ImagePath = @"C:\Users\me\a picture.png",
            Reply = new("answer", "Reply & send", "Your \"answer\""),
            Actions = [new("no", "No")],
            Urgency = NotificationUrgency.High,
            PlaysSound = true,
        };
        var xml = XElement.Parse(WinNotifications.XmlOf(notification, hasUrgent: true));
        Assert.Equal("urgent", (string?)xml.Attribute("scenario"));
        Assert.Null(xml.Element("audio"));
        Assert.Equal("file:///C:/Users/me/a%20picture.png", (string?)xml.Descendants("image").Single().Attribute("src"));
        var input = xml.Element("actions")!.Elements().First();
        Assert.Equal(("input", "text", "Your \"answer\""), (input.Name.LocalName, (string?)input.Attribute("type"), (string?)input.Attribute("placeHolderContent")));
        var buttons = xml.Element("actions")!.Elements("action").ToList();
        Assert.Equal(["Reply & send", "No"], buttons.Select(b => (string?)b.Attribute("content")));
        Assert.Equal((string?)input.Attribute("id"), (string?)buttons[0].Attribute("hint-inputId"));

        // Windows gives the field with whichever button was pressed: it is the answer only with the one that sends it.
        Assert.Equal(new NotificationResponse("lunch", "answer", "At one"), WinNotifications.ResponseOf((string?)buttons[0].Attribute("arguments"), "At one"));
        Assert.Equal(new NotificationResponse("lunch", "no"), WinNotifications.ResponseOf((string?)buttons[1].Attribute("arguments"), "At one"));

        Assert.Null(XElement.Parse(WinNotifications.XmlOf(notification)).Attribute("scenario"));
        var low = XElement.Parse(WinNotifications.XmlOf(notification with { Urgency = NotificationUrgency.Low }, hasUrgent: true));
        Assert.Null(low.Attribute("scenario"));
        Assert.Equal("true", (string?)low.Element("audio")!.Attribute("silent"));
    }

    [Fact]
    public void A_toast_shows_at_most_five_buttons_and_drops_characters_xml_cant_hold()
    {
        var actions = Enumerable.Range(1, 7).Select(i => new NotificationAction($"a{i}", $"Action {i}")).ToList();
        var xml = XElement.Parse(WinNotifications.XmlOf(new Notification("id", "Bell\u0007 and tab\t") { Actions = actions }));
        Assert.Equal(WinNotifications.MaxActions, xml.Element("actions")!.Elements("action").Count());
        Assert.Equal("Bell and tab\t", xml.Descendants("text").Single().Value);
    }

    [Theory]
    [InlineData("plain", null)]
    [InlineData("with & and = and spaces", "button ✓")]
    [InlineData("n=1&a=2", "&a=")]
    [InlineData("日本語", "")]
    public void The_arguments_carry_the_notifications_id_and_the_buttons_back(string id, string? action) =>
        Assert.Equal(new NotificationResponse(id, action), WinNotifications.ResponseOf(WinNotifications.ArgumentsOf(id, action)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("someone else's")]
    [InlineData("cis-notification:")]
    [InlineData("cis-notification:n=")]
    [InlineData("cis-notification:a=x")]
    [InlineData("cis-notification:n=x&z=1")]
    public void Arguments_that_arent_the_apps_say_no_response(string? arguments) => Assert.Null(WinNotifications.ResponseOf(arguments));

    [Fact]
    public void A_tag_is_sixteen_hex_digits_of_the_id_the_same_each_time()
    {
        var tag = WinNotifications.TagOf(new string('x', 500));
        Assert.Matches("^[0-9a-f]{16}$", tag);
        Assert.Equal(tag, WinNotifications.TagOf(new string('x', 500)));
        Assert.NotEqual(tag, WinNotifications.TagOf(new string('x', 499)));
    }

    [Fact]
    public void The_activators_class_id_is_a_name_based_uuid_of_the_app_id()
    {
        var id = WinNotificationActivator.ClassIdOf(AppId);
        Assert.Equal(id, WinNotificationActivator.ClassIdOf(AppId));
        Assert.NotEqual(id, WinNotificationActivator.ClassIdOf(AppId + "2"));
        var text = id.ToString("D");
        Assert.Equal('8', text[14]);
        Assert.Contains(text[19], "89ab");
    }

    [Fact]
    public void Com_calls_the_activator_it_is_served_with_the_arguments_and_the_response_is_told()
    {
        var responses = new List<NotificationResponse>();
        var classId = Guid.NewGuid();
        string? failure = null;
        var thread = new Thread(() =>
        {
            using var served = WinNotificationActivator.Register(classId, responses.Add);
            if (served is null)
            {
                failure = "not served";
                return;
            }
            failure = Activate(classId, WinNotifications.ArgumentsOf("n & 1", "go"));
            failure ??= Activate(classId, "not ours");
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        Assert.Equal([new NotificationResponse("n & 1", "go")], responses);
    }

    private static unsafe string? Activate(Guid classId, string arguments)
    {
        var iid = Toasts.ActivationCallbackIid;
        void* callback;
        var hr = Ole32.CoCreateInstance(&classId, null, Toasts.CLSCTX_LOCAL_SERVER, &iid, &callback);
        if (hr < 0) return $"CoCreateInstance: 0x{hr:X8}";
        try
        {
            fixed (char* appId = AppId, text = arguments)
            {
                var activate = (delegate* unmanaged[Stdcall, MemberFunction]<void*, char*, char*, NOTIFICATION_USER_INPUT_DATA*, uint, int>)(*(void***)callback)[3];
                hr = activate(callback, appId, text, null, 0);
                return hr < 0 ? $"Activate: 0x{hr:X8}" : null;
            }
        }
        finally
        {
            _ = ((IUnknown*)callback)->Release();
        }
    }

    [Fact]
    public void An_icon_group_becomes_an_ico_file_of_its_entries_and_images()
    {
        // Two entries: 16×16 and 32×32, 32 bits, images 2 and 5.
        byte[] group = [0, 0, 1, 0, 2, 0,
            16, 16, 0, 0, 1, 0, 32, 0, 3, 0, 0, 0, 2, 0,
            32, 32, 0, 0, 1, 0, 32, 0, 4, 0, 0, 0, 5, 0];
        var images = new Dictionary<ushort, byte[]> { [2] = [1, 2, 3], [5] = [4, 5, 6, 7] };
        var ico = WinNotificationRegistration.IcoOf(group, id => images.GetValueOrDefault(id))!;
        Assert.Equal([0, 0, 1, 0, 2, 0], ico.AsSpan(..6).ToArray());
        Assert.Equal([16, 16, 0, 0, 1, 0, 32, 0, 3, 0, 0, 0, 38, 0, 0, 0], ico.AsSpan(6..22).ToArray());
        Assert.Equal([32, 32, 0, 0, 1, 0, 32, 0, 4, 0, 0, 0, 41, 0, 0, 0], ico.AsSpan(22..38).ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], ico.AsSpan(38..).ToArray());
        Assert.Null(WinNotificationRegistration.IcoOf(group, id => id == 2 ? [1] : null));
        Assert.Null(WinNotificationRegistration.IcoOf(group.AsSpan(..20), images.GetValueOrDefault));
    }

    [Fact]
    public void An_executables_icon_is_read_as_an_ico_file_whose_entries_point_at_its_images()
    {
        var ico = WinNotificationRegistration.IconOf(Explorer);
        Assert.NotNull(ico);
        Assert.Equal(1, BitConverter.ToUInt16(ico, 2));
        var count = BitConverter.ToUInt16(ico, 4);
        Assert.True(count > 0);
        for (var i = 0; i < count; i++)
        {
            var size = BitConverter.ToInt32(ico, 6 + (16 * i) + 8);
            var offset = BitConverter.ToInt32(ico, 6 + (16 * i) + 12);
            Assert.InRange(offset + size, 0, ico.Length);
            // Each image is a PNG or a bitmap with its 40-byte header.
            Assert.True(ico.AsSpan(offset, 4).SequenceEqual((byte[])[0x89, (byte)'P', (byte)'N', (byte)'G']) || BitConverter.ToInt32(ico, offset) == 40,
                $"image {i} at {offset} is a PNG or a bitmap");
        }
        Assert.Null(WinNotificationRegistration.IconOf(System.IO.Path.Combine(_icons, "missing.exe")));
    }

    [Fact]
    public void Registering_writes_the_app_ids_key_with_its_name_icon_and_activator_and_the_activators_command()
    {
        Assert.True(WinNotificationRegistration.Register(AppId, App, Explorer, _icons, _classes));
        var classId = WinNotificationActivator.ClassIdOf(AppId).ToString("B").ToUpperInvariant();
        using (var key = Registry.CurrentUser.OpenSubKey($@"{_classes}\AppUserModelId\{AppId}")!)
        {
            Assert.Equal(App, key.GetValue("DisplayName"));
            Assert.Equal(classId, key.GetValue("CustomActivator"));
            var icon = (string)key.GetValue("IconUri")!;
            Assert.Equal(System.IO.Path.Combine(_icons, classId + ".ico"), icon);
            Assert.Equal(WinNotificationRegistration.IconOf(Explorer), File.ReadAllBytes(icon));
        }
        Assert.Equal($"\"{Explorer}\" --cis-notification", Registry.CurrentUser.OpenSubKey($@"{_classes}\CLSID\{classId}\LocalServer32")!.GetValue(""));
        Assert.False(WinNotificationRegistration.Register(AppId, App, Explorer, _icons, _classes));
    }

    [Fact]
    public void A_moved_executable_is_registered_anew_and_another_programs_key_is_left_alone()
    {
        Assert.True(WinNotificationRegistration.Register(AppId, App, Explorer, _icons, _classes));
        var moved = System.IO.Path.Combine(_icons, "Moved.exe");
        Assert.True(WinNotificationRegistration.Register(AppId, App, moved, _icons, _classes));
        var classId = WinNotificationActivator.ClassIdOf(AppId).ToString("B").ToUpperInvariant();
        Assert.Equal($"\"{moved}\" --cis-notification", Registry.CurrentUser.OpenSubKey($@"{_classes}\CLSID\{classId}\LocalServer32")!.GetValue(""));
        // No icon in a file that isn't there: the key shows none rather than the old one.
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{_classes}\AppUserModelId\{AppId}")!.GetValue("IconUri"));

        const string Other = "other.app";
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_classes}\AppUserModelId\{Other}")) key.SetValue("DisplayName", "Another program");
        Assert.False(WinNotificationRegistration.Register(Other, App, Explorer, _icons, _classes));
        Assert.Equal("Another program", Registry.CurrentUser.OpenSubKey($@"{_classes}\AppUserModelId\{Other}")!.GetValue("DisplayName"));
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{_classes}\AppUserModelId\{Other}")!.GetValue("CustomActivator"));
    }

    [Fact]
    public void The_activators_run_is_the_systems_opening_nothing()
    {
        // COM starts the activator's command with -Embedding after it: nothing quoted follows the switch.
        Assert.Equal(("--cis-notification", (string?)null), WinSystemRun.Read("\"C:\\Apps\\Cis Todo.exe\" --cis-notification -Embedding"));
        Assert.True(WinPlatform.OpenedBySystem(["--cis-notification"], out var files, out var links));
        Assert.Empty(files);
        Assert.Empty(links);
    }
}
