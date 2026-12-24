using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Gamepads (<see cref="IGamepads"/>) through GameController: every <c>GCController</c> with the extended layout (Xbox's,
/// PlayStation's, Nintendo's Pro Controller and what is made for Apple's devices).
/// </summary>
/// <remarks>GameController gives an app input while it is active; the notifications and handlers come on the main queue.</remarks>
internal sealed unsafe class MacGamepads : IGamepads
{
    private readonly MacPlatform _platform;
    private readonly SystemGamepadList<MacGamepad> _pads = new();
    private readonly nint[] _observers = new nint[2];

    public MacGamepads(MacPlatform platform)
    {
        _platform = platform;
        using var pool = AutoreleasePool.Push();
        var controllers = Frameworks.GameControllerHandle;
        _observers[0] = Observe(controllers, "GCControllerDidConnectNotification", connected: true);
        _observers[1] = Observe(controllers, "GCControllerDidDisconnectNotification", connected: false);
        var now = Msg.Send(ObjCRuntime.GetClass("GCController"), Sel.Get("controllers"));
        var count = Msg.Send(now, Sel.Get("count"));
        for (nint i = 0; i < count; i++) Add(Msg.Send(now, Sel.Get("objectAtIndex:"), i));
    }

    /// <inheritdoc/>
    public IReadOnlyList<IGamepad> Connected => _pads.Connected;

    /// <inheritdoc/>
    public event Action<IGamepad>? ConnectionChanged
    {
        add => _pads.ConnectionChanged += value;
        remove => _pads.ConnectionChanged -= value;
    }

    /// <summary>Hears no more of them, as the run ends.</summary>
    internal void TakeDown()
    {
        var center = Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));
        foreach (var observer in _observers)
        {
            Msg.SendVoid(center, Sel.Get("removeObserver:"), observer);
            ObjCRuntime.objc_release(observer);
        }
        foreach (var pad in _pads.Connected.ToArray()) pad.Release();
    }

    private void Add(nint controller)
    {
        var gamepad = Msg.Send(controller, Sel.Get("extendedGamepad"));
        // A Siri Remote or the like has no sticks: no gamepad.
        if (gamepad == 0 || _pads.Connected.Any(pad => pad.Controller == controller)) return;
        _pads.Add(new MacGamepad(_platform, controller, gamepad));
    }

    private void Remove(nint controller)
    {
        if (_pads.Connected.FirstOrDefault(pad => pad.Controller == controller) is not { } pad) return;
        pad.Release();
        _pads.Remove(pad);
    }

    private nint Observe(nint library, string name, bool connected)
    {
        var center = Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));
        var queue = Msg.Send(ObjCRuntime.GetClass("NSOperationQueue"), Sel.Get("mainQueue"));
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Notified, new Notification(this, connected));
        try
        {
            return ObjCRuntime.objc_retain(Msg.Send(center, Sel.Get("addObserverForName:object:queue:usingBlock:"),
                Frameworks.ReadPointerConstant(library, name), 0, queue, block));
        }
        finally
        {
            EscapingBlock.Release(block);
        }
    }

    private sealed record Notification(MacGamepads Gamepads, bool Connected);

    [UnmanagedCallersOnly]
    private static void Notified(nint block, nint notification)
    {
        try
        {
            var told = (Notification)EscapingBlock.GetTarget(block);
            if (told.Gamepads._platform.Failed) return;
            var controller = Msg.Send(notification, Sel.Get("object"));
            if (told.Connected) told.Gamepads.Add(controller);
            else told.Gamepads.Remove(controller);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}

/// <summary>A <c>GCController</c> as a gamepad: its extended profile read whole each time something on it moves, its motors run by CoreHaptics.</summary>
internal sealed unsafe class MacGamepad : SystemGamepad
{
    private readonly MacPlatform _platform;
    private readonly nint _gamepad;
    private readonly nint _haptics;
    private readonly Motor[] _motors;
    private bool _released;

    public MacGamepad(MacPlatform platform, nint controller, nint gamepad)
        : base(platform.Dispatcher, NameOf(controller))
    {
        _platform = platform;
        Controller = ObjCRuntime.objc_retain(controller);
        _gamepad = ObjCRuntime.objc_retain(gamepad);
        _haptics = Msg.Send(controller, Sel.Get("haptics"));
        if (_haptics != 0) ObjCRuntime.objc_retain(_haptics);
        _motors = _haptics == 0 ? [] : Motors(_haptics);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, void>)&Moved, this);
        Msg.SendVoid(gamepad, Sel.Get("setValueChangedHandler:"), block);
        EscapingBlock.Release(block);
        Report(Read(gamepad));
    }

    /// <summary>The <c>GCController</c>.</summary>
    public nint Controller { get; }

    /// <inheritdoc/>
    public override bool CanRumble => _haptics != 0;

    /// <summary>What an extended gamepad reads as now: its y axes, which point up, turned to point down.</summary>
    internal static GamepadState Read(nint gamepad)
    {
        var buttons = GamepadButtons.None;
        Press("buttonA", GamepadButtons.South);
        Press("buttonB", GamepadButtons.East);
        Press("buttonX", GamepadButtons.West);
        Press("buttonY", GamepadButtons.North);
        Press("leftShoulder", GamepadButtons.LeftShoulder);
        Press("rightShoulder", GamepadButtons.RightShoulder);
        Press("leftThumbstickButton", GamepadButtons.LeftStick);
        Press("rightThumbstickButton", GamepadButtons.RightStick);
        Press("buttonOptions", GamepadButtons.Select);
        Press("buttonMenu", GamepadButtons.Start);
        Press("buttonHome", GamepadButtons.Home);
        var pad = Msg.Send(gamepad, Sel.Get("dpad"));
        PressOf(pad, "up", GamepadButtons.DPadUp);
        PressOf(pad, "down", GamepadButtons.DPadDown);
        PressOf(pad, "left", GamepadButtons.DPadLeft);
        PressOf(pad, "right", GamepadButtons.DPadRight);
        return new GamepadState(buttons, Stick("leftThumbstick"), Stick("rightThumbstick"), 0, 0)
            .WithTriggers(Value(Msg.Send(gamepad, Sel.Get("leftTrigger"))), Value(Msg.Send(gamepad, Sel.Get("rightTrigger"))));

        void Press(string name, GamepadButtons button) => PressOf(gamepad, name, button);

        void PressOf(nint owner, string name, GamepadButtons button)
        {
            // Those a gamepad may lack are nil, which reads as not pressed.
            if (Msg.SendBool(Msg.Send(owner, Sel.Get(name)), Sel.Get("isPressed"))) buttons |= button;
        }

        Point Stick(string name)
        {
            var stick = Msg.Send(gamepad, Sel.Get(name));
            return GamepadState.Stick(Value(Msg.Send(stick, Sel.Get("xAxis"))), -Value(Msg.Send(stick, Sel.Get("yAxis"))));
        }

        static float Value(nint element) => Msg.SendFloat(element, Sel.Get("value"));
    }

    /// <summary>Lets the controller go.</summary>
    internal void Release()
    {
        if (_released) return;
        _released = true;
        Msg.SendVoid(_gamepad, Sel.Get("setValueChangedHandler:"), 0);
        foreach (var motor in _motors) motor.Release();
        if (_haptics != 0) ObjCRuntime.objc_release(_haptics);
        ObjCRuntime.objc_release(_gamepad);
        ObjCRuntime.objc_release(Controller);
    }

    /// <inheritdoc/>
    protected override void StartRumble(float low, float high, TimeSpan duration)
    {
        if (_released) return;
        using var pool = AutoreleasePool.Push();
        // The heavy motor is in the left handle, the light one in the right; one whose handles aren't told apart runs both.
        if (_motors is [var heavy, var light])
        {
            heavy.Run(_haptics, low, 0.3f, duration);
            light.Run(_haptics, high, 0.8f, duration);
        }
        else
        {
            _motors[0].Run(_haptics, Math.Max(low, high), low >= high ? 0.3f : 0.8f, duration);
        }
    }

    private static string NameOf(nint controller)
    {
        var name = Msg.Send(controller, Sel.Get("vendorName"));
        return name == 0 ? "Gamepad" : NSString.ToManaged(name);
    }

    private static Motor[] Motors(nint haptics)
    {
        var controllers = Frameworks.GameControllerHandle;
        var left = Frameworks.ReadPointerConstant(controllers, "GCHapticsLocalityLeftHandle");
        var right = Frameworks.ReadPointerConstant(controllers, "GCHapticsLocalityRightHandle");
        var supported = Msg.Send(haptics, Sel.Get("supportedLocalities"));
        return Msg.SendBool(supported, Sel.Get("containsObject:"), left) && Msg.SendBool(supported, Sel.Get("containsObject:"), right)
            ? [new Motor(left), new Motor(right)]
            : [new Motor(Frameworks.ReadPointerConstant(controllers, "GCHapticsLocalityDefault"))];
    }

    [UnmanagedCallersOnly]
    private static void Moved(nint block, nint gamepad, nint element)
    {
        try
        {
            var pad = (MacGamepad)EscapingBlock.GetTarget(block);
            if (!pad._platform.Failed) pad.Report(Read(gamepad));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>One place a gamepad rumbles, run by a haptic engine made when it first does.</summary>
    private sealed class Motor(nint locality)
    {
        private nint _engine;
        private nint _player;

        public void Run(nint haptics, float strength, float sharpness, TimeSpan duration)
        {
            Stop();
            if (strength <= 0 || duration <= TimeSpan.Zero) return;
            var library = Frameworks.CoreHapticsHandle;
            if (_engine == 0)
            {
                _engine = Msg.Send(haptics, Sel.Get("createEngineWithLocality:"), locality);
                if (_engine == 0) return;
                ObjCRuntime.objc_retain(_engine);
            }
            // Started each time: it stops by itself when the app goes to the background, and starting one that runs does nothing.
            nint error = 0;
            if (!Msg.SendBool(_engine, Sel.Get("startAndReturnError:"), &error)) return;
            var parameters = stackalloc nint[]
            {
                Parameter(library, "CHHapticEventParameterIDHapticIntensity", strength),
                Parameter(library, "CHHapticEventParameterIDHapticSharpness", sharpness),
            };
            var events = ObjCRuntime.objc_autorelease(Msg.Send(
                Msg.Send(ObjCRuntime.GetClass("CHHapticEvent"), Sel.Get("alloc")), Sel.Get("initWithEventType:parameters:relativeTime:duration:"),
                Frameworks.ReadPointerConstant(library, "CHHapticEventTypeHapticContinuous"),
                Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObjects:count:"), parameters, 2), 0.0, duration.TotalSeconds));
            var pattern = ObjCRuntime.objc_autorelease(Msg.Send(
                Msg.Send(ObjCRuntime.GetClass("CHHapticPattern"), Sel.Get("alloc")), Sel.Get("initWithEvents:parameters:error:"),
                Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), events),
                Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("array")), &error));
            if (pattern == 0) return;
            var player = Msg.Send(_engine, Sel.Get("createPlayerWithPattern:error:"), pattern, &error);
            if (player == 0 || !Msg.SendBool(player, Sel.Get("startAtTime:error:"), 0.0, &error)) return;
            _player = ObjCRuntime.objc_retain(player);
        }

        public void Release()
        {
            Stop();
            if (_engine == 0) return;
            Msg.SendVoid(_engine, Sel.Get("stopWithCompletionHandler:"), 0);
            ObjCRuntime.objc_release(_engine);
            _engine = 0;
        }

        private void Stop()
        {
            if (_player == 0) return;
            nint error = 0;
            _ = Msg.SendBool(_player, Sel.Get("stopAtTime:error:"), 0.0, &error);
            ObjCRuntime.objc_release(_player);
            _player = 0;
        }

        // An autoreleased CHHapticEventParameter.
        private static nint Parameter(nint library, string id, float value) => ObjCRuntime.objc_autorelease(Msg.Send(
            Msg.Send(ObjCRuntime.GetClass("CHHapticEventParameter"), Sel.Get("alloc")), Sel.Get("initWithParameterID:value:"),
            Frameworks.ReadPointerConstant(library, id), value));
    }
}
