using System.Numerics;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>The pointer held for the window: confined to it, and locked with the mouse's motion told.</summary>
internal sealed partial class WindowScript
{
    private readonly List<PointerMotion> _motions = [];
    private int _lockEnds;

    /// <summary>The window covers the output, <paramref name="width"/> by <paramref name="height"/>, with the pointer over it.</summary>
    private async Task PointerLockSteps(LinuxView view, uint width, uint height)
    {
        Step("the pointer locked");
        devices.MoveTo(200, 150, width, height);
        await Until(() => _pointers.Any(p => p.Kind == PointerEventKind.Move && p.Position == new Point(200, 150)));
        Check(view.TrySetPointerLock(PointerLock.Locked), "the pointer can be locked");
        // The compositor locks it in its own time: the mouse moves once it has.
        await Delay(s_handTime);
        _pointers.Clear();
        _motions.Clear();
        devices.MoveBy(30, -20);
        devices.MoveBy(width * 2, 0);
        await Until(() => _motions.Count >= 2);
        Check(_motions.Count == 2 && _motions[0].Delta == new Vector2(30, -20) && _motions[1].Delta == new Vector2(width * 2, 0),
            $"the motion arrives as how far, past the window's width too: {string.Join(", ", _motions.Select(m => m.Delta))}");
        devices.Button(BTN_LEFT, down: true);
        devices.Button(BTN_LEFT, down: false);
        await Until(() => _pointers.Any(p => p.Kind == PointerEventKind.Up));
        Check(_pointers.Any(p => p.Kind == PointerEventKind.Down && p.Position == new Point(200, 150)) && _pointers.All(p => p.Kind != PointerEventKind.Move),
            $"presses come at the place it stays, and no moves: {Describe(_pointers)}");

        Step("the pointer let go");
        Check(view.TrySetPointerLock(PointerLock.None), "the pointer is let go");
        await Delay(s_handTime);
        _pointers.Clear();
        _motions.Clear();
        devices.MoveBy(10, 0);
        await Until(() => _pointers.Any(p => p.Kind == PointerEventKind.Move));
        Check(_pointers.Any(p => p.Kind == PointerEventKind.Move) && _motions.Count == 0 && _lockEnds == 0,
            $"it moves again, with no motion told and no end: {Describe(_pointers)}, {_motions.Count}, {_lockEnds}");

        Step("the pointer confined");
        Check(view.TrySetPointerLock(PointerLock.Confined), "the pointer can be confined");
        await Delay(s_handTime);
        _pointers.Clear();
        devices.MoveBy(-20, 5);
        await Until(() => _pointers.Any(p => p.Kind == PointerEventKind.Move));
        Check(_pointers.Any(p => p.Kind == PointerEventKind.Move), "confined, it moves as ever");
        // Locked right from confined: one hold takes the other's place, with no end told.
        Check(view.TrySetPointerLock(PointerLock.Locked) && _lockEnds == 0, "a hold takes another's place");
        await Frames(1);
        Check(view.TrySetPointerLock(PointerLock.None), "and is let go");
        await Frames(1);
    }
}
