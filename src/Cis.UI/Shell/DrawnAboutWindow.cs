using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// The window telling of the app where the system has none (<see cref="IPlatform.AboutPanel"/> null, as on Windows and
/// Linux): its icon, name and version, the credits, a link to its page and the copyright line, centered, above an OK
/// button.
/// </summary>
/// <remarks>
/// There is one per app: shown again while it is open, it comes forward. It belongs to the app's window with the
/// keyboard (<see cref="Application.PanelOwner"/>), closes with it, and takes its theme. It takes the keyboard, as the
/// user asked for it: OK has focus, and Return, Escape and its close button all close it.
/// </remarks>
internal sealed class DrawnAboutWindow(Application app)
{
    private const float Margin = 24;
    private const float ContentWidth = 280;
    private const float IconSize = 72;

    private Window? _window;

    public bool IsOpen => _window is { IsOpen: true };

    /// <summary>Opens the window saying <paramref name="info"/>, its name given, or brings the one open forward.</summary>
    public void Show(AboutInfo info)
    {
        if (_window is { IsOpen: true } open)
        {
            open.Activate();
            return;
        }
        var owner = app.PanelOwner(out _);
        var close = new Button("OK") { HorizontalAlignment = Alignment.Center, MinWidth = 80, Margin = new Thickness(0, 12, 0, 0) };
        var window = new Window
        {
            Title = $"About {info.Name}",
            Kind = WindowKind.Utility,
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            Abilities = WindowAbilities.Close,
        };
        var content = new Box(Content(info, window, close)) { Padding = new Thickness(Margin, Margin, Margin, 20) };
        window.Content = content;
        if (owner is not null) content.Bind(() => owner.ThemeSource.Value, theme => window.Theme = theme);
        close.Click += window.Close;
        content.KeyDown += e =>
        {
            if (e.Key != Key.Escape || e.Modifiers != KeyModifiers.None) return;
            e.Handled = true;
            window.Close();
        };
        window.Closed += () =>
        {
            if (ReferenceEquals(_window, window)) _window = null;
        };
        _window = window;
        window.Open(app);
        _ = close.Focus();
    }

    private StackPanel Content(AboutInfo info, Window window, Button close)
    {
        var stack = new StackPanel { Width = ContentWidth, Spacing = 4 };
        if (app.Icon is { } icon)
        {
            var image = new Image { Width = IconSize, Height = IconSize, HorizontalAlignment = Alignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            // At the pixels it covers, as a large bitmap drawn small aliases.
            image.Bind(() => window.Scale, scale => image.Source = Shrunk(icon, scale));
            stack.Add(image);
        }
        stack.Add(Line(info.Name, new Label { FontSize = 17, FontWeight = 600 }));
        if (info.Version.Length > 0) stack.Add(Line($"Version {info.Version}", new Label { Style = LabelStyle.Secondary }));
        if (info.Credits.Length > 0) stack.Add(Line(info.Credits, new Label { Margin = new Thickness(0, 8, 0, 0) }));
        if (info.Website is { } website)
        {
            stack.Add(new Link(info.WebsiteText) { Url = website, HorizontalAlignment = Alignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        }
        if (info.Copyright.Length > 0)
        {
            stack.Add(Line(info.Copyright, new Label { Style = LabelStyle.Secondary, FontSize = 11, Margin = new Thickness(0, 8, 0, 0) }));
        }
        stack.Add(close);
        return stack;
    }

    private static Label Line(string text, Label label)
    {
        label.Text = text;
        label.TextAlignment = TextAlignment.Center;
        return label;
    }

    private static Bitmap Shrunk(Bitmap icon, float scale)
    {
        var most = (int)MathF.Ceiling(IconSize * scale);
        var (width, height) = BitmapScaler.Fit(icon.Width, icon.Height, most, most);
        return (width, height) == (icon.Width, icon.Height) ? icon : BitmapScaler.Downscale(icon, width, height);
    }
}
