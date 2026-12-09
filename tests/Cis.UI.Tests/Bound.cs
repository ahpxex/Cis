namespace Cis.UI.Tests;

/// <summary>
/// Binds a property of an element made directly, in one expression: what the control functions do for apps
/// (<c>Label(() => ...)</c>, <c>visible: Bind(...)</c>), for tests that build trees of elements themselves.
/// </summary>
internal static class Bound
{
    /// <summary>Sets what <paramref name="value"/> returns with <paramref name="apply"/>, again whenever what it read changes, for as long as the element lives.</summary>
    public static T With<T, TValue>(this T element, Func<TValue> value, Action<T, TValue> apply)
        where T : Element
    {
        element.Bind(value, v => apply(element, v));
        return element;
    }
}
