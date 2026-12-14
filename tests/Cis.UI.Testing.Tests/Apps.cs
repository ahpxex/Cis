using System.Globalization;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Testing.Tests;

/// <summary>Small windows to test sessions on, and the options that open them in the repository's test fonts.</summary>
internal static class Apps
{
    /// <summary>Options in the test fonts, frames checked, a trace written only as <paramref name="trace"/> says (none unless given, so a test's expected failures leave nothing behind).</summary>
    public static AppSessionOptions Options(TraceMode trace = TraceMode.Off, string? traceDirectory = null) => new()
    {
        Platform = TestSystemFonts.With(new HeadlessOptions()),
        Trace = trace,
        TraceDirectory = traceDirectory,
    };

    /// <summary>A count, read as its number; Add adds one; Clear, enabled while there is a count, sets it back.</summary>
    public static Window Counter(Signal<int>? count = null) =>
        Window("Counter", size: new Size(240, 160), content: () =>
        {
            var counted = count ?? new Signal<int>(0);
            StackPanel(spacing: 8, padding: 12, content: () =>
            {
                Label(() => counted.Value.ToString(CultureInfo.InvariantCulture));
                Button("Add", onClick: () => counted.Value++);
                Button("Clear", enabled: Bind(() => counted.Value != 0), onClick: () => counted.Value = 0);
            });
        });

    /// <summary>The counter as an app, for what drives an app (scripts).</summary>
    public static Application CounterApp() => new(() => Counter());
}
