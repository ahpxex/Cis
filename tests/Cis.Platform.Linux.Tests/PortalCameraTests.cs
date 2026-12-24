using System.Net.Sockets;
using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A sandboxed app's camera: listed and shown on the PipeWire connection the desktop portal's Camera gives it. The
/// portal is the test's, and so is the PipeWire behind it (<see cref="PrivatePipeWire"/>), where a video source of one
/// color is the camera; the machine's own cameras and PipeWire are never touched.
/// </summary>
/// <remarks>Skipped where PipeWire or its GStreamer plugin isn't installed, unless <c>CIS_REQUIRE_SCREENCAST=1</c>.</remarks>
public sealed class PortalCameraTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("cis-camera-").FullName;
    private DesktopFixture _desktop = null!;
    private PrivatePipeWire _pipeWire = null!;

    public async ValueTask InitializeAsync()
    {
        if (PrivatePipeWire.Missing() is { } missing)
        {
            if (Environment.GetEnvironmentVariable("CIS_REQUIRE_SCREENCAST") == "1") Assert.Fail($"{missing}, and CIS_REQUIRE_SCREENCAST is set.");
            Assert.Skip($"{missing}: the portal's camera can't be run here.");
        }
        _desktop = await DesktopFixture.StartAsync();
        _pipeWire = new PrivatePipeWire(_directory, _desktop.Bus);
        await _pipeWire.StartAsync();
    }

    public ValueTask DisposeAsync()
    {
        _pipeWire?.Dispose();
        _desktop?.Dispose();
        Directory.Delete(_directory, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_portals_camera_is_listed_and_shown_and_told_when_it_goes()
    {
        await StartCameraAsync("cis-test-camera", 0xFF3366CC);
        // A screen another app shares is a video source too, and none of the camera permission's.
        _pipeWire.StartSource("cis-shared-screen", 0xFF000000);
        _ = await _pipeWire.FindNodeAsync("cis-shared-screen");
        using var portal = await StartPortalAsync(call => Connect(call));
        using var media = CreateMedia();
        var ui = _desktop.Ui;

        // On the UI thread, which the answers so can't come through.
        var camera = Assert.Single(await ui.Run(() => media.Cameras));
        Assert.Equal("cis-test-camera", camera.Id);
        var surface = new VideoSurface();
        using (var session = await ui.Run(() => media.StartCamera(surface)))
        {
            Assert.Equal(camera, session.Camera);
            await BusChecks.Until(() => Shows(surface, 0x33, 0x66, 0xCC), "the camera's pictures");
            Assert.Null(session.Error);
            // A camera plugged in shows up; and the one unplugged stops its session, said why.
            await StartCameraAsync("cis-other-camera", 0xFFCC6633);
            await BusChecks.Until(() => ui.Run(() => media.Cameras.Count == 2), "the second camera");
            _pipeWire.StopSource("cis-test-camera");
            await BusChecks.Until(() => ui.Run(() => !session.IsRunning), "the session to stop with its camera");
            Assert.False(string.IsNullOrEmpty(session.Error));
            await ui.Run(session.Dispose);
        }
        await BusChecks.Until(() => ui.Run(() => media.Cameras is [{ Id: "cis-other-camera" }]), "the camera to leave the list");
        // One connection to follow the cameras, and the session's own.
        Assert.Equal(2, portal.Calls.Count);
    }

    [Fact]
    public async Task A_camera_hidden_and_allowed_again_on_the_connection_is_listed_so_and_can_be_shown()
    {
        await StartCameraAsync("cis-test-camera", 0xFF3366CC);
        await StartCameraAsync("cis-other-camera", 0xFFCC6633);
        using var portal = await StartPortalAsync(call => Connect(call));
        using var media = CreateMedia();
        var ui = _desktop.Ui;
        Assert.Equal(2, await ui.Run(() => media.Cameras.Count));

        // The session manager says what the app may see once it is connected, and may change it.
        var client = await _pipeWire.FindOwnClientAsync();
        var node = await _pipeWire.FindNodeAsync("cis-test-camera");
        for (var i = 0; i < 3; i++)
        {
            await _pipeWire.SetPermissionAsync(client, node, visible: false);
            await BusChecks.Until(() => ui.Run(() => media.Cameras is [{ Id: "cis-other-camera" }]), "the camera to be hidden");
            await _pipeWire.SetPermissionAsync(client, node, visible: true);
            await BusChecks.Until(() => ui.Run(() => media.Cameras.Count == 2), "the camera to be back");
        }
        var surface = new VideoSurface();
        using var session = await ui.Run(() => media.StartCamera(surface, media.Cameras.Single(camera => camera.Id == "cis-test-camera")));
        await BusChecks.Until(() => Shows(surface, 0x33, 0x66, 0xCC), "the camera's pictures");
        await ui.Run(session.Dispose);
    }

    [Fact]
    public async Task A_session_stops_with_pipewire_and_a_restarted_one_is_connected_to_again()
    {
        await StartCameraAsync("cis-test-camera", 0xFF3366CC);
        using var portal = await StartPortalAsync(call => Connect(call));
        using var media = CreateMedia();
        var ui = _desktop.Ui;
        var surface = new VideoSurface();
        var session = await ui.Run(() => media.StartCamera(surface));
        await BusChecks.Until(() => surface.HasFrame, "the camera's pictures");

        _pipeWire.Stop();
        await BusChecks.Until(() => ui.Run(() => !session.IsRunning), "the session to stop with PipeWire");
        Assert.False(string.IsNullOrEmpty(session.Error));
        await _pipeWire.StartAsync();
        await StartCameraAsync("cis-test-camera", 0xFFCC6633);
        var again = new VideoSurface();
        // The old session isn't disposed of yet, and its connection isn't mistaken for the new one.
        var second = await ui.Run(() => media.StartCamera(again));
        await BusChecks.Until(() => Shows(again, 0xCC, 0x66, 0x33), "the camera's pictures on the new connection");
        await ui.Run(() =>
        {
            session.Dispose();
            second.Dispose();
        });
        Assert.Equal(4, portal.Calls.Count);
    }

    [Fact]
    public async Task What_the_portal_refuses_is_said_and_asked_again_the_next_time()
    {
        await StartCameraAsync("cis-test-camera", 0xFF3366CC);
        var refuses = true;
        using var portal = await StartPortalAsync(call =>
        {
            if (Volatile.Read(ref refuses)) call.ReplyError("org.freedesktop.portal.Error.NotAllowed", "Permission denied");
            else Connect(call);
        });
        using var media = CreateMedia();
        var refused = await _desktop.Ui.Run(() => Assert.Throws<InvalidOperationException>(() => media.StartCamera(new VideoSurface())));
        Assert.Contains("Permission denied", refused.Message, StringComparison.Ordinal);
        Volatile.Write(ref refuses, false);
        Assert.Single(await _desktop.Ui.Run(() => media.Cameras));
    }

    private async Task StartCameraAsync(string name, uint argb)
    {
        _pipeWire.StartSource(name, argb, isCamera: true);
        _ = await _pipeWire.FindNodeAsync(name);
    }

    private LinuxMedia CreateMedia() => LinuxMedia.TryCreate(() => _desktop.Ui.Dispatcher, static _ => PermissionStatus.Granted, static () => true,
        new PortalCameras(async () =>
        {
            using var bus = await _desktop.Bus.ConnectAsync();
            return await CameraPortal.OpenPipeWireRemoteAsync(bus);
        }), out var why) ?? throw new InvalidOperationException(why);

    private Task<FakeDesktopPortal> StartPortalAsync(Action<DBusMethodCall> answer) => FakeDesktopPortal.StartAsync(_desktop.Bus,
        new FakePortalInterface(PortalInterfaces.Camera, 1, new FakePortalMethod("OpenPipeWireRemote", "a{sv}", MakesRequest: false, OutSignature: "h") { Answer = (_, call) => answer(call) }));

    // A new connection to the test's PipeWire, as the portal hands one over.
    private void Connect(DBusMethodCall call)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(_pipeWire.Socket));
        var reply = call.CreateReply("h");
        reply.WriteUnixFd(new SafeFileHandle(socket.Handle, ownsHandle: false));
        call.Reply(reply);
    }

    private static bool Shows(VideoSurface surface, byte red, byte green, byte blue)
    {
        if (surface.Acquire() is not { } frame) return false;
        try
        {
            return frame is { Width: 320, Height: 200 } && Near(frame.GetPixel(160, 100), Color.FromRgba(red, green, blue, 255));
        }
        finally
        {
            MediaTests.ReleaseFrame(frame);
        }

        static bool Near(Color a, Color b) => MathF.Abs(a.R - b.R) < 0.03f && MathF.Abs(a.G - b.G) < 0.03f && MathF.Abs(a.B - b.B) < 0.03f;
    }
}
