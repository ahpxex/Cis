using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>Bindings to the parts of Core Animation the backends use: explicit transactions and its clock.</summary>
internal static partial class CoreAnimation
{
    private static readonly nint s_transaction = Load();

    /// <summary>
    /// Seconds on the host's monotonic clock (<c>mach_absolute_time</c>, not advancing during sleep): the clock of
    /// display link timestamps and of <c>NSEvent.timestamp</c>.
    /// </summary>
    [LibraryImport(Frameworks.QuartzCore)]
    public static partial double CACurrentMediaTime();

    /// <summary>
    /// Opens an explicit transaction with implicit animations disabled. Layer changes made off the main thread must be
    /// wrapped in one: a background thread has no run loop to commit an implicit transaction.
    /// </summary>
    public static Transaction BeginTransaction()
    {
        Msg.SendVoid(s_transaction, Sel.Get("begin"));
        Msg.SendVoid(s_transaction, Sel.Get("setDisableActions:"), true);
        return default;
    }

    private static nint Load()
    {
        Frameworks.EnsureQuartzCoreLoaded();
        return ObjCRuntime.GetClass("CATransaction");
    }

    /// <summary>Commits the transaction opened by <see cref="BeginTransaction"/> when disposed.</summary>
    public readonly struct Transaction : IDisposable
    {
        public void Dispose() => Msg.SendVoid(s_transaction, Sel.Get("commit"));
    }
}
