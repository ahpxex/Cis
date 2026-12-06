namespace Cis.Reactive;

/// <summary>Entry points for batching, untracked reads and cleanup registration.</summary>
public static class Reactive
{
    /// <summary>Applies several writes as one transaction: effects run once, after <paramref name="action"/> returns.</summary>
    public static void Batch(Action action)
    {
        var rt = ReactiveRuntime.Current;
        rt.BatchDepth++;
        try
        {
            action();
        }
        finally
        {
            rt.BatchDepth--;
        }
        rt.FlushIfIdle();
    }

    /// <summary>Evaluates <paramref name="func"/> without subscribing the running computation to what it reads.</summary>
    public static T Untracked<T>(Func<T> func)
    {
        var rt = ReactiveRuntime.Current;
        var previous = rt.Observer;
        rt.Observer = null;
        try
        {
            return func();
        }
        finally
        {
            rt.Observer = previous;
        }
    }

    /// <inheritdoc cref="Untracked{T}(Func{T})"/>
    public static void Untracked(Action action)
    {
        var rt = ReactiveRuntime.Current;
        var previous = rt.Observer;
        rt.Observer = null;
        try
        {
            action();
        }
        finally
        {
            rt.Observer = previous;
        }
    }

    /// <summary>
    /// Registers <paramref name="cleanup"/> with the running computation (runs before its next execution)
    /// or, outside a computation, with the current owner.
    /// </summary>
    public static void OnCleanup(Action cleanup)
    {
        var rt = ReactiveRuntime.Current;
        if (rt.Observer is { } observer)
        {
            observer.AddCleanup(cleanup);
        }
        else if (rt.Owner is { } owner)
        {
            owner.AddCleanup(cleanup);
        }
        else
        {
            throw new InvalidOperationException("OnCleanup must be called inside a computation or an owner scope.");
        }
    }

    /// <summary>True while a computation is tracking reads on this thread.</summary>
    public static bool IsTracking => ReactiveRuntime.Current.Observer is not null;
}
