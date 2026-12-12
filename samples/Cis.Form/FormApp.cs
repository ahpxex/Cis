using Cis.Graphics;
using Cis.UI;

namespace Cis.Form;

/// <summary>The sign-up form: one window over a form whose fields are signals, checked as the user goes and when they send it.</summary>
public sealed class FormApp(SignUpForm form) : Application(_ => FormWindow.Create(form))
{
    public FormApp()
        : this(new SignUpForm())
    {
    }

    /// <summary>What the window edits.</summary>
    public SignUpForm Form => form;

    protected override void OnStarted()
    {
        Icon = LoadIcon();
        base.OnStarted();
    }

    /// <summary>
    /// The app's icon as it shows while it runs: <c>Assets/AppIcon.png</c>, built into the app. <c>Cis.Generators
    /// app-icons</c> draws it, and the <c>.icns</c> beside it that a bundle carries.
    /// </summary>
    private static Bitmap LoadIcon()
    {
        using var stream = typeof(FormApp).Assembly.GetManifestResourceStream("AppIcon.png")
            ?? throw new InvalidOperationException("The app's icon isn't built into it (Assets/AppIcon.png).");
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        return PngDecoder.Decode(png);
    }
}
