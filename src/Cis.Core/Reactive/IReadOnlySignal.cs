namespace Cis.Reactive;

/// <summary>A readable reactive value. Reading <see cref="Value"/> inside a computation subscribes it.</summary>
public interface IReadOnlySignal<out T>
{
    /// <summary>The current value; tracked as a dependency of the running computation.</summary>
    T Value { get; }

    /// <summary>The current value without creating a dependency.</summary>
    T Peek();
}
