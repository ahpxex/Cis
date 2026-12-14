using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// What a <c>Show</c> or <c>Switch</c> with a <see cref="Transition"/> has built: the branch shown, and the branches
/// fading out on their way out. Each branch is built under an owner of its own, so it outlives the run that replaced
/// it until it has faded. On the UI thread.
/// </summary>
internal sealed class Presence
{
    private readonly Region _region;
    private readonly Owner? _owner;
    private readonly Transition _transition;
    private readonly List<Branch> _leaving = [];
    private Branch? _shown;
    private bool _disposed;

    /// <summary>Builds into <paramref name="region"/>, each branch owned under the owner current now (the block's).</summary>
    public Presence(Region region, Transition transition)
    {
        _region = region;
        _owner = Owner.Current;
        _transition = transition;
        Reactive.Reactive.OnCleanup(Dispose);
    }

    /// <summary>
    /// Shows what <paramref name="content"/> builds in place of the branch shown, which fades out (or goes at once,
    /// with <paramref name="fades"/> false); null shows nothing.
    /// </summary>
    public void Show(Content? content, bool fades)
    {
        if (_disposed) return;
        if (_shown is { } shown)
        {
            _shown = null;
            if (fades) Leave(shown);
            else Remove(shown);
        }
        if (content is null) return;
        // Ahead of what fades out: what comes is where the branch belongs, and doesn't move once that has gone.
        var branch = new Branch(new Owner(_owner), new Region(_region, 0));
        _shown = branch;
        if (fades && FadeFor(branch, 0) is { } fade)
        {
            branch.Region.SetFade(0);
            fade.Target = 1;
        }
        branch.Owner.Run(() => Builder.Fill(branch.Region, content));
    }

    /// <summary>Fades <paramref name="branch"/> out, inert, and disposes it once it has.</summary>
    private void Leave(Branch branch)
    {
        if (FadeFor(branch, 1) is not { } fade)
        {
            Remove(branch);
            return;
        }
        branch.Leaving = true;
        _leaving.Add(branch);
        branch.Region.Leave();
        fade.Target = 0;
        // Already faded out (it was still coming in from nothing): gone at once.
        if (!fade.IsMoving) Remove(branch);
    }

    /// <summary>The animation fading <paramref name="branch"/>, made at <paramref name="opacity"/> if it has none; null out of a window.</summary>
    private Animation<float>? FadeFor(Branch branch, float opacity)
    {
        if (branch.Fade is { } fade) return fade;
        if (_region.Window is not { } window) return null;
        fade = new Animation<float>(window, opacity, _transition.Duration, _transition.Easing,
            static (from, to, t) => Interpolate.Number(from, to, t), "a branch fading in or out");
        fade.ValueChanged += branch.Region.SetFade;
        fade.Arrived += () =>
        {
            if (branch.Leaving) Remove(branch);
        };
        branch.Fade = fade;
        return fade;
    }

    private void Remove(Branch branch)
    {
        branch.Fade?.Dispose();
        branch.Owner.Dispose();
        _region.Remove(branch.Region);
        if (branch.Leaving) _leaving.Remove(branch);
    }

    /// <summary>The block that made it went: its branches went with the block's owner; their fades stop.</summary>
    private void Dispose()
    {
        _disposed = true;
        _shown?.Fade?.Dispose();
        foreach (var branch in _leaving) branch.Fade?.Dispose();
        _leaving.Clear();
        _shown = null;
    }

    private sealed class Branch(Owner owner, Region region)
    {
        public Owner Owner { get; } = owner;

        public Region Region { get; } = region;

        public Animation<float>? Fade { get; set; }

        public bool Leaving { get; set; }
    }
}
