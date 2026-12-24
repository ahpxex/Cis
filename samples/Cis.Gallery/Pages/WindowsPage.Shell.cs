using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// What the app shows outside its windows: the window telling of it, how far a task is on its icon, an item in the
/// menu bar (the notification area, the tray) with a panel of its own, and a notification to answer.
/// </summary>
public static partial class WindowsPage
{
    /// <summary>What assistive technology reads the page's item in the menu bar, and its panel, as.</summary>
    public const string StatusItemName = "Cis Gallery";

    /// <summary>The id of the page's notification.</summary>
    public const string NotificationId = "cis-gallery";

    /// <summary>The ids of its button and of its field, as the app is told of them.</summary>
    public const string ShowAction = "show";

    public const string ReplyAction = "reply";

    /// <summary>What the app's icon shows of a task: nothing, or a bar in one of its states.</summary>
    private static readonly TileProgressState?[] s_progress =
        [null, TileProgressState.Normal, TileProgressState.Paused, TileProgressState.Error, TileProgressState.Indeterminate];

    /// <summary>All of it is the page's: taken off the system as the page goes.</summary>
    private static void OutsideTheWindows(Window window, SystemNames names)
    {
        Example("Outside the windows", () =>
        {
            var app = window.Application;
            StackPanel(spacing: 12, content: () =>
            {
                Button("About the Gallery", horizontalAlignment: Alignment.Start, onClick: () => app?.ShowAbout());
                Note("The window the menus' About command opens: the system's where it has one, else one Cis draws.");
                IconProgress(app, names);
                AStatusItem(window, names);
                ANotification(window, names);
            });
        });
    }

    private static void IconProgress(Application? app, SystemNames names)
    {
        var shown = new Signal<TileProgressState?>(null);
        Label($"A task on the app's icon in the {names.AppTile}", fontWeight: 600);
        SegmentedControl(shown, s_progress, itemText: state => state switch
        {
            null => "None",
            TileProgressState.Normal => "Going on",
            TileProgressState.Paused => "Paused",
            TileProgressState.Error => "Failed",
            _ => "No end known",
        }, horizontalAlignment: Alignment.Start, accessibilityLabel: "Task on the app's icon");
        Note(names.System == "Linux"
            ? "A bar two thirds along, where the desktop's dock shows one. Docks here show the amount alone, not whether the task is paused or failed."
            : "A bar two thirds along: yellow while paused, red once it failed, and moving on its own where nobody knows the end.");
        if (app is null) return;
        app.Tile.Progress = new Computed<double?>(() => shown.Value is null or TileProgressState.Indeterminate ? null : 2 / 3.0);
        app.Tile.ProgressState = new Computed<TileProgressState>(() => shown.Value ?? TileProgressState.Normal);
        OnCleanup(() =>
        {
            app.Tile.Progress = (double?)null;
            app.Tile.ProgressState = TileProgressState.Normal;
        });
    }

    private static void AStatusItem(Window window, SystemNames names)
    {
        Label($"In the {names.StatusArea}", fontWeight: 600);
        if (window.Application is not { } app || app.Platform is { SupportsStatusItems: false })
        {
            Note($"This desktop has no {names.StatusArea} for apps' items.");
            return;
        }
        var shown = new Signal<bool>(false);
        var dropped = new Signal<string>("");
        StatusItem? item = null;
        void ShowTheGallery()
        {
            item?.ClosePanel();
            window.Activate();
        }
        item = new StatusItem
        {
            Icon = Icons.Grid,
            ToolTip = StatusItemName,
            Panel = () => StackPanel(spacing: 10, content: () =>
            {
                Label(StatusItemName, fontSize: 15, fontWeight: 600);
                Label("A panel of the app's own, beside its item. Escape closes it, and so does turning to another window.",
                    style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);
                Button("Show the Gallery", horizontalAlignment: Alignment.Start, onClick: ShowTheGallery);
            }),
            PanelWidth = 280,
            Menu = () => MenuItem("Show the Gallery", onClick: ShowTheGallery),
            DragOver = e => e.Effect = e.Files.Count > 0 ? DropEffects.Copy : DropEffects.None,
            Drop = e =>
            {
                if (e.Files.Count == 0) return;
                e.Effect = DropEffects.Copy;
                dropped.Value = string.Join(", ", e.Files.Select(file => file.Name));
            },
        };
        Reactive.Reactive.Follow(() => shown.Value, value =>
        {
            if (value) app.ShowStatusItem(item);
            else item.Remove();
        }, initially: false);
        OnCleanup(item.Remove);

        CheckBox(shown, text: "Show an item there", style: CheckBoxStyle.Switch);
        Note(() => dropped.Value.Length > 0 ? $"Dropped on it: {dropped.Value}."
            : names.System switch
            {
                "Linux" => "Pressed, it opens a panel of the app's, which the desktop puts where it opens new windows; its menu has the other button. Some trays open the menu for both.",
                "Windows" => "Pressed, it opens a panel of the app's beside it; the secondary button opens its menu.",
                _ => "Pressed, it opens a panel of the app's beside it; the secondary button opens its menu. Files can be dropped on it.",
            });
    }

    private static void ANotification(Window window, SystemNames names)
    {
        Label("A notification to answer", fontWeight: 600);
        if (window.Application is not GalleryApp { Notifications.IsAvailable: true } app)
        {
            Note(names.System == "macOS"
                ? "The system takes notifications only from an app in a bundle: publish the gallery, and open Cis Gallery.app."
                : "The system takes no notifications from the app here.");
            return;
        }
        var urgency = new Signal<NotificationUrgency>(NotificationUrgency.Normal);
        var said = new Signal<string>("Nothing sent yet. The first asks you whether the gallery may.");
        void Responded(NotificationResponse response)
        {
            if (response.NotificationId != NotificationId) return;
            said.Value = response switch
            {
                { ActionId: ReplyAction, Text: { } text } => $"You answered “{text}”.",
                { ActionId: ShowAction } => "You pressed its button.",
                _ => "You pressed it.",
            };
        }
        void Dismissed(string id)
        {
            if (id == NotificationId) said.Value = "You dismissed it.";
        }
        app.NotificationResponded += Responded;
        app.NotificationDismissed += Dismissed;
        var gone = false;
        OnCleanup(() =>
        {
            gone = true;
            app.NotificationResponded -= Responded;
            app.NotificationDismissed -= Dismissed;
            app.Notifications.Remove(NotificationId);
        });
        async Task Send()
        {
            if (await app.Notifications.RequestAccessAsync() != NotificationAccess.Granted)
            {
                said.Value = $"The gallery isn't allowed to post notifications: that is changed in {names.Settings}.";
                return;
            }
            if (gone) return;
            string picture;
            try
            {
                picture = app.NotificationPicture();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                said.Value = $"Its picture couldn't be written: {e.Message}";
                return;
            }
            await app.Notifications.PostAsync(new Notification(NotificationId, "How is the gallery?")
            {
                Body = "Answer here, without opening it.",
                ImagePath = picture,
                Urgency = urgency.Peek(),
                Reply = new NotificationReply(ReplyAction, "Reply", "Your answer"),
                Actions = [new NotificationAction(ShowAction, "Show the Gallery")],
            });
            said.Value = "Sent.";
        }

        SegmentedControl(urgency, [NotificationUrgency.Low, NotificationUrgency.Normal, NotificationUrgency.High],
            itemText: value => value switch
            {
                NotificationUrgency.Low => "In no hurry",
                NotificationUrgency.Normal => "Normal",
                _ => "Urgent",
            }, horizontalAlignment: Alignment.Start, accessibilityLabel: "Urgency");
        Button("Send a Notification", horizontalAlignment: Alignment.Start, onClick: () => _ = window.Dispatcher.Observe(Send()));
        Note(() => said.Value);
    }
}
