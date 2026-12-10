using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>DevTools' window.</summary>
public static class DevToolsWindow
{
    public static readonly Size DefaultSize = new(1100, 720);

    public static Window Create(Inspector inspector, Size? size = null, Action? onClosed = null) =>
        Window("Cis DevTools", size: size ?? DefaultSize, onClosed: onClosed, content: () => Content(inspector));

    private static void Content(Inspector inspector)
    {
        StackPanel(content: () =>
        {
            Label(() => inspector.Connection.Value == ConnectionState.Connected ? $"Inspecting {inspector.SocketPath}" : $"Waiting for {inspector.SocketPath}");
        });
    }
}
