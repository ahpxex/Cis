using Cis.Interop.Linux;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// The cameras GStreamer's device providers list (<see cref="IMedia.Cameras"/>): its device monitor's video sources,
/// PipeWire's where PipeWire runs (its provider hides Video4Linux's, whose devices it serves), else Video4Linux's.
/// </summary>
/// <remarks>
/// <para>
/// A camera's id is what its provider names it by while it is connected: PipeWire's node name, or the Video4Linux
/// device's path. Whether it is built in comes from libcamera's location where PipeWire has the camera through
/// libcamera, else from the firmware through the kernel: the first device on the way from the video device to the
/// root of <c>/sys/devices</c> that has a <c>removable</c> attribute (a USB device, a Thunderbolt one) says
/// <c>fixed</c> for a port the firmware describes as built in (an ACPI <c>_PLD</c>, as Windows reads a camera's panel),
/// and anything else for one that can be plugged in; a camera on no such bus (a laptop's MIPI camera) is built in. A
/// camera nothing can be found out about is plugged in, as on Windows.
/// </para>
/// <para>
/// Listing probes the providers (PipeWire answers what it has; Video4Linux opens each device node to read what it is),
/// which asks the user nothing. In a sandbox, that lists only the devices the sandbox shows the app; the cameras are
/// those the desktop portal shows it (<see cref="PortalCameras"/>), and these only where it shows none.
/// </para>
/// </remarks>
internal static unsafe class LinuxCameras
{
    /// <summary>
    /// The cameras connected now, built in first: those <paramref name="portal"/> shows where it is given and has any,
    /// <paramref name="why"/> saying where it can't be read. Any thread.
    /// </summary>
    public static IReadOnlyList<CameraDevice> Discover(PortalCameras? portal, out string? why)
    {
        why = null;
        var cameras = new List<CameraDevice>();
        foreach (var node in portal?.List(out why) ?? [])
        {
            if (Describe(node) is { } camera) Add(camera);
        }
        if (cameras.Count == 0)
        {
            Enumerate((_, camera) =>
            {
                Add(camera);
                return false;
            });
        }
        return BuiltInFirst(cameras);

        void Add(CameraDevice camera)
        {
            if (!cameras.Exists(known => known.Id == camera.Id)) cameras.Add(camera);
        }
    }

    /// <summary>
    /// A source element (a reference of the caller's) that reads <paramref name="camera"/>, or 0 where it isn't
    /// connected or can't be read, <paramref name="why"/> saying more where there is more to say. One of the portal's
    /// is read on <paramref name="connection"/>, which must stay open until the element is gone. PipeWire's source
    /// doesn't say that its camera went (from 1.2 with WirePlumber 0.5), nor that PipeWire did:
    /// <paramref name="gone"/> is called then, on any thread and perhaps more than once, until
    /// <paramref name="following"/> is disposed; it must not wait.
    /// </summary>
    public static nint CreateSource(CameraDevice camera, PortalCameras? portal, Action gone, out SafeFileHandle? connection, out IDisposable? following, out string? why)
    {
        connection = null;
        following = null;
        why = null;
        foreach (var node in portal?.List(out why) ?? [])
        {
            if (Describe(node)?.Id != camera.Id) continue;
            var read = portal!.CreateSource(node, out connection, out why);
            if (read != 0) following = portal.Follow(node, gone);
            return read;
        }
        nint source = 0;
        Enumerate((device, found) =>
        {
            if (found.Id != camera.Id) return false;
            source = GstDevices.CreateElement(device);
            return true;
        });
        if (source != 0) following = Follow(source, gone);
        return source;
    }

    // Null for a source that isn't PipeWire's (a Video4Linux device's fails as it is unplugged).
    private static PipeWireNodes? Follow(nint source, Action gone)
    {
        if (!GLib.HasProperty(source, "target-object"u8) || GLib.GetString(source, "target-object"u8) is not { } serial) return null;
        if (PipeWire.Connect() is not { } connection) return null;
        try
        {
            return PipeWireNodes.Open(connection, node => node["object.serial"] == serial, LinuxPlatform.ReportFailure, _ => gone());
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The cameras in the order given, but the built-in ones first.</summary>
    internal static IReadOnlyList<CameraDevice> BuiltInFirst(IEnumerable<CameraDevice> cameras) =>
        [.. cameras.Where(camera => !camera.IsExternal), .. cameras.Where(camera => camera.IsExternal)];

    // Calls visit with each video source the device monitor lists, and what it is, until visit says it is done.
    private static void Enumerate(Func<nint, CameraDevice, bool> visit) =>
        GstDevices.Visit("Video/Source", device => Describe(device) is { } camera && visit(device, camera));

    // What a device of the monitor's is, or null for one without a name to go by.
    private static CameraDevice? Describe(nint device)
    {
        var name = GLib.TakeUtf8(GStreamer.gst_device_get_display_name(device));
        var properties = GStreamer.gst_device_get_properties(device);
        try
        {
            var read = properties == 0 ? (Func<string, string?>)(_ => null) : field => Gst.String(properties, GLib.Utf8Z(field));
            return Describe(name, read);
        }
        finally
        {
            if (properties != 0) GStreamer.gst_structure_free(properties);
        }
    }

    // A node of PipeWire's, named as GStreamer's provider names its device.
    private static CameraDevice? Describe(PipeWireNode node) => Describe(node["node.description"] ?? node["node.nick"] ?? node["node.name"], property => node[property]);

    private static CameraDevice? Describe(string? name, Func<string, string?> property)
    {
        var id = Id(property) ?? name;
        return string.IsNullOrEmpty(id) ? null : new CameraDevice(id, string.IsNullOrWhiteSpace(name) ? "Camera" : name, IsExternal(property, "/sys"));
    }

    /// <summary>The id a camera's provider names it by: PipeWire's node name, or the device's path.</summary>
    internal static string? Id(Func<string, string?> property) =>
        property("node.name") ?? property("device.path") ?? property("api.v4l2.path") ?? property("object.path");

    /// <summary>
    /// Whether the camera with <paramref name="property"/>'s properties is plugged in rather than built in (see the
    /// remarks), the kernel's devices read under <paramref name="sysfs"/>.
    /// </summary>
    internal static bool IsExternal(Func<string, string?> property, string sysfs)
    {
        switch (property("api.libcamera.location"))
        {
            case "front" or "back":
                return false;
            case "external":
                return true;
        }
        var path = property("api.v4l2.path") ?? property("device.path");
        if (path is not null && path.StartsWith("/dev/video", StringComparison.Ordinal) && IsExternalDevice(sysfs, path["/dev/".Length..]) is { } external)
            return external;
        return true;
    }

    /// <summary>
    /// Whether the Video4Linux device <paramref name="name"/> (<c>video0</c>) sits on a port the firmware doesn't call
    /// built in; null where the kernel doesn't show it under <paramref name="sysfs"/>.
    /// </summary>
    internal static bool? IsExternalDevice(string sysfs, string name)
    {
        if (name.Contains('/', StringComparison.Ordinal)) return null;
        var devices = FontFileRules.RealPath(Path.Join(sysfs, "devices"));
        var device = FontFileRules.RealPath(Path.Join(sysfs, "class", "video4linux", name, "device"));
        if (devices is null || device is null || !FontFileRules.IsUnder(device, devices)) return null;
        for (var directory = device; FontFileRules.IsUnder(directory, devices) && directory != devices; directory = Path.GetDirectoryName(directory)!)
        {
            string removable;
            try
            {
                removable = File.ReadAllText(Path.Join(directory, "removable")).Trim();
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            return removable != "fixed";
        }
        return false;
    }
}
