using Cis.Core.Tests;
using Cis.Threading;

namespace Cis.Platform.Linux.Tests;

/// <summary>When the memory closed windows' renderers freed is given back to the system.</summary>
public sealed class FreedMemoryTests
{
    private readonly ManualClock _clock = new();
    private readonly Dispatcher _dispatcher;
    private int _given;

    public FreedMemoryTests() => _dispatcher = new Dispatcher(() => { }, _clock);

    [Fact]
    public void Windows_that_close_together_are_done_with_in_one_go()
    {
        using var memory = new FreedMemory(_dispatcher, () => _given++);
        Pass(FreedMemory.Delay * 2);
        Assert.Equal(0, _given);

        memory.OnRendererClosed();
        memory.OnRendererClosed();
        Assert.Equal(0, _given);
        Pass(FreedMemory.Delay);
        Assert.Equal(1, _given);

        // Nothing more until another closes.
        Pass(FreedMemory.Delay * 3);
        Assert.Equal(1, _given);
        memory.OnRendererClosed();
        Pass(FreedMemory.Delay);
        Assert.Equal(2, _given);
    }

    [Fact]
    public void Windows_that_keep_closing_dont_put_it_off()
    {
        using var memory = new FreedMemory(_dispatcher, () => _given++);
        for (var i = 0; i < 8; i++)
        {
            memory.OnRendererClosed();
            Pass(FreedMemory.Delay / 2);
        }
        Assert.Equal(4, _given);
    }

    [Fact]
    public void Nothing_is_given_back_once_the_app_ended()
    {
        var memory = new FreedMemory(_dispatcher, () => _given++);
        memory.OnRendererClosed();
        memory.Dispose();
        Pass(FreedMemory.Delay * 2);
        Assert.Equal(0, _given);
    }

    private void Pass(TimeSpan time)
    {
        _clock.Advance(time);
        _dispatcher.RunPending();
    }
}
