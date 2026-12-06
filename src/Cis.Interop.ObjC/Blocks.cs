using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// Minimal Objective-C block support for APIs that take a completion handler.
/// </summary>
/// <remarks>
/// A <see cref="NativeBlock"/> is laid out as a <em>global</em> block (<c>BLOCK_IS_GLOBAL</c>): the runtime treats
/// copy and release as no-ops, so the native memory stays owned by this object and must outlive every use.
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
