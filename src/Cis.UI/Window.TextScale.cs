using Cis.Platform;

namespace Cis.UI;

// The user's text size, as the window's text follows it.
public partial class Window
{
    void IViewHandler.OnTextScaleChanged(float scale)
    {
        // The window's text doesn't follow the user's text size yet.
    }
}
