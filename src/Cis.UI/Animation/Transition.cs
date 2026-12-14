namespace Cis.UI;

/// <summary>
/// How a <c>Show</c> or <c>Switch</c> brings in what it builds and takes away what it built: what comes fades in, and
/// what goes fades out before it is disposed, rather than each appearing and vanishing at once.
/// </summary>
/// <remarks>
/// <para>
/// What goes stays where it was while it fades, laid out and drawn, but inert: the pointer doesn't hit it, it can't
/// take focus (focus in it leaves as if it were hidden) and assistive technology no longer reads it. What comes is
/// built at once, where the branch goes among its siblings, ahead of what is fading out, and can be used from its first
/// frame. Both take room while they show: in a stack, what goes keeps its room until it has faded; to cross-fade two
/// views in one place, put the <c>Show</c> or <c>Switch</c> in a panel that lays its children over each other (a
/// <c>Box</c>, a grid cell).
/// </para>
/// <para>
/// What a block builds first comes in as it is, without fading: a page opening doesn't fade its parts in. A fade isn't
/// motion, so it stays while the user asks for less (<see cref="Window.ReducesMotion"/>). Changing again part way
/// builds afresh (the branch fading out isn't brought back, as without a transition), and what was fading in fades out
/// from where it got to.
/// </para>
/// </remarks>
public sealed class Transition
{
    private Transition(TimeSpan duration, Easing easing)
    {
        Duration = duration;
        Easing = easing;
    }

    /// <summary>How long a fade takes unless given: a fifth of a second.</summary>
    public static TimeSpan DefaultFadeDuration { get; } = TimeSpan.FromSeconds(0.2);

    /// <summary>What comes fades in and what goes fades out, over <paramref name="duration"/> (<see cref="DefaultFadeDuration"/> unless given) along <paramref name="easing"/> (<see cref="Easing.Ease"/>).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> is negative.</exception>
    public static Transition Fade(TimeSpan? duration = null, Easing? easing = null)
    {
        var time = duration ?? DefaultFadeDuration;
        if (time < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration), time, "A duration is zero or more.");
        return new Transition(time, easing ?? Easing.Ease);
    }

    /// <summary>How long a fade in or out takes.</summary>
    public TimeSpan Duration { get; }

    /// <summary>How a fade moves over its duration.</summary>
    public Easing Easing { get; }

    public override string ToString() => $"Fade over {Duration.TotalSeconds:0.###} s";
}
