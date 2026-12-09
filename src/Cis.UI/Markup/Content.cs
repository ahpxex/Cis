namespace Cis.UI;

/// <summary>
/// A block that builds elements: each control function it calls (<c>Label(...)</c>, <c>StackPanel(...)</c>) adds its
/// element to the panel or slot the block is building, in order.
/// </summary>
/// <example>
/// <code>
/// StackPanel(spacing: 8, content: () => {
///     Label("Name");
///     TextBox(name);
/// });
/// </code>
/// </example>
public delegate void Content();
