namespace Cis.Platform.Linux;

/// <summary>The primary selection, the app's own kinds of data, and the drags under way.</summary>
public sealed partial class LinuxPlatform
{
    private readonly HashSet<string> _dataTypes = new(StringComparer.Ordinal);

    /// <summary>The primary selection, where the compositor has the protocol for it; null where it hasn't.</summary>
    public IClipboard? PrimarySelection => _wayland is { } wayland ? wayland.PrimarySelection : throw new InvalidOperationException("The platform is not running.");

    /// <summary>
    /// Registers the app's own kinds of data its views take dropped on them: a drag from another client offering them
    /// (as <c>application/x-</c> and the type) comes to the views with them.
    /// </summary>
    public void RegisterDataTypes(IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't a kind of data an app names: reverse DNS, as 'com.example.note'.", nameof(types));
        }
        foreach (var type in types) _dataTypes.Add(type);
    }

    /// <summary>The app's own kinds of data its views take from drags of other clients (<see cref="RegisterDataTypes"/>).</summary>
    internal IReadOnlySet<string> DataTypes => _dataTypes;

    /// <summary>The drag the app started that the compositor runs, until it is dropped or given up.</summary>
    internal WaylandDragSession? DragOut { get; set; }

    /// <summary>The drag the app started from automation's mouse that follows it (<see cref="InAppDrag"/>), until it is dropped or given up.</summary>
    internal InAppDrag? InAppDrag { get; set; }

    /// <summary>The app stops: the drags it started are given up with it.</summary>
    private void EndDrags()
    {
        InAppDrag?.Cancel();
        InAppDrag = null;
        DragOut?.Cancel();
        DragOut = null;
    }
}
