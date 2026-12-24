using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

internal sealed unsafe partial class LinuxView
{
    private readonly CommittedSizes _committedSizes = new();

    /// <summary>
    /// The frame just committed gave the window its size: remembered until the compositor's answer to it, if it sends
    /// one, has come.
    /// </summary>
    private void WaitForAnswer(bool isOwn)
    {
        _committedSizes.Add(_size, isOwn);
        _ = new SizeAnswered(this);
    }

    /// <summary>The answer to the oldest size committed has come, if one was to: the window has the size the compositor said last.</summary>
    private void OnSizeAnswered()
    {
        if (_committedSizes.Settle() is not { } size) return;
        _size = Offered(size);
        if (!_maximized && !_fullScreen) _floatingSize = _size;
        if (!UpdateMetrics()) return;
        TellPlacement();
        if (_closed) return;
        _frameRequested = true;
        if (!Visible) return;
        ProduceFrame(synchronous: true);
        if (!_closed) WaitForAnswer(isOwn: false);
    }

    /// <summary>
    /// Waits until an answer to what was committed has come if it was to: two rounds to the compositor and back. It
    /// handles the commit before the first round's request, but may send the configure only once it is through with
    /// what it read (wlroots does), after the first round's reply; the second's comes behind it.
    /// </summary>
    private sealed class SizeAnswered : WlCallback.IEvents
    {
        private readonly LinuxView _view;
        private bool _again;

        public SizeAnswered(LinuxView view)
        {
            _view = view;
            Ask();
        }

        private void Ask() => WlCallback.Listen(WlDisplay.Sync(_view._wayland.Display), this);

        void WlCallback.IEvents.Done(nint proxy, uint callbackData)
        {
            WaylandProxies.Destroy(proxy);
            if (_view._closed) return;
            if (_again)
            {
                _view.OnSizeAnswered();
                return;
            }
            _again = true;
            Ask();
        }
    }
}
