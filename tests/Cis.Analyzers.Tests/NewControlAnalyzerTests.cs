using Microsoft.CodeAnalysis;

namespace Cis.Analyzers.Tests;

public class NewControlAnalyzerTests
{
    [Fact]
    public Task Making_a_control_with_new_is_reported() => Analysis.Expect("""
        static class App
        {
            static Label s_title = new("Title"); // CIS0004

            static void Page(ReactiveList<string> names)
            {
                var button = new Button("Go"); // CIS0004
                Button typed = new(); // CIS0004
                var label = new Label { Text = "Name", MaxLines = 1 }; // CIS0004
                var qualified = new Cis.UI.Label("Qualified"); // CIS0004
                var icon = new Icon(Icons.Close); // CIS0004
                var list = new VirtualList<string>(names, item => new Label()); // CIS0004 CIS0004
                var combo = new ComboBox(); // CIS0004
                var dialog = new Dialog { Title = "Delete?" }; // CIS0004
                var popover = new Popover(); // CIS0004
                Button(onClick: () => new Label("Later").Text = "Never shown", content: () => Label("Go")); // CIS0004
            }

            static Window Main() => new Window(); // CIS0004
        }
        """);

    [Fact]
    public Task Control_functions_and_what_isnt_a_new_of_a_control_are_fine() => Analysis.Expect("""
        static class App
        {
            static Window Main() => Window("Main", content: () =>
                StackPanel(content: () =>
                {
                    var name = Label("Name");
                    name.Focus();
                    Button(onClick: () => name.Text = "Changed", content: () => Label("Go"));
                }));

            static void Uses(Element element, object value)
            {
                Button? held = null;
                var label = element as Label;
                if (value is Button button) held = button;
                var cast = (Label)element;
                var type = typeof(TextBox);
                var named = nameof(Label);
                Label[] none = [];
                var many = new Label[3];
            }
        }
        """);

    [Fact]
    public Task Types_without_a_function_of_their_own_name_are_fine() => Analysis.Expect("""
        static class App
        {
            static void Uses(Window window)
            {
                var column = new TableColumn<string>("Name", item => item);
                var entry = new StandardMenuEntry(StandardMenu.Edit);
                var count = new Computed<int>(() => 1);
                var signal = new Signal<int>(0);
                window.ShowToast(new Toast("Saved"));
                var menu = new Menu();
            }
        }
        """);

    [Fact]
    public Task The_apps_own_types_are_fine_though_they_derive_from_a_control() => Analysis.Expect("""
        class WideButton : Button
        {
            public WideButton() : base("Wide") { }
        }

        static class App
        {
            static void Page()
            {
                var wide = new WideButton();
                Button plain = new WideButton();
            }
        }
        """);

    [Fact]
    public Task An_element_of_the_apps_own_makes_its_children_with_new() => Analysis.Expect("""
        class Captioned : Element
        {
            private readonly Label _caption = new("Caption");

            public Captioned(string text)
            {
                AddChild(new Label(text));
                AddChild(_caption);
                AddChild(new Parts().Make());
            }

            private sealed class Parts
            {
                public Element Make() => new Separator();
            }
        }

        class Titled : Captioned
        {
            public Titled() : base("Titled") => _ = new Label("More");
        }
        """);

    [Fact]
    public async Task The_warning_names_the_function_to_call()
    {
        var diagnostics = await Analysis.Diagnose("""
            static class App
            {
                static object Make(Func<IReadOnlySignal<string>, Element> row) => new VirtualList<string>(new ReactiveList<string>(), row);
            }
            """);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NewControlAnalyzer.NewControlId, diagnostic.Id);
        Assert.StartsWith("Make a VirtualList with its control function 'VirtualList(...)' (using static Cis.UI.Markup), not 'new VirtualList'",
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("VirtualList<string>", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
    }

    [Fact]
    public Task Without_Cis_there_is_nothing_to_report() => Analysis.ExpectNoneWithoutCis("""
        class Button { }

        static class Markup
        {
            public static Button Button() => new Button();
        }
        """);

    /// <summary>
    /// Every function that makes an element in a block (marked <c>[RequiresContentBlock]</c>, returning an element),
    /// those generated from <c>tools/Cis.Generators</c>' list and those written by hand, is named after the type it
    /// returns, so that type is what the rule reports a <c>new</c> of: a function named otherwise would leave its type
    /// unreported. The menu bar's entries are the exception: their functions name the menu they place
    /// (<c>EditMenu()</c>, <c>WindowMenu()</c> are both a <c>StandardMenuEntry</c>), and an app has no reason to make one.
    /// </summary>
    [Fact]
    public void Each_function_returning_an_element_is_named_after_it()
    {
        var compilation = Analysis.Cis();
        var markup = compilation.GetTypeByMetadataName("Cis.UI.Markup")!;
        var element = compilation.GetTypeByMetadataName("Cis.UI.Element")!;
        var requires = compilation.GetTypeByMetadataName("Cis.UI.RequiresContentBlockAttribute")!;
        bool IsElement(ITypeSymbol type)
        {
            for (var t = type as INamedTypeSymbol; t is not null; t = t.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(t, element)) return true;
            }
            return false;
        }

        var functions = markup.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.DeclaredAccessibility == Accessibility.Public && m.MethodKind == MethodKind.Ordinary && IsElement(m.ReturnType) &&
                m.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, requires)))
            .ToArray();
        Assert.NotEmpty(functions);
        string[] menuBar = ["EditMenu", "WindowMenu", "ApplicationMenu"];
        foreach (var function in functions)
        {
            if (menuBar.Contains(function.Name)) continue;
            Assert.True(function.Name == function.ReturnType.Name, $"Markup.{function.Name} returns a {function.ReturnType.Name}, of another name");
        }
        Assert.All(menuBar, name => Assert.Contains(functions, f => f.Name == name));
    }
}
