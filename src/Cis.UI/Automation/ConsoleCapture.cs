using System.Text;

namespace Cis.UI.Automation;

/// <summary>Which of the app's console streams a line was written to.</summary>
internal enum ConsoleStream
{
    Out,
    Error,
}

/// <summary>A line the app wrote to its console: when (the system's clock), to which stream, and what.</summary>
/// <param name="Partial">The text didn't end with a line break: it waited a while for one, and was told as it was.</param>
internal readonly record struct ConsoleLine(DateTimeOffset Time, ConsoleStream Stream, string Text, bool Partial = false);

/// <summary>
/// Copies what the app writes through <see cref="Console.Out"/> and <see cref="Console.Error"/> to the automation
/// servers that listen, line by line, while it still goes where it went (the terminal, a log file).
/// </summary>
/// <remarks>
/// <para>
/// It replaces the two writers with ones that pass everything on to the writers they replace, then hand each whole
/// line to the listeners. The writers are the process's, so this is shared: the first listener puts them in, the last
/// takes them out again, unless something else has put its own in since (then that one stays, and the ones it passes
/// to keep passing to the originals).
/// </para>
/// <para>
/// What it doesn't see: what goes past <see cref="Console"/> to the process's file descriptors (native code writing
/// to standard error, such as the system's own warnings, and the runtime's report of an exception nobody caught,
/// which it writes as the process dies), and <see cref="System.Diagnostics.Trace"/> and
/// <see cref="System.Diagnostics.Debug"/> output, which have listeners of their own.
/// </para>
/// <para>
/// A listener runs on the thread that wrote, under the writer's lock: it must not write to the console itself, and
/// must not wait on anything that may.
/// </para>
/// </remarks>
internal static class ConsoleCapture
{
    /// <summary>The longest line told, in characters; a longer one is cut there, and says so.</summary>
    public const int MaxLine = 2000;

    /// <summary>How long a line with no break yet waits for one before what there is of it is told.</summary>
    public static readonly TimeSpan PartialWait = TimeSpan.FromMilliseconds(250);

    private static readonly Lock s_lock = new();
    private static readonly List<Action<ConsoleLine>> s_listeners = new();
    // The listeners as the writers read them: replaced, never changed, so telling a line takes no lock but the writer's.
    private static Action<ConsoleLine>[] s_telling = [];
    private static TeeWriter? s_out;
    private static TeeWriter? s_error;

    /// <summary>Starts telling <paramref name="listener"/> each line written; dispose the result to stop.</summary>
    public static IDisposable Listen(Action<ConsoleLine> listener)
    {
        lock (s_lock)
        {
            if (s_listeners.Count == 0)
            {
                s_out = new TeeWriter(Console.Out, ConsoleStream.Out);
                s_error = new TeeWriter(Console.Error, ConsoleStream.Error);
                Console.SetOut(s_out);
                Console.SetError(s_error);
                // The console keeps a synchronized writer made of the one it is given: that is what is ours to take out.
                s_out.Wrapper = Console.Out;
                s_error.Wrapper = Console.Error;
            }
            s_listeners.Add(listener);
            Volatile.Write(ref s_telling, s_listeners.ToArray());
        }
        return new Subscription(listener);
    }

    /// <summary>Tells the listeners of text that has waited <see cref="PartialWait"/> for a line break. On any thread.</summary>
    public static void TellWaiting()
    {
        TeeWriter? output, error;
        lock (s_lock)
        {
            output = s_out;
            error = s_error;
        }
        output?.TellWaiting();
        error?.TellWaiting();
    }

    private static void Stop(Action<ConsoleLine> listener)
    {
        TeeWriter output, error;
        lock (s_lock)
        {
            if (!s_listeners.Remove(listener)) return;
            Volatile.Write(ref s_telling, s_listeners.ToArray());
            if (s_listeners.Count > 0) return;
            output = s_out!;
            error = s_error!;
            s_out = null;
            s_error = null;
            // Put back what was there, unless another writer has taken our place: it passes to ours, which pass on.
            if (ReferenceEquals(Console.Out, output.Wrapper)) Console.SetOut(output.Inner);
            if (ReferenceEquals(Console.Error, error.Wrapper)) Console.SetError(error.Inner);
        }
        // Outside the lock: a writer telling a line holds its own lock, then would want this one.
        output.Detach();
        error.Detach();
    }

    private static void Tell(ConsoleLine line)
    {
        foreach (var listener in Volatile.Read(ref s_telling)) listener(line);
    }

    private sealed class Subscription(Action<ConsoleLine> listener) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Stop(listener);
        }
    }

    /// <summary>
    /// A writer that passes everything to the one it replaced, and gathers what passes into lines for the listeners.
    /// </summary>
    private sealed class TeeWriter : TextWriter
    {
        private readonly Lock _lock = new();
        private readonly StringBuilder _line = new();
        private readonly ConsoleStream _stream;
        private long _lineStarted;
        private bool _cut;
        private bool _attached = true;

        public TeeWriter(TextWriter inner, ConsoleStream stream) : base(inner.FormatProvider)
        {
            Inner = inner;
            _stream = stream;
        }

        public TextWriter Inner { get; }

        /// <summary>The synchronized writer <see cref="Console"/> made of this one, once it is the console's.</summary>
        public TextWriter? Wrapper { get; set; }

        public override Encoding Encoding => Inner.Encoding;

        public override IFormatProvider FormatProvider => Inner.FormatProvider;

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string NewLine
        {
            get => Inner.NewLine;
            set => Inner.NewLine = value;
        }

        public override void Write(char value)
        {
            lock (_lock)
            {
                Inner.Write(value);
                Gather(new ReadOnlySpan<char>(in value));
            }
        }

        public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

        public override void Write(ReadOnlySpan<char> buffer)
        {
            lock (_lock)
            {
                Inner.Write(buffer);
                Gather(buffer);
            }
        }

        public override void Write(string? value) => Write(value.AsSpan());

        public override void WriteLine() => Write(CoreNewLine);

        public override void WriteLine(string? value)
        {
            lock (_lock)
            {
                Inner.WriteLine(value);
                Gather(value.AsSpan());
                Gather(CoreNewLine);
            }
        }

        public override void WriteLine(ReadOnlySpan<char> buffer)
        {
            lock (_lock)
            {
                Inner.WriteLine(buffer);
                Gather(buffer);
                Gather(CoreNewLine);
            }
        }

        public override void Flush()
        {
            lock (_lock) Inner.Flush();
        }

        public void Detach()
        {
            lock (_lock) _attached = false;
        }

        public void TellWaiting()
        {
            lock (_lock)
            {
                if (_line.Length == 0 && !_cut) return;
                if (System.Diagnostics.Stopwatch.GetElapsedTime(_lineStarted) < PartialWait) return;
                Complete(partial: true);
            }
        }

        // Under the lock: splits what was written at its line breaks ("\r\n" or "\n"), telling each line it ends.
        private void Gather(ReadOnlySpan<char> text)
        {
            if (!_attached) return;
            while (!text.IsEmpty)
            {
                var end = text.IndexOf('\n');
                var part = end < 0 ? text : text[..end];
                Append(part);
                if (end < 0) return;
                if (_line.Length > 0 && _line[^1] == '\r') _line.Length--;
                Complete(partial: false);
                text = text[(end + 1)..];
            }
        }

        private void Append(ReadOnlySpan<char> part)
        {
            if (part.IsEmpty) return;
            if (_line.Length == 0 && !_cut) _lineStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var room = MaxLine - _line.Length;
            if (part.Length > room)
            {
                _cut = true;
                part = part[..Math.Max(0, room)];
            }
            _line.Append(part);
        }

        private void Complete(bool partial)
        {
            var text = _cut ? _line.Append(" […]").ToString() : _line.ToString();
            _line.Clear();
            _cut = false;
            Tell(new ConsoleLine(DateTimeOffset.UtcNow, _stream, text, partial));
        }
    }
}
