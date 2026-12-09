using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC.Tests;

/// <summary>Classes defined at runtime, blocks and run loop sources: the paths where native code calls back into C#.</summary>
public unsafe class RuntimeTests
{
    private sealed class Counter
    {
        public int Value;
    }

    private static string UniqueName(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    // ---- classes ---------------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static nint IncrementAndGet(nint self, nint sel)
    {
        try
        {
            var counter = s_counterClass!.GetPeer<Counter>(self);
            return counter is null ? -1 : ++counter.Value;
        }
        catch
        {
            return -2;
        }
    }

    [UnmanagedCallersOnly]
    private static nint DescriptionOverride(nint self, nint sel)
    {
        try
        {
            // Wrap the superclass's description to prove super sends reach NSObject's implementation.
            var inherited = NSString.ToManaged(Msg.SendSuper(self, s_counterClass!.SuperClass, sel));
            return NSString.Create($"Counter<{inherited.StartsWith('<')}>");
        }
        catch
        {
            return 0;
        }
    }

    private static ObjCClass? s_counterClass;
    private static readonly Lock s_classLock = new();

    private static ObjCClass CounterClass()
    {
        lock (s_classLock)
        {
            return s_counterClass ??= new ObjCClassBuilder(UniqueName("CisTestCounter"), "NSObject")
                .AddMethod("cisIncrement", (nint)(delegate* unmanaged<nint, nint, nint>)&IncrementAndGet, "q@:")
                .AddMethod("description", (nint)(delegate* unmanaged<nint, nint, nint>)&DescriptionOverride, "@@:")
                .AddProtocol("NSObject")
                .Register();
        }
    }

    [Fact]
    public void Runtime_class_methods_reach_the_managed_peer()
    {
        var cls = CounterClass();
        var counter = new Counter();
        var obj = cls.CreateInstance(counter);
        try
        {
            Assert.Equal(1, (int)Msg.Send(obj, Sel.Get("cisIncrement")));
            Assert.Equal(2, (int)Msg.Send(obj, Sel.Get("cisIncrement")));
            Assert.Equal(2, counter.Value);
            Assert.Same(counter, cls.GetPeer<Counter>(obj));

            cls.ClearPeer(obj);
            Assert.Null(cls.GetPeer<Counter>(obj));
            Assert.Equal(-1, (int)Msg.Send(obj, Sel.Get("cisIncrement")));
        }
        finally
        {
            cls.ClearPeer(obj);
            ObjCRuntime.objc_release(obj);
        }
    }

    [Fact]
    public void Overrides_can_call_the_superclass()
    {
        var cls = CounterClass();
        var obj = cls.CreateInstance(new Counter());
        try
        {
            using var pool = AutoreleasePool.Push();
            Assert.Equal("Counter<True>", NSString.ToManaged(Msg.Send(obj, Sel.Get("description"))));
            Assert.True(Msg.SendBool(obj, Sel.Get("conformsToProtocol:"), ObjCRuntime.objc_getProtocol("NSObject")));
        }
        finally
        {
            cls.ClearPeer(obj);
            ObjCRuntime.objc_release(obj);
        }
    }

    [Fact]
    public void Class_names_cannot_be_registered_twice()
    {
        Assert.Throws<InvalidOperationException>(() => new ObjCClassBuilder("NSObject", "NSObject"));
        Assert.Throws<InvalidOperationException>(() => new ObjCClassBuilder(UniqueName("CisTest"), "NSObject").AddProtocol("CisNoSuchProtocol"));
    }

    // ---- blocks ----------------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void SumNumbers(nint block, nint obj, nuint index, byte* stop)
    {
        try
        {
            var state = (double*)NativeBlock.GetContext(block);
            *state += Msg.SendDouble(obj, Sel.Get("doubleValue")) * (index + 1);
            if (index == 1) *stop = 1;
        }
        catch
        {
            *stop = 1;
        }
    }

    [Fact]
    public void Blocks_are_invoked_with_their_context()
    {
        using var pool = AutoreleasePool.Push();
        var items = stackalloc nint[3];
        for (var i = 0; i < 3; i++) items[i] = Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithDouble:"), 10.0 * (i + 1));
        var array = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObjects:count:"), items, 3);

        var sum = 0.0;
        using var block = new NativeBlock((nint)(delegate* unmanaged<nint, nint, nuint, byte*, void>)&SumNumbers, (nint)(&sum));
        Msg.SendVoid(array, Sel.Get("enumerateObjectsUsingBlock:"), block.Handle);

        // 10 * 1 + 20 * 2, then the block sets *stop at index 1.
        Assert.Equal(50.0, sum);
    }

    [UnmanagedCallersOnly]
    private static void CountRun(nint block)
    {
        try
        {
            Interlocked.Increment(ref ((Counter)EscapingBlock.GetTarget(block)).Value);
        }
        catch
        {
            // Nothing may cross into the caller; the count shows the failure.
        }
    }

    [Fact]
    public void Escaping_blocks_live_while_a_callee_keeps_them_and_let_their_target_go_after()
    {
        var target = HandOver();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        // The queue copied the block, ran it on its thread and released it; with the caller's reference released too,
        // the runtime freed the block and its handle to the target.
        Assert.False(target.IsAlive);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference HandOver()
        {
            var counter = new Counter();
            using var pool = AutoreleasePool.Push();
            var queue = Msg.Send(ObjCRuntime.GetClass("NSOperationQueue"), Sel.Get("new"));
            var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, void>)&CountRun, counter);
            Msg.SendVoid(queue, Sel.Get("addOperationWithBlock:"), block);
            // Handed over: the queue holds it now, whether or not it already ran.
            EscapingBlock.Release(block);
            Msg.SendVoid(queue, Sel.Get("waitUntilAllOperationsAreFinished"));
            ObjCRuntime.objc_release(queue);
            Assert.Equal(1, Volatile.Read(ref counter.Value));
            return new WeakReference(counter);
        }
    }

    // ---- run loop sources ------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void PerformSource(nint info)
    {
        try
        {
            ((Counter)GCHandle.FromIntPtr(info).Target!).Value++;
        }
        catch
        {
            // Nothing can propagate across the native boundary.
        }
    }

    [Fact]
    public void Signaled_run_loop_sources_perform_on_the_run_loop_thread()
    {
        var counter = new Counter();
        var handle = GCHandle.Alloc(counter);
        var context = new CoreFoundation.CFRunLoopSourceContext
        {
            Info = GCHandle.ToIntPtr(handle),
            Perform = &PerformSource,
        };
        var source = CoreFoundation.CFRunLoopSourceCreate(0, 0, &context);
        var runLoop = CoreFoundation.CFRunLoopGetCurrent();
        try
        {
            CoreFoundation.CFRunLoopAddSource(runLoop, source, CoreFoundation.DefaultMode);
            CoreFoundation.CFRunLoopSourceSignal(source);
            const int HandledSource = 4; // kCFRunLoopRunHandledSource
            Assert.Equal(HandledSource, CoreFoundation.CFRunLoopRunInMode(CoreFoundation.DefaultMode, 1.0, 1));
            Assert.Equal(1, counter.Value);
        }
        finally
        {
            CoreFoundation.CFRunLoopRemoveSource(runLoop, source, CoreFoundation.DefaultMode);
            CoreFoundation.CFRunLoopSourceInvalidate(source);
            CoreFoundation.CFRelease(source);
            handle.Free();
        }
    }
}
