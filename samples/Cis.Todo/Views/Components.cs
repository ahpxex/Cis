using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>Small parts the views share.</summary>
public static class Components
{
    /// <summary>
    /// A step that asks before it acts, in place: <paramref name="idle"/> shows until it calls the action it is given
    /// (from a button's click), then <paramref name="asking"/> shows until it calls its own (Cancel, or once done).
    /// </summary>
    public static void AskFirst([ContentBlock] Action<Action> idle, [ContentBlock] Action<Action> asking)
    {
        var open = new Signal<bool>(false);
        Show(() => open.Value, () => asking(() => open.Value = false), () => idle(() => open.Value = true));
    }
}
