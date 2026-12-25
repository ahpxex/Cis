using System.Runtime.InteropServices;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// Memory native code freed goes back to the system, wherever in an arena it lies. Run with no other test beside them:
/// threads share arenas once there are eight for each core, and what another took from this one's end would keep it.
/// </summary>
[Collection(nameof(MemoryTests))]
public sealed unsafe partial class MemoryTests
{
    // Small enough to come from an arena at any setting, and large enough to be more than a thread's cache keeps.
    private const int Block = 64 << 10;

    public MemoryTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "What the C library's allocator keeps is tested with glibc, on Linux.");

    /// <summary>All blocks are freed but for the last, so the arena can't shrink from its end.</summary>
    [Fact]
    public void Memory_freed_in_the_middle_of_an_arena_goes_back_when_asked()
    {
        var blocks = new nint[1024];
        Fill(blocks);
        try
        {
            Free(blocks.AsSpan(0, blocks.Length - 1));
            Assert.True(Libc.ReturnFreedMemory());
            Assert.InRange(InMemory(blocks), 0, 0.1);
        }
        finally
        {
            Free(blocks.AsSpan(blocks.Length - 1));
        }
    }

    /// <summary>
    /// A thread's arena filled and freed to its end, after a large block was freed, which has glibc keep twice its size
    /// there: as a driver compiling shaders leaves it.
    /// </summary>
    [Fact]
    public void Memory_freed_at_an_arenas_end_goes_back_by_itself()
    {
        Assert.True(Libc.KeepLittleFreedMemory());
        // Four, more than the other test can have left in an arena to take them from: at least one is mapped on its own.
        var large = new nint[4];
        foreach (ref var block in large.AsSpan()) block = (nint)NativeMemory.Alloc(24 << 20);
        Free(large);

        var blocks = new nint[512];
        var thread = new Thread(() =>
        {
            // Once before, so that the runtime has compiled all of it: what it takes for that comes from this arena too.
            var few = blocks.AsSpan(0, 2);
            Fill(few);
            Free(few);
            Fill(blocks);
            Free(blocks);
        });
        thread.Start();
        thread.Join();
        Assert.InRange(InMemory(blocks), 0, 0.1);
    }

    private static void Fill(Span<nint> blocks)
    {
        foreach (ref var block in blocks)
        {
            block = (nint)NativeMemory.Alloc(Block);
            new Span<byte>((void*)block, Block).Fill(1);
        }
    }

    private static void Free(ReadOnlySpan<nint> blocks)
    {
        foreach (var block in blocks) NativeMemory.Free((void*)block);
    }

    /// <summary>The part of the blocks' pages that is in memory, whether the blocks are still allocated or not.</summary>
    private static double InMemory(ReadOnlySpan<nint> blocks)
    {
        var page = Environment.SystemPageSize;
        var (pages, present) = (0, 0);
        foreach (var block in blocks)
        {
            // The pages that are wholly the block's.
            for (var p = (block + page - 1) / page * page; p + page <= block + Block; p += page)
            {
                pages++;
                byte there;
                // It fails for a page that isn't mapped any more.
                if (mincore((void*)p, (nuint)page, &there) == 0 && (there & 1) != 0) present++;
            }
        }
        return (double)present / pages;
    }

    /// <summary>Which of the pages from <paramref name="address"/> on are in memory.</summary>
    [LibraryImport("libc")]
    private static partial int mincore(void* address, nuint length, byte* pages);
}

/// <summary>Runs alone; see <see cref="MemoryTests"/>.</summary>
[CollectionDefinition(nameof(MemoryTests), DisableParallelization = true)]
public sealed class MemoryTestsAlone;
