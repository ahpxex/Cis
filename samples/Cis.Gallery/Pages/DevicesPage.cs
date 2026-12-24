using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The devices connected to the computer that an app speaks to itself: listed as the user connects them, one opened
/// when asked, its latest report shown as it comes; and gamepads, with what is held on each.
/// </summary>
public static class DevicesPage
{
    public static void Build() =>
        Page(GalleryPage.Devices, () =>
        {
            // The page may be built before its window opens: the app is read as each part needs it.
            var window = UseWindow();
            var latest = new Signal<string>("");
            var problem = new Signal<string>("");
            var open = new Signal<HidConnection?>(null);
            OnCleanup(() => open.Peek()?.Dispose());
            Example("Gamepads", () => Gamepads(window));
            Example("Human interface devices", () =>
            {
                Note("Macro pads, foot switches, scales, lamps: whatever describes itself as HID. The list follows as devices " +
                    "are connected. Keyboards, pointers and security keys are listed and never opened.");
                Show(() => window.Application is not { Hid.IsAvailable: true },
                    then: () => Note("This system doesn't let apps speak to such devices."),
                    otherwise: () =>
                    {
                        Show(() => window.Application!.Hid.Devices.Count == 0, then: () => Note("No device is connected."), otherwise: () =>
                            Group(header: "Connected", content: () =>
                                For(() => window.Application!.Hid.Devices, device =>
                                    FormRow(Named(device), Described(device), content: () =>
                                        Button(() => open.Value?.Device.Id == device.Id ? "Close" : "Open",
                                            onClick: () => Toggle(window.Application!, device), enabled: !device.IsProtected,
                                            accessibilityLabel: Bind(() => $"{(open.Value?.Device.Id == device.Id ? "Close" : "Open")} {Named(device)}"))),
                                    key: device => device.Id)));
                        // One line each, so a device sending many reports a second doesn't move the page.
                        Label(() => open.Value is { } connection ? $"Listening to {Named(connection.Device)}. {latest.Value}" : problem.Value,
                            style: LabelStyle.Secondary, maxLines: 1);
                    });
            });
            Keyboard(("Space, Enter", "Opens the device, or closes it; on Rumble, runs the gamepad's motors."));
            ScreenReader("Each device reads as its name and numbers, then its button, which says which device it opens; a gamepad as " +
                "its name and the buttons held.");

            async void Toggle(Application application, HidDevice device)
            {
                var closes = open.Peek()?.Device.Id == device.Id;
                open.Peek()?.Dispose();
                open.Value = null;
                problem.Value = "";
                latest.Value = "No report yet.";
                if (closes) return;
                try
                {
                    open.Value = await application.Hid.OpenAsync(device,
                        report => latest.Value = $"Report {report.Id}: {Convert.ToHexString(report.Data[..Math.Min(16, report.Data.Length)])}",
                        ended =>
                        {
                            open.Value = null;
                            problem.Value = ended.Error ?? "";
                        });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    problem.Value = ex.Message;
                }
            }
        });

    /// <summary>The gamepads connected: what is held on each, where its sticks and triggers are, and its motors run when asked.</summary>
    private static void Gamepads(Window window)
    {
        Note("A gamepad's state is a signal, its buttons named by place, so every maker's reads the same; it counts only while the app is in front.");
        Show(() => window.Application is not { Gamepads.IsSupported: true },
            then: () => Note("This system gives the app no gamepads."),
            otherwise: () => Show(() => window.Application!.Gamepads.Connected.Count == 0,
                then: () => Note("No gamepad is connected."),
                otherwise: () => Group(header: "Gamepads", content: () => For(() => window.Application!.Gamepads.Connected, gamepad =>
                    FormRow(gamepad.Name, Bind(() => Held(gamepad.State.Value)), content: () =>
                        Button("Rumble", enabled: gamepad.CanRumble, onClick: () => gamepad.Rumble(0.6f, 0.4f, TimeSpan.FromMilliseconds(300)),
                            accessibilityLabel: $"Rumble {gamepad.Name}"))))));
    }

    private static string Held(GamepadState state) => string.Create(CultureInfo.InvariantCulture,
        $"{(state.Buttons == 0 ? "Nothing held" : state.Buttons)}; sticks {state.LeftStick.X:0.0}, {state.LeftStick.Y:0.0} and {state.RightStick.X:0.0}, {state.RightStick.Y:0.0}; triggers {state.LeftTrigger:0.0} and {state.RightTrigger:0.0}");

    private static string Named(HidDevice device) => device.Name.Length > 0 ? device.Name : "Unnamed device";

    private static string Described(HidDevice device) => string.Create(CultureInfo.InvariantCulture,
        $"{device.VendorId:X4}:{device.ProductId:X4}{(device.Manufacturer.Length > 0 ? $", {device.Manufacturer}" : "")}, for {string.Join(", ", device.Usages)}");
}
