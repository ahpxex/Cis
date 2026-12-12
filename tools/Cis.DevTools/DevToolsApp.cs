using Cis.UI;

namespace Cis.DevTools;

/// <summary>
/// DevTools: one window inspecting the app that serves automation at <paramref name="targetSocket"/>. The
/// <see cref="Inspector"/> and the <see cref="ViewState"/> are made with the window and outside its content, so a hot
/// reload of DevTools keeps the connection, the tree, the selection, the log, the frames and how the window is arranged.
/// </summary>
/// <param name="closeWithTarget">
/// Whether DevTools closes when the app says it quit (<see cref="Inspector.AppQuit"/>), as when the app opened it with
/// the developer tools' shortcut: it stays when the app fails, to show what it wrote last, and when the connection
/// just ends, as it does when <c>dotnet watch</c> restarts the app, to connect again.
/// </param>
public sealed class DevToolsApp(string targetSocket, bool closeWithTarget = false) : Application(app => ((DevToolsApp)app).CreateWindow())
{
    private readonly string _targetSocket = targetSocket;
    private readonly bool _closeWithTarget = closeWithTarget;

    /// <summary>What the window shows of the app inspected; null until the window is made.</summary>
    public Inspector? Inspector { get; private set; }

    /// <summary>How the window is arranged; null until the window is made.</summary>
    public ViewState? View { get; private set; }

    protected override void OnStarted()
    {
        Icon = AppIcon.Load();
        base.OnStarted();
    }

    private Window CreateWindow()
    {
        var inspector = new Inspector(_targetSocket, Dispatcher);
        var view = new ViewState(inspector);
        Inspector = inspector;
        View = view;
        var window = DevToolsWindow.Create(inspector, view, onClosed: () =>
        {
            view.Dispose();
            inspector.Dispose();
        });
        if (_closeWithTarget) inspector.AppQuit += window.Close;
        inspector.Start();
        return window;
    }
}
