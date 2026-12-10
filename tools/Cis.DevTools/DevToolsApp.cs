using Cis.UI;

namespace Cis.DevTools;

/// <summary>
/// DevTools: one window inspecting the app that serves automation at <paramref name="targetSocket"/>. The
/// <see cref="Inspector"/> is made with the window and outside its content, so a hot reload of DevTools keeps the
/// connection, the tree, the selection, the log and the frames.
/// </summary>
public sealed class DevToolsApp(string targetSocket) : Application(app => ((DevToolsApp)app).CreateWindow())
{
    private readonly string _targetSocket = targetSocket;

    /// <summary>What the window shows of the app inspected; null until the window is made.</summary>
    public Inspector? Inspector { get; private set; }

    private Window CreateWindow()
    {
        var inspector = new Inspector(_targetSocket, Dispatcher);
        Inspector = inspector;
        var window = DevToolsWindow.Create(inspector, onClosed: inspector.Dispose);
        inspector.Start();
        return window;
    }
}
