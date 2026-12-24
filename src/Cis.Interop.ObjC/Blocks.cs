using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// A block for APIs that call it only during the call they are given it in (<c>enumerateObjectsUsingBlock:</c>).
/// </summary>
/// <remarks>
/// A <see cref="NativeBlock"/> is laid out as a <em>global</em> block (<c>BLOCK_IS_GLOBAL</c>): the runtime treats
/// copy and release as no-ops, so the native memory stays owned by this object and must outlive every use, including
/// the release a callee makes after calling it. Where the callee keeps the block past the call (a completion handler),
/// nothing tells when that last use is: use an <see cref="EscapingBlock"/> there.
/// The block's invoke function receives the block pointer first; <see cref="Context"/> lets it find its state.
/// </remarks>
internal sealed unsafe class NativeBlock : IDisposable
{
    private const int BlockIsGlobal = 1 << 28;

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockDescriptor
    {
        public nuint Reserved;
        public nuint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockLiteral
    {
        public nint Isa;
        public int Flags;
        public int Reserved;
        public nint Invoke;
        public BlockDescriptor* Descriptor;
        // Extra field after the ABI-defined header; ignored by the runtime because the block is global.
        public nint Context;
    }

    private static readonly nint s_globalBlockIsa =
        NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock");

    private BlockLiteral* _block;

    /// <param name="invoke">Unmanaged function whose first parameter is the block pointer.</param>
    /// <param name="context">Arbitrary value readable from the invoke function via <see cref="GetContext"/>.</param>
    public NativeBlock(nint invoke, nint context)
    {
        _block = (BlockLiteral*)NativeMemory.AllocZeroed((nuint)(sizeof(BlockLiteral) + sizeof(BlockDescriptor)));
        var descriptor = (BlockDescriptor*)(_block + 1);
        descriptor->Size = (nuint)sizeof(BlockLiteral);
        _block->Isa = s_globalBlockIsa;
        _block->Flags = BlockIsGlobal;
        _block->Invoke = invoke;
        _block->Descriptor = descriptor;
        _block->Context = context;
    }

    public nint Handle => (nint)_block;

    public nint Context => _block->Context;

    /// <summary>Reads the context of the block passed to an invoke function.</summary>
    public static nint GetContext(nint block) => ((BlockLiteral*)block)->Context;

    public void Dispose()
    {
        if (_block != null)
        {
            NativeMemory.Free(_block);
            _block = null;
        }
    }
}

/// <summary>
/// A block a callee may keep past the call it is given it in, such as a completion handler: a heap block whose
/// references the blocks runtime counts, so it lives exactly as long as someone holds it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> lays the block out as a stack block and has the runtime copy it to the heap
/// (<c>_Block_copy</c>), which gives the caller one reference. The callee copies it to keep it and releases it when
/// done (AppKit does so right after calling a completion handler); the caller releases its own reference with
/// <see cref="Release"/> once it handed the block over. When the last reference goes, the runtime frees the block and
/// calls its dispose helper, which frees the <see cref="GCHandle"/> the block holds as its context.
/// </para>
/// <para>
/// The invoke function receives the block pointer first; <see cref="GetTarget"/> finds the object the handle holds.
/// It must not throw: exceptions can't cross into the native caller.
/// </para>
/// </remarks>
internal static unsafe partial class EscapingBlock
{
    private const int BlockHasCopyDispose = 1 << 25;

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor
    {
        public nuint Reserved;
        public nuint Size;
        public nint Copy;
        public nint Dispose;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Literal
    {
        public nint Isa;
        public int Flags;
        public int Reserved;
        public nint Invoke;
        public Descriptor* Descriptor;
        // Captured state after the ABI-defined header; the runtime copies it with the rest (Descriptor.Size).
        public nint Context;
    }

    private static readonly nint s_libSystem = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
    private static readonly nint s_stackBlockIsa = NativeLibrary.GetExport(s_libSystem, "_NSConcreteStackBlock");

    // Shared by every block and never freed: a descriptor must outlive the blocks that point at it.
    private static readonly Descriptor* s_descriptor = CreateDescriptor();

    private static Descriptor* CreateDescriptor()
    {
        var descriptor = (Descriptor*)NativeMemory.AllocZeroed((nuint)sizeof(Descriptor));
        descriptor->Size = (nuint)sizeof(Literal);
        descriptor->Copy = (nint)(delegate* unmanaged<nint, nint, void>)&CopyHelper;
        descriptor->Dispose = (nint)(delegate* unmanaged<nint, void>)&DisposeHelper;
        return descriptor;
    }

    /// <summary>
    /// Creates a heap block calling <paramref name="invoke"/>, holding <paramref name="target"/> through a new
    /// <see cref="GCHandle"/> until the runtime frees it. The caller owns one reference: <see cref="Release"/> it.
    /// </summary>
    /// <param name="invoke">Unmanaged function whose first parameter is the block pointer.</param>
    public static nint Create(nint invoke, object target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var handle = GCHandle.Alloc(target);
        var literal = new Literal
        {
            Isa = s_stackBlockIsa,
            Flags = BlockHasCopyDispose,
            Invoke = invoke,
            Descriptor = s_descriptor,
            Context = GCHandle.ToIntPtr(handle),
        };
        var block = _Block_copy(&literal);
        if (block == 0)
        {
            handle.Free();
            throw new InvalidOperationException("The blocks runtime couldn't copy a block to the heap.");
        }
        return block;
    }

    /// <summary>Releases a reference to a block from <see cref="Create"/>; the last one frees it.</summary>
    public static void Release(nint block) => _Block_release(block);

    /// <summary>The object a block from <see cref="Create"/> holds, for its invoke function.</summary>
    public static object GetTarget(nint block) => GCHandle.FromIntPtr(((Literal*)block)->Context).Target!;

    // The stack literal is copied to the heap once, with its context: the handle moves with it, as the literal itself
    // is never freed by the runtime (nor used again).
    [UnmanagedCallersOnly]
    private static void CopyHelper(nint destination, nint source)
    {
    }

    [UnmanagedCallersOnly]
    private static void DisposeHelper(nint block)
    {
        try
        {
            var context = ((Literal*)block)->Context;
            if (context != 0) GCHandle.FromIntPtr(context).Free();
        }
        catch (Exception ex)
        {
            // Only a block freed twice could get here, and nothing can be thrown into the blocks runtime: the memory is
            // corrupt, so the process ends here rather than run on.
            Environment.FailFast("A block's handle couldn't be freed: the block was freed twice.", ex);
        }
    }

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    private static partial nint _Block_copy(Literal* block);

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    private static partial void _Block_release(nint block);
}

/// <summary>
/// Calls a block the system gave the app to call (a delegate method's completion handler), by the function its
/// literal points at: the block ABI passes the block itself first, then the block's arguments.
/// </summary>
internal static unsafe partial class BlockInvoke
{
    // Isa, then Flags and Reserved (an int each), then the invoke function.
    private static nint FunctionOf(nint block) => *(nint*)((byte*)block + sizeof(nint) + (2 * sizeof(int)));

    /// <summary>Calls a <c>void (^)(void)</c> block.</summary>
    public static void Call(nint block)
    {
        if (block == 0) return;
        ((delegate* unmanaged<nint, void>)FunctionOf(block))(block);
    }

    /// <summary>Calls a <c>void (^)(BOOL)</c> block.</summary>
    public static void Call(nint block, bool value)
    {
        if (block == 0) return;
        ((delegate* unmanaged<nint, byte, void>)FunctionOf(block))(block, value ? (byte)1 : (byte)0);
    }

    /// <summary>Calls a <c>void (^)(id)</c> block, or one of an <c>NSInteger</c>, which is passed alike.</summary>
    public static void Call(nint block, nint value)
    {
        if (block == 0) return;
        ((delegate* unmanaged<nint, nint, void>)FunctionOf(block))(block, value);
    }

    /// <summary>
    /// Keeps a block the system gave past the call it came in, to be answered later: +1 on the copy returned, which may
    /// be another block than the one given (one on the caller's stack). <see cref="Release"/> it once called.
    /// </summary>
    public static nint Keep(nint block) => block == 0 ? 0 : _Block_copy(block);

    /// <summary>Lets go of a block <see cref="Keep"/> returned.</summary>
    public static void Release(nint block)
    {
        if (block != 0) _Block_release(block);
    }

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    private static partial nint _Block_copy(nint block);

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    private static partial void _Block_release(nint block);

    /// <summary>Calls a <c>void (^)(NSUInteger)</c> block (an options value, a status).</summary>
    public static void Call(nint block, nuint value)
    {
        if (block == 0) return;
        ((delegate* unmanaged<nint, nuint, void>)FunctionOf(block))(block, value);
    }
}
