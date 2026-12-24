using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>The system's panel of emoji, opened by the app for the text box with focus (<see cref="Window.ShowEmojiPanel"/>).</summary>
public sealed class EmojiPanelTests
{
    [Fact]
    public void The_emoji_panel_types_into_the_text_box_with_focus()
    {
        var text = new Signal<string>("Hi ");
        var app = new Application(() => Window("Note", size: new Size(300, 120), content: () => StackPanel(content: () =>
        {
            TextBox(text, autoFocus: true, accessibilityLabel: "Note");
            var window = UseWindow();
            Button("Emoji", focusOnPress: false, visible: Bind(() => window.HasEmojiPanel), onClick: () => window.ShowEmojiPanel());
        })));
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        Assert.True(ui.Window.HasEmojiPanel);
        ui.Press(Key.End);
        ui.GetByRole(AccessibilityRole.Button, "Emoji").Click();
        ui.View.PickEmoji("👋");
        ui.Frames();
        Assert.Equal("Hi 👋", text.Value);
        Assert.False(new Window().HasEmojiPanel);
        Assert.False(new Window().ShowEmojiPanel());
    }
}
