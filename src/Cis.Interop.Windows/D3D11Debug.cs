using System.Text;

namespace Cis.Interop.Windows;

/// <summary>How serious a message of the debug layer is (D3D11_MESSAGE_SEVERITY).</summary>
internal enum D3D11MessageSeverity
{
    Corruption = 0,
    Error = 1,
    Warning = 2,
    Info = 3,
    Message = 4,
}

/// <summary>What <see cref="ID3D11Debug.ReportLiveDeviceObjects"/> tells (D3D11_RLDO_FLAGS).</summary>
[Flags]
internal enum D3D11ReportLiveObjects : uint
{
    Summary = 0x1,
    Detail = 0x2,
    /// <summary>Leaves out the objects the runtime holds for itself, so what is told is what the app holds.</summary>
    IgnoreInternal = 0x4,
}

/// <summary>A message of the debug layer (D3D11_MESSAGE), followed in the same block by its text.</summary>
internal unsafe struct D3D11Message
{
    public int Category;
    public D3D11MessageSeverity Severity;
    public int Id;
    public byte* Description;
    /// <summary>The text's length in bytes, with its terminating zero.</summary>
    public nuint DescriptionByteLength;
}

/// <summary>A message of the debug layer as read: how serious, its number and its text.</summary>
internal readonly record struct DebugLayerMessage(D3D11MessageSeverity Severity, int Id, string Text)
{
    public override string ToString() => $"{Severity} #{Id}: {Text}";
}

/// <summary>
/// The messages the debug layer stores, when the device was made with <see cref="D3D11CreateDeviceFlags.Debug"/>
/// (ID3D11InfoQueue, got from the device by QueryInterface).
/// </summary>
internal unsafe struct ID3D11InfoQueue
{
    public static readonly Guid Iid = new(0x6543dbb6, 0x1b48, 0x42f5, 0xab, 0x82, 0xe9, 0x7e, 0xc7, 0x43, 0x26, 0xf6);

    public void ClearStoredMessages() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11InfoQueue*, void>)Com.Slot(ref this, 4))(Com.This(ref this));

    /// <summary>
    /// Copies message <paramref name="index"/> into <paramref name="message"/>, a block of
    /// <paramref name="length"/> bytes; with a null message, tells the length the block needs.
    /// </summary>
    public int GetMessage(ulong index, D3D11Message* message, nuint* length) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11InfoQueue*, ulong, D3D11Message*, nuint*, int>)Com.Slot(ref this, 5))(
            Com.This(ref this), index, message, length);

    public ulong GetNumStoredMessages() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11InfoQueue*, ulong>)Com.Slot(ref this, 8))(Com.This(ref this));

    /// <summary>
    /// The stored messages of <paramref name="worst"/> severity or worse (a lower number), oldest first; the store is
    /// emptied. Allocates only for the messages it gives, so a renderer can check after every frame and allocate
    /// nothing while the layer has nothing to say.
    /// </summary>
    public IReadOnlyList<DebugLayerMessage> Take(D3D11MessageSeverity worst)
    {
        List<DebugLayerMessage>? messages = null;
        var count = GetNumStoredMessages();
        // Messages are a few hundred bytes; a longer one, or one kept, is read into its own block.
        Span<byte> small = stackalloc byte[1024];
        for (ulong i = 0; i < count; i++)
        {
            nuint length = 0;
            Com.ThrowIfFailed(GetMessage(i, null, &length), "ID3D11InfoQueue::GetMessage");
            var block = length <= (nuint)small.Length ? small : new byte[(int)length];
            fixed (byte* bytes = block)
            {
                var message = (D3D11Message*)bytes;
                Com.ThrowIfFailed(GetMessage(i, message, &length), "ID3D11InfoQueue::GetMessage");
                if (message->Severity > worst) continue;
                var textLength = (int)message->DescriptionByteLength;
                while (textLength > 0 && message->Description[textLength - 1] == 0) textLength--;
                (messages ??= []).Add(new DebugLayerMessage(message->Severity, message->Id, Encoding.UTF8.GetString(message->Description, textLength)));
            }
        }
        if (count != 0) ClearStoredMessages();
        // Not a conditional: there [] would take the other branch's type and be a new list each time.
        if (messages is null) return [];
        return messages;
    }
}

/// <summary>
/// The debug layer's view of a device made with <see cref="D3D11CreateDeviceFlags.Debug"/> (ID3D11Debug, got from the
/// device by QueryInterface).
/// </summary>
internal unsafe struct ID3D11Debug
{
    public static readonly Guid Iid = new(0x79cf2233, 0x7536, 0x4948, 0x9d, 0x36, 0x1e, 0x46, 0x92, 0xdc, 0x57, 0x60);

    /// <summary>Tells every object of the device still alive, as warnings in the info queue.</summary>
    public int ReportLiveDeviceObjects(D3D11ReportLiveObjects flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Debug*, D3D11ReportLiveObjects, int>)Com.Slot(ref this, 10))(Com.This(ref this), flags);
}
