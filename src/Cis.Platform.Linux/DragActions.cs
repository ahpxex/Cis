using static Cis.Interop.Linux.WlDataDeviceManager;

namespace Cis.Platform.Linux;

/// <summary>
/// What a drop may do, between the platform's <see cref="DropEffects"/> and Wayland's drag-and-drop actions
/// (<c>wl_data_device_manager.dnd_action</c>), and how the keys held narrow it.
/// </summary>
/// <remarks>
/// <para>
/// Wayland's actions are a copy, a move and <c>ask</c>; it has no link. A source offering <c>ask</c> lets the target
/// ask the user which of its other actions to take once dropped: the handler's answer to the drop is that choice, made
/// by the app as it answers, so the platform never asks the compositor for <c>ask</c>, and a source offering only it
/// allows a drop nothing.
/// </para>
/// <para>
/// The keys held narrow what the source allows as GTK has it: Control asks for a copy, Shift for a move, both for a
/// link (which only a drag within the app can be, as Wayland carries none). The handler chooses among what is left.
/// </para>
/// </remarks>
internal static class DragActions
{
    /// <summary>The effects Wayland's <paramref name="actions"/> allow: a copy and a move (<c>ask</c> adds nothing).</summary>
    public static DropEffects EffectsOf(DndAction actions) =>
        ((actions & DndAction.Copy) != 0 ? DropEffects.Copy : DropEffects.None) | ((actions & DndAction.Move) != 0 ? DropEffects.Move : DropEffects.None);

    /// <summary>The actions that are <paramref name="effects"/> on Wayland: a copy and a move; a link is none.</summary>
    public static DndAction ActionsOf(DropEffects effects) =>
        ((effects & DropEffects.Copy) != 0 ? DndAction.Copy : DndAction.None) | ((effects & DropEffects.Move) != 0 ? DndAction.Move : DndAction.None);

    /// <summary>What a drop may do of <paramref name="allowed"/> with <paramref name="modifiers"/> held, as GTK's convention has it.</summary>
    public static DropEffects Narrow(DropEffects allowed, KeyModifiers modifiers)
    {
        var control = (modifiers & KeyModifiers.Control) != 0;
        var shift = (modifiers & KeyModifiers.Shift) != 0;
        var asked = control && shift ? DropEffects.Link : control ? DropEffects.Copy : shift ? DropEffects.Move : allowed;
        return allowed & asked;
    }

    /// <summary>One effect of those answered, within <paramref name="allowed"/>: a copy before a move before a link, or none.</summary>
    public static DropEffects OneOf(DropEffects answer, DropEffects allowed)
    {
        answer &= allowed;
        return (answer & DropEffects.Copy) != 0 ? DropEffects.Copy : (answer & DropEffects.Move) != 0 ? DropEffects.Move : answer & DropEffects.Link;
    }

    /// <summary>
    /// The action a target tells the compositor for <paramref name="effect"/>, a drag's source offering
    /// <paramref name="offered"/>: the effect's own where it is offered; else, for a drag within the app (whose drops
    /// may do what the source doesn't offer other apps, a link among them), a stand-in it offers, so the compositor
    /// still drops it (the outcome is the app's answer, not the compositor's action); else none.
    /// </summary>
    public static DndAction Told(DropEffects effect, DndAction offered, bool withinApp)
    {
        if (effect == DropEffects.None) return DndAction.None;
        var own = ActionsOf(effect) & offered;
        if (own != DndAction.None || !withinApp) return own;
        return (offered & DndAction.Copy) != 0 ? DndAction.Copy : offered & DndAction.Move;
    }
}
