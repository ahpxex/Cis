using System.Text;
using static Cis.Interop.Linux.WlDataDeviceManager;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// What drags and the clipboards carry between Wayland clients: the actions a drop may take (<see cref="DragActions"/>)
/// and the MIME types content travels as (<see cref="ClipboardTypes"/>).
/// </summary>
public class DataTransferTests
{
    private const DropEffects All = DropEffects.Copy | DropEffects.Move | DropEffects.Link;

    [Fact]
    public void Waylands_actions_are_a_copy_and_a_move_and_ask_adds_nothing()
    {
        Assert.Equal(DropEffects.None, DragActions.EffectsOf(DndAction.None));
        Assert.Equal(DropEffects.Copy, DragActions.EffectsOf(DndAction.Copy));
        Assert.Equal(DropEffects.Copy | DropEffects.Move, DragActions.EffectsOf(DndAction.Copy | DndAction.Move | DndAction.Ask));
        // A source offering only to ask allows a drop nothing: the platform never asks the compositor to ask.
        Assert.Equal(DropEffects.None, DragActions.EffectsOf(DndAction.Ask));

        Assert.Equal(DndAction.Copy | DndAction.Move, DragActions.ActionsOf(All));
        // There is no link on Wayland.
        Assert.Equal(DndAction.None, DragActions.ActionsOf(DropEffects.Link));
        Assert.Equal(DndAction.Move, DragActions.ActionsOf(DropEffects.Move | DropEffects.Link));
    }

    [Fact]
    public void The_keys_held_narrow_what_a_drop_may_do_as_GTK_has_it()
    {
        Assert.Equal(All, DragActions.Narrow(All, KeyModifiers.None));
        // Keys that say nothing about drops leave it.
        Assert.Equal(All, DragActions.Narrow(All, KeyModifiers.Alt | KeyModifiers.Meta));
        Assert.Equal(DropEffects.Copy, DragActions.Narrow(All, KeyModifiers.Control));
        Assert.Equal(DropEffects.Move, DragActions.Narrow(All, KeyModifiers.Shift));
        Assert.Equal(DropEffects.Link, DragActions.Narrow(All, KeyModifiers.Control | KeyModifiers.Shift));
        // Asking for what the source doesn't allow leaves nothing: the drop is refused while the keys are held.
        Assert.Equal(DropEffects.None, DragActions.Narrow(DropEffects.Copy, KeyModifiers.Shift));
        Assert.Equal(DropEffects.None, DragActions.Narrow(DropEffects.Copy | DropEffects.Move, KeyModifiers.Control | KeyModifiers.Shift));
        Assert.Equal(DropEffects.None, DragActions.Narrow(DropEffects.None, KeyModifiers.None));
    }

    [Fact]
    public void One_effect_is_taken_of_the_answer_a_copy_before_a_move_before_a_link()
    {
        Assert.Equal(DropEffects.Copy, DragActions.OneOf(All, All));
        Assert.Equal(DropEffects.Move, DragActions.OneOf(All, DropEffects.Move | DropEffects.Link));
        Assert.Equal(DropEffects.Link, DragActions.OneOf(DropEffects.Link | DropEffects.Copy, DropEffects.Link));
        // What the source doesn't allow is no answer.
        Assert.Equal(DropEffects.None, DragActions.OneOf(DropEffects.Move, DropEffects.Copy));
        Assert.Equal(DropEffects.None, DragActions.OneOf(DropEffects.None, All));
    }

    [Fact]
    public void A_drop_tells_its_own_action_and_within_the_app_a_stand_in_the_source_offers()
    {
        const DndAction Both = DndAction.Copy | DndAction.Move;
        Assert.Equal(DndAction.None, DragActions.Told(DropEffects.None, Both, withinApp: true));
        Assert.Equal(DndAction.Copy, DragActions.Told(DropEffects.Copy, Both, withinApp: false));
        Assert.Equal(DndAction.Move, DragActions.Told(DropEffects.Move, Both, withinApp: false));
        // Another app's drag: what it doesn't offer, and a link, can't be told, so the drop isn't taken.
        Assert.Equal(DndAction.None, DragActions.Told(DropEffects.Move, DndAction.Copy, withinApp: false));
        Assert.Equal(DndAction.None, DragActions.Told(DropEffects.Link, Both, withinApp: false));
        // The app's own: the source offers other apps less than the app's own drops may do, so a stand-in is told and
        // the outcome is the app's answer.
        Assert.Equal(DndAction.Copy, DragActions.Told(DropEffects.Link, Both, withinApp: true));
        Assert.Equal(DndAction.Move, DragActions.Told(DropEffects.Copy, DndAction.Move, withinApp: true));
        Assert.Equal(DndAction.Move, DragActions.Told(DropEffects.Move, Both, withinApp: true));
    }

    [Fact]
    public void The_apps_own_kinds_of_data_travel_under_a_prefix_and_only_they_come_back()
    {
        Assert.Equal("application/x-com.example.note", ClipboardTypes.OfData("com.example.note"));
        Assert.Equal("com.example.note", ClipboardTypes.DataTypeOf(ClipboardTypes.OfData("com.example.note")));
        Assert.Null(ClipboardTypes.DataTypeOf("text/plain"));
        Assert.Null(ClipboardTypes.DataTypeOf("application/x-"));
        Assert.Null(ClipboardTypes.DataTypeOf("image/png"));
        // Only what is a data type's name, by the platform's rule.
        Assert.Null(ClipboardTypes.DataTypeOf("application/x-com.example.two words"));
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    [InlineData("image/webp")]
    [InlineData("image/gif")]
    [InlineData("image/bmp")]
    public void Every_type_of_image_the_decoders_read_is_offered_as_an_image_and_read(string type)
    {
        Assert.Equal(ClipboardFormats.Image, ClipboardTypes.FormatsOf([type]));
        Assert.Contains(type, ClipboardTypes.ImageTypes);
    }

    [Fact]
    public void Links_come_from_Firefoxs_URL_type_and_from_a_URI_list_but_never_a_file()
    {
        Assert.Equal(new Uri("https://example.com/a"), ClipboardTypes.LinkOf("https://example.com/a\nA page"));
        Assert.Equal(new Uri("https://example.com/a"), ClipboardTypes.LinkOf(" https://example.com/a "));
        Assert.Null(ClipboardTypes.LinkOf("file:///home/ada/a.txt\na.txt"));
        Assert.Null(ClipboardTypes.LinkOf("not a link"));

        Assert.Equal(new Uri("https://example.com/b"), ClipboardTypes.LinkIn("# a comment\r\nfile:///tmp/a.txt\r\nhttps://example.com/b\r\n"));
        Assert.Null(ClipboardTypes.LinkIn("file:///tmp/a.txt\r\n"));
        Assert.Null(ClipboardTypes.LinkIn(""));
        Assert.Equal(["/tmp/a.txt"], ClipboardTypes.FilesOf("file:///tmp/a.txt\r\nhttps://example.com/b\r\nfile://elsewhere/c\r\n"));

        // Firefox's type is UTF-16 without a mark, as the app offers it; with a mark it is read by it.
        var offered = ClipboardTypes.Offers(new ClipboardContent { Url = new Uri("https://example.com/c"), Text = "C" });
        var moz = offered.Single(o => o.Type == ClipboardTypes.MozUrl).Bytes.Value!;
        Assert.Equal("https://example.com/c\nC", ClipboardTypes.Decode(moz, ClipboardTypes.MozUrl));
        Assert.Equal(new Uri("https://example.com/c"), ClipboardTypes.LinkOf(ClipboardTypes.Decode(moz, ClipboardTypes.MozUrl)));
        Assert.Equal("x\ny", ClipboardTypes.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("x\ny")], ClipboardTypes.MozUrl));
        // Other text is UTF-8.
        Assert.Equal("héllo", ClipboardTypes.Decode(Encoding.UTF8.GetBytes("héllo"), ClipboardTypes.Utf8Text));
    }
}
