namespace Cis.UI;

/// <summary>
/// Marks a parameter whose delegate is run as a content block: the control functions may be called in a lambda passed
/// to it, as in a <see cref="Content"/> block. For a component's own parameters of another delegate type than
/// <see cref="Content"/>, which is always a block: a template given the item it builds for
/// (<c>[ContentBlock] Action&lt;Book&gt; tile</c>).
/// </summary>
/// <remarks>
/// The Cis analyzers read it: a control function called in a lambda that isn't a block (an event handler, a
/// <c>Bind</c>, a callback that runs later) is an error, since no block is being built when it runs.
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ContentBlockAttribute : Attribute;

/// <summary>
/// Marks a method that works only while a content block is being built: it adds an element to the block, or reads or
/// ties something to it (<see cref="Markup.UseTheme"/>, <see cref="Markup.OnCleanup"/>). The control functions are
/// marked; a component the app writes can be too, so calling it where no block is built is reported like calling one.
/// </summary>
/// <remarks>
/// The Cis analyzers read it: such a call in a lambda that isn't a block is an error, and a method body that makes
/// such a call directly builds, so reading a signal's <c>Value</c> there is reported (it is read once, not followed).
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequiresContentBlockAttribute : Attribute;
