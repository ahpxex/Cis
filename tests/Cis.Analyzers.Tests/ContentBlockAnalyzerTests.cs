using Microsoft.CodeAnalysis;

namespace Cis.Analyzers.Tests;

public class ContentBlockAnalyzerTests
{
    [Fact]
    public Task Control_functions_in_content_blocks_are_fine() => Analysis.Expect("""
        static class App
        {
            static Window Main() => Window("Main", content: () =>
                StackPanel(content: () =>
                {
                    Label("Title");
                    Button(content: () => Label("Go"));
                    Show(() => true, () => Label("Yes"), otherwise: () => Label("No"));
                    var theme = UseTheme();
                    OnCleanup(() => { });
                    Box(background: Themed(t => t.Accent));
                    Box(opacity: Animate(() => 1, TimeSpan.FromSeconds(0.2)));
                }));
        }
        """);

    [Theory]
    [InlineData("StackPanel(spacng: 4, content: () => { Label(\"A\"); Button(\"B\"); Header(); });", "CS1739")]
    [InlineData("StackPanel(spacing: \"wide\", content: () => { Label(\"A\"); Button(\"B\"); Header(); });", "CS1503")]
    [InlineData("Missing(content: () => { Label(\"A\"); Button(\"B\"); Header(); });", "CS0103")]
    [InlineData("StackPanel(content: () => { Label(\"A\"); Button(\"B\"); Header(); }, () => 1);", "CS8323")]
    public async Task A_call_the_compiler_rejects_gets_no_block_rules_piled_on_its_error(string call, string error)
    {
        // Its lambda isn't converted to a Content while the call doesn't bind, so whether it is a block isn't known;
        // reporting every control function in it as outside a block would bury the one error that matters.
        var (errors, analyzer) = await Analysis.DiagnoseBroken($$"""
            static class App
            {
                static void Header() => Label("Header");

                static void Page()
                {
                    {{call}}
                }
            }
            """);
        Assert.Contains(errors, e => e.Id == error);
        Assert.Empty(analyzer);
    }

    [Fact]
    public Task Lambdas_given_to_parameters_marked_as_blocks_are_blocks() => Analysis.Expect("""
        static class App
        {
            static void Build(Signal<int> count, IReadOnlySignal<string[]> names)
            {
                For(() => names.Value, name => Label(name));
                For(new[] { 1, 2 }, item => Label(item.ToString()));
                Switch(() => count.Value, value => Label(value.ToString()));
                VirtualList(count, index => Label(() => index.Value.ToString()));
                Clock(content: time => Label(() => time.Value.ToString()));
                Rows(i => Label(i.ToString()));
                Rows(count.Peek() > 0 ? i => Label("Some") : i => Label("None"));
                Action<int>? given = null;
                Rows(given ?? (i => Label("Default")));
                Content later = () => Label("Later");
            }

            static void Rows([ContentBlock] Action<int> row) => row(0);
        }
        """);

    [Fact]
    public Task Method_and_local_function_bodies_may_build_since_a_block_may_call_them() => Analysis.Expect("""
        static class App
        {
            static void Header() => Label("Header");

            static void Page()
            {
                void Row(string text) => Label(text);
                Row("One");
                Header();
            }
        }
        """);

    [Fact]
    public Task A_control_function_in_a_lambda_that_runs_later_is_an_error() => Analysis.Expect("""
        static class App
        {
            static void Page(List<string> names)
            {
                Button(onClick: () => Label("Clicked"), content: () => Label("Go")); // CIS0001
                var text = Bind(() => { UseTheme(); return ""; }); // CIS0001
                names.ForEach(name => Label(name)); // CIS0001
                Paint((context, size) => context.FillRectangle(new Rect(0, 0, 1, 1), UseTheme().Value.Accent)); // CIS0001
                Action later = () => StackPanel(); // CIS0001
                Task.Run(() => Show(() => true, () => { })); // CIS0001
                Rows(() => Label("Row")); // CIS0001
                Button(onClick: () => Animate(() => 1, TimeSpan.FromSeconds(0.2)), content: () => Label("Fade")); // CIS0001
            }

            static void Rows(Action row) => row();
        }
        """);

    [Fact]
    public async Task The_error_says_what_the_lambda_is_given_as()
    {
        var diagnostics = await Analysis.Diagnose("""
            static class App
            {
                static void Page() => Button(onClick: () => Label("Clicked"));
            }
            """);
        var message = Assert.Single(diagnostics).GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith("'Label' works only while a content block is built, and this lambda, given as 'onClick' to 'Button', isn't one: " +
            "it may run when no block is built", message);
    }

    [Fact]
    public Task A_component_of_the_app_called_in_a_lambda_that_runs_later_is_reported() => Analysis.Expect("""
        static class App
        {
            static void Header() => Label("Header");
            static void Page() { Header(); }
            static void Helper() { }

            static void Build()
            {
                void Row() => Label("Row");
                Button(onClick: () => Header(), content: () => Header()); // CIS0003
                Button(onClick: () => Page()); // CIS0003
                Button(onClick: () => Row()); // CIS0003
                Button(onClick: () => Helper());
                Button(content: () => Page());
            }
        }
        """);

    [Fact]
    public async Task The_component_warning_names_what_makes_it_build()
    {
        var diagnostics = await Analysis.Diagnose("""
            static class App
            {
                static void Header() => Label("Header");
                static void Page() { Header(); }
                static void Build() => Button(onClick: () => Page());
            }
            """);
        var message = Assert.Single(diagnostics).GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith("'App.Page' builds elements (it calls 'App.Header'), and this lambda, given as 'onClick' to 'Button'", message);
    }

    [Fact]
    public Task Reading_a_signal_where_a_block_is_built_is_reported() => Analysis.Expect("""
        static class App
        {
            static void Counter(Signal<int> count, Computed<string> name)
            {
                Label($"{count.Value} items"); // CIS0002
                Label(name.Value); // CIS0002
                StackPanel(content: () => Label(count.Value.ToString())); // CIS0002
                void Row() { if (count.Value > 0) Label("Some"); } // CIS0002
                Row();
            }

            [RequiresContentBlock]
            static int Marked(IReadOnlySignal<int> count) => count.Value; // CIS0002
        }
        """);

    [Fact]
    public Task Reading_a_reactive_list_where_a_block_is_built_is_reported() => Analysis.Expect("""
        static class App
        {
            static void Items(ReactiveList<string> items)
            {
                Label($"{items.Count} items"); // CIS0002
                Label(items[0]); // CIS0002
                if (items.Contains("a")) Label("Has a"); // CIS0002
                Label(items.IndexOf("b").ToString()); // CIS0002
                foreach (var item in items) Label(item); // CIS0002
            }
        }
        """);

    [Fact]
    public Task Handing_a_reactive_list_on_or_reading_it_in_what_runs_again_is_fine() => Analysis.Expect("""
        static class App
        {
            static void Items(ReactiveList<string> items)
            {
                For(items, item => Label(item));
                VirtualList(items, item => Label(() => item.Value));
                Label(() => $"{items.Count} items");
                Show(() => items.Count > 0, () => Label("Some"));
                Button(onClick: () => items.Add($"{items.Count}"));
                Label($"{items.Peek().Count} at first");
                Label(nameof(items.Count));
                Label(string.Join(", ", items.Peek()));
            }

            static int NotBuilding(ReactiveList<string> items) => items.Count;
        }
        """);

    [Fact]
    public async Task A_reactive_list_read_is_named_in_the_message()
    {
        var diagnostics = await Analysis.Diagnose("""
            static class App
            {
                static void Items(ReactiveList<string> items)
                {
                    foreach (var item in items) Label(item);
                }
            }
            """);
        var message = Assert.Single(diagnostics).GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith("'foreach over items' is read once here", message);
    }

    [Fact]
    public Task Reading_a_signal_in_what_runs_again_or_outside_building_is_fine() => Analysis.Expect("""
        static class App
        {
            static void Counter(Signal<int> count)
            {
                Label(Bind(() => $"{count.Value} items"));
                Label(() => count.Value.ToString());
                Show(() => count.Value > 0, () => Label("Some"));
                Button(onClick: () => count.Value = count.Value + 1);
                var start = count.Peek();
                count.Value = 0;
                count.Value++;
                count.Value += 2;
                Label(nameof(count.Value));
                void Helper() { _ = count.Value; }
                Helper();
            }

            static int NotBuilding(Signal<int> count) => count.Value;
        }
        """);

    [Fact]
    public Task Without_Cis_there_is_nothing_to_report() => Analysis.ExpectNoneWithoutCis("""
        static class Value
        {
            static void Label(string text) { }
            static void Run(System.Action action) => action();
            static void Main() => Run(() => Label("x"));
        }
        """);

    /// <summary>
    /// The attributes the analyzer reads are where the functions they describe are: every control function and every
    /// function that reads or ties to the block needs one, a function that doesn't (<c>Bind</c>, <c>Window</c>) has
    /// none, and each parameter run as a block of another type than <c>Content</c> is marked.
    /// </summary>
    [Fact]
    public void Cis_UI_marks_what_needs_a_block_and_what_runs_as_one()
    {
        var compilation = Analysis.Cis();
        var markup = compilation.GetTypeByMetadataName("Cis.UI.Markup")!;
        var element = compilation.GetTypeByMetadataName("Cis.UI.Element")!;
        var requires = compilation.GetTypeByMetadataName("Cis.UI.RequiresContentBlockAttribute")!;
        var block = compilation.GetTypeByMetadataName("Cis.UI.ContentBlockAttribute")!;
        var content = compilation.GetTypeByMetadataName("Cis.UI.Content")!;

        bool Has(ISymbol symbol, INamedTypeSymbol attribute) =>
            symbol.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute));
        bool IsElement(ITypeSymbol type)
        {
            for (var t = type as INamedTypeSymbol; t is not null; t = t.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(t, element)) return true;
            }
            return false;
        }

        var methods = markup.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.DeclaredAccessibility == Accessibility.Public && m.MethodKind == MethodKind.Ordinary)
            .ToArray();
        string[] flow = ["Show", "Switch", "For", "UseTheme", "UseWindow", "Provide", "Use", "OnCleanup", "Themed", "Animate", "Load", "LoadPages", "Popover", "Dialog", "Confirm", "UseMediaPlayer", "UseCamera", "UseAudioRecorder", "UseLocation", "UseWebPage", "UseVideoRecorder", "UseSpeaker"];
        foreach (var method in methods)
        {
            var needs = IsElement(method.ReturnType) || flow.Contains(method.Name);
            Assert.True(needs == Has(method, requires), $"Markup.{method.Name} should {(needs ? "" : "not ")}be marked [RequiresContentBlock]");
            foreach (var parameter in method.Parameters)
            {
                if (parameter.Type is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } type) continue;
                if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, content)) continue;
                var runsAsBlock = parameter.Name is "template" or "build" || (method.Name == "Clock" && parameter.Name == "content");
                Assert.True(runsAsBlock == Has(parameter, block),
                    $"Markup.{method.Name}'s {parameter.Name} should {(runsAsBlock ? "" : "not ")}be marked [ContentBlock]");
            }
        }
        Assert.Contains(methods, m => m.Name == "Label" && Has(m, requires));
        Assert.Contains(methods, m => m.Name == "Bind" && !Has(m, requires));
        Assert.Contains(methods, m => m.Name == "Window" && !Has(m, requires));
    }
}
