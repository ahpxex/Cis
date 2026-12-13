namespace Cis.UI;

/// <summary>
/// A value a block provides to everything built inside it (<see cref="Markup.Provide{T}"/>) and that the blocks inside
/// read where they are built (<see cref="Markup.Use{T}"/>), however deep: an app's services and the state a part of
/// the window shares, without passing them through every component on the way. The context is the key: make one, as a
/// static field, for each kind of value.
/// </summary>
/// <remarks>
/// <para>
/// It works as the theme does: a part built later (a <see cref="Markup.Show"/>'s branch, a list's row, a popover's
/// panel, a menu, a tab's page) sees what was provided to the block it was declared in, and a nearer provider hides a
/// farther one. The value is read when the block is built, not followed: provide a signal (or an object of signals) for
/// a value that changes.
/// </para>
/// <para>A block nothing provided the context to reads its default.</para>
/// </remarks>
/// <typeparam name="T">The value's type.</typeparam>
/// <param name="defaultValue">What a block reads where nothing provided the context.</param>
/// <param name="name">What it is, for messages.</param>
public sealed class Context<T>(T defaultValue, string? name = null)
{
    /// <summary>What a block reads where nothing provided the context.</summary>
    public T Default { get; } = defaultValue;

    /// <summary>What it is, for messages.</summary>
    public string Name { get; } = name ?? typeof(T).Name;

    public override string ToString() => $"Context({Name})";
}
