using Cis.Interop.Linux;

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
/// those on the connection the desktop portal gives it (<see cref="PortalCameras"/>), and these only where it has none.
/// </para>
/// </remarks>
internal static unsafe class LinuxCameras
{
    private static ReadOnlySpan<byte> VideoSource => "Video/Source"u8;

    /// <summary>The cameras connected now, built in first: those on <paramref name="portal"/>'s connection where it is given and has any. Any thread.</summary>
    public static IReadOnlyList<CameraDevice> Discover(PortalCameraRemote? portal = null)
    {
        var cameras = new List<CameraDevice>();
        Enumerate(portal, (_, camera) =>
        {
            if (!cameras.Exists(known => known.Id == camera.Id)) cameras.Add(camera);
            return false;
        });
        return BuiltInFirst(cameras);
    }

    /// <summary>A source element (a reference of the caller's) that reads <paramref name="camera"/>, or 0 where it isn't connected.</summary>
    public static nint CreateSource(CameraDevice camera, PortalCameraRemote? portal = null)
    {
        nint source = 0;
        Enumerate(portal, (device, found) =>
        {
            if (found.Id != camera.Id) return false;
            var element = GStreamer.gst_device_create_element(device, null);
            source = element == 0 ? 0 : GStreamer.gst_object_ref_sink(element);
            return true;
        });
        return source;
    }

    /// <summary>The cameras in the order given, but the built-in ones first.</summary>
    internal static IReadOnlyList<CameraDevice> BuiltInFirst(IEnumerable<CameraDevice> cameras) =>
        [.. cameras.Where(camera => !camera.IsExternal), .. cameras.Where(camera => camera.IsExternal)];

    // Calls visit with each video source the portal's connection has, or without any there the monitor lists, and what
    // it is, until visit says it is done.
    private static void Enumerate(PortalCameraRemote? portal, Func<nint, CameraDevice, bool> visit)
    {
        if (portal is not null && Visit(portal.GetDevices(), visit)) return;
        var monitor = GStreamer.gst_device_monitor_new();
        try
        {
            fixed (byte* classes = VideoSource)
            {
                _ = GStreamer.gst_device_monitor_add_filter(monitor, classes, 0);
            }
            _ = Visit(GStreamer.gst_device_monitor_get_devices(monitor), visit);
        }
        finally
        {
            GStreamer.gst_object_unref(monitor);
        }
    }

    // Visits the video sources among the devices, letting go of the list; whether there was any.
    private static bool Visit(GLib.List* devices, Func<nint, CameraDevice, bool> visit)
    {
        var any = false;
        try
        {
            fixed (byte* classes = VideoSource)
            {
                for (var node = devices; node is not null; node = node->Next)
                {
                    if (GStreamer.gst_device_has_classes(node->Data, classes) == 0 || Describe(node->Data) is not { } camera) continue;
                    any = true;
                    if (visit(node->Data, camera)) break;
                }
            }
            return any;
        }
        finally
        {
            for (var node = devices; node is not null; node = node->Next) GStreamer.gst_object_unref(node->Data);
            if (devices is not null) GLib.g_list_free(devices);
        }
    }

    // What a device of the monitor's is, or null for one without a name to go by.
    private static CameraDevice? Describe(nint device)
    {
        var name = GLib.TakeUtf8(GStreamer.gst_device_get_display_name(device));
        var properties = GStreamer.gst_device_get_properties(device);
        try
        {
            var read = properties == 0 ? (Func<string, string?>)(_ => null) : field => Gst.String(properties, GLib.Utf8Z(field));
            var id = Id(read) ?? name;
            if (string.IsNullOrEmpty(id)) return null;
            return new CameraDevice(id, string.IsNullOrWhiteSpace(name) ? "Camera" : name, IsExternal(read, "/sys"));
        }
        finally
        {
            if (properties != 0) GStreamer.gst_structure_free(properties);
        }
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
