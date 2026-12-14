using Cis.Platform;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>What went wrong, told to assistive technology as well as shown.</summary>
public static class Problems
{
    /// <summary>
    /// Reads each new problem <paramref name="problem"/> gives out as it comes (not the one there already), at once:
    /// shown in red where the user didn't act, it is otherwise only found by going looking for it. Called in a block,
    /// it stops with the block.
    /// </summary>
    /// <param name="problem">What went wrong, in words for the user; null while nothing has. What it reads is tracked.</param>
    public static void Announce(Func<string?> problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var window = UseWindow();
        _ = Reactive.Reactive.Follow(problem, each =>
        {
            if (each is not null) window.Announce(each, AnnouncementPriority.Assertive);
        }, initially: false);
    }
}
