namespace Cis.Platform.Linux;

/// <summary>
/// Counts presses in a row: one more than the last if it is the same button, within the double-click time of it and
/// its distance around it; otherwise one.
/// </summary>
internal struct PressCounter
{
    private PointerButtons _button;
    private TimeSpan _time;
    private Point _at;

    /// <summary>Which press in a row the last was; 0 before the first.</summary>
    public int Count { get; private set; }

    public int Press(PointerButtons button, Point at, TimeSpan time, TimeSpan doubleClickTime, float distance)
    {
        var inRow = Count > 0 && button == _button && time - _time <= doubleClickTime
            && MathF.Abs(at.X - _at.X) <= distance && MathF.Abs(at.Y - _at.Y) <= distance;
        Count = inRow ? Count + 1 : 1;
        (_button, _time, _at) = (button, time, at);
        return Count;
    }
}
