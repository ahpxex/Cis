using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>The app's window: the sidebar beside the reminders of what it shows.</summary>
/// <remarks>
/// Up and Down choose a reminder when nothing has the keyboard. The app's shortcuts (a new reminder, the search box)
/// are its menu bar's commands' (<see cref="TodoMenus"/>).
/// </remarks>
public static class TodoWindow
{
    public static readonly Size DefaultSize = new(900, 640);

    /// <summary>The smallest the window goes: the sidebar, and beside it room for a reminder's title, date and flag.</summary>
    public static readonly Size MinSize = new(Sidebar.Width + 340, 420);

    /// <summary>
    /// Opens the window. Its title bar is overlaid, as in Apple's apps: the sidebar's color runs up behind the window's
    /// buttons, and both columns keep what they show clear of the strip the buttons sit in. With
    /// <paramref name="crashReports"/> of earlier runs (the app's), it first says the app quit unexpectedly
    /// (<see cref="CrashReportDialogs"/>).
    /// </summary>
    /// <param name="names">What the system the app runs on is called, which those dialogs say (the platform's: <see cref="IPlatform.SystemNames"/>).</param>
    /// <param name="updates">The app's updates, whose dialogs (<see cref="UpdateDialogs"/>) show while <paramref name="showingUpdates"/> is set.</param>
    public static Window Create(ViewState view, SystemNames names, Prop<Theme>? theme = null, Size? size = null, Action? onClosed = null,
        IReadOnlyList<CrashReport>? crashReports = null, UpdateCenter? updates = null, Signal<bool>? showingUpdates = null) =>
        Window("Reminders", size: size ?? DefaultSize, minSize: MinSize, theme: theme, titleBar: TitleBarStyle.Overlay, extendsIntoSafeArea: true,
            placementName: "reminders", onClosed: onClosed, content: () => Content(view, crashReports, updates, showingUpdates, names));

    private static void Content(ViewState view, IReadOnlyList<CrashReport>? crashReports, UpdateCenter? updates, Signal<bool>? showingUpdates,
        SystemNames names)
    {
        var window = UseWindow();
        if (crashReports is not null) CrashReportDialogs.Build(crashReports, names);
        if (updates is not null && showingUpdates is not null) UpdateDialogs.Build(updates, showingUpdates, names);
        Grid(columns: [GridLength.Pixels(Sidebar.Width), Fill()], onKeyDown: e => OnKey(view, e), onEditCommand: e => OnEditCommand(view, window, e),
            content: () =>
        {
            Sidebar.Build(view, column: 0);
            ReminderPane.Build(view, column: 1);
            // On Windows, the app's menus in the strip along the top of the sidebar, where the title bar is: some of its
            // commands (printing, exporting again, Quick Add from anywhere, today in the notification area) are only
            // there. Where the window has them in a button beside its own (Linux) or the menu bar is the system's
            // (macOS), it is hidden and takes no room.
            AppMenuBar(column: 0, verticalAlignment: Alignment.Start, height: Bind(() => window.SafeArea.Top), margin: new Thickness(4, 0, 0, 0));
        });
    }

    /// <summary>
    /// Edit &gt; Copy and Cut (and their shortcuts) with a reminder chosen and no text being typed: it goes on the
    /// clipboard, as its title for any app and in full for this one; Cut deletes it too. Paste makes reminders of
    /// what is there, after the chosen one (<see cref="ViewState.Paste"/>).
    /// </summary>
    private static void OnEditCommand(ViewState view, Window window, EditCommandEventArgs e)
    {
        if (window.Clipboard is not { } clipboard) return;
        switch (e.Command)
        {
            case EditCommand.Copy or EditCommand.Cut when view.Selected.Peek() is { } chosen && !chosen.IsBlank:
                e.Handled = true;
                if (!e.Performs) return;
                view.Copy(clipboard);
                if (e.Command == EditCommand.Cut) view.Delete(chosen);
                break;
            case EditCommand.Paste when view.CanPaste(clipboard):
                e.Handled = true;
                if (e.Performs) window.Dispatcher.Observe(view.Paste(clipboard));
                break;
        }
    }

    private static void OnKey(ViewState view, KeyEventArgs e)
    {
        if (e.Kind != KeyEventKind.Down || e.Modifiers != KeyModifiers.None || e.IsTextInputActive || e.Key is not (Key.ArrowUp or Key.ArrowDown)) return;
        view.MoveSelection(e.Key == Key.ArrowUp ? -1 : 1);
        e.Handled = true;
    }
}
