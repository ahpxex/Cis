using System.Text.Json;

namespace Cis.DevTools;

/// <summary>One element in detail, as the <c>element</c> command gives it.</summary>
public sealed class ElementDetails
{
    private ElementDetails(long id, string type, string? name, string path, Rect bounds, ElementBox box,
        IReadOnlyList<ElementProperty> properties, IReadOnlyList<ElementBinding> bindings, string text)
    {
        Id = id;
        Type = type;
        Name = name;
        Path = path;
        Bounds = bounds;
        Box = box;
        Properties = properties;
        Bindings = bindings;
        Text = text;
    }

    public long Id { get; }

    public string Type { get; }

    public string? Name { get; }

    /// <summary>Where it is, written as the layout description writes it ("Grid > Box[0] > Button \"Save\"[1]").</summary>
    public string Path { get; }

    public Rect Bounds { get; }

    public ElementBox Box { get; }

    /// <summary>Its properties, in groups ("Layout", "Look", "State", "Accessibility", and its kind's own first).</summary>
    public IReadOnlyList<ElementProperty> Properties { get; }

    /// <summary>What is bound to signals: what each binding sets, how often it ran, how many values it reads.</summary>
    public IReadOnlyList<ElementBinding> Bindings { get; }

    /// <summary>All of it as text, as <c>cis-automate element</c> prints it: what copying the details gives.</summary>
    public string Text { get; }

    /// <summary>The details in an <c>element</c> reply.</summary>
    /// <exception cref="FormatException">The reply isn't one.</exception>
    public static ElementDetails Read(JsonElement reply)
    {
        if (!reply.TryGetProperty("element", out var json)) throw new FormatException("The reply has no \"element\".");
        var properties = new List<ElementProperty>();
        foreach (var property in json.GetProperty("properties").EnumerateArray())
        {
            properties.Add(new ElementProperty(property.GetProperty("group").GetString() ?? "", property.GetProperty("name").GetString() ?? "",
                property.GetProperty("value").GetString() ?? ""));
        }
        var bindings = new List<ElementBinding>();
        foreach (var binding in json.GetProperty("bindings").EnumerateArray())
        {
            bindings.Add(new ElementBinding(binding.GetProperty("sets").GetString() ?? "", binding.GetProperty("runs").GetInt32(),
                binding.GetProperty("reads").GetInt32()));
        }
        var box = json.GetProperty("box");
        return new ElementDetails(
            json.GetProperty("id").GetInt64(),
            json.GetProperty("type").GetString() ?? "",
            json.TryGetProperty("name", out var name) ? name.GetString() : null,
            json.GetProperty("path").GetString() ?? "",
            ElementTree.ReadRect(json.GetProperty("bounds")),
            new ElementBox(Sides(box.GetProperty("margin")), box.GetProperty("border").GetSingle(), Sides(box.GetProperty("padding")),
                ElementTree.ReadRect(box.GetProperty("outer")), ElementTree.ReadRect(box.GetProperty("content"))),
            properties, bindings,
            reply.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "");

        static Thickness Sides(JsonElement json) => new(json[0].GetSingle(), json[1].GetSingle(), json[2].GetSingle(), json[3].GetSingle());
    }
}

/// <summary>A property of an element: its group, its name and its value as text.</summary>
public sealed record ElementProperty(string Group, string Name, string Value);

/// <summary>A binding of an element: what it sets, how many times it ran, how many signals it reads.</summary>
public sealed record ElementBinding(string Sets, int Runs, int Reads);

/// <summary>
/// An element's box as browser developer tools show it: its margin, border width and padding, and in the window the
/// rectangle with its margin (<paramref name="Outer"/>) and the one within its padding (<paramref name="Content"/>).
/// </summary>
public sealed record ElementBox(Thickness Margin, float Border, Thickness Padding, Rect Outer, Rect Content);
