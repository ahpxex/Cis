using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Cis.Analyzers;

/// <summary>
/// Checks that an app builds the controls of <c>Cis.UI</c> with their control functions (<c>Button(...)</c>,
/// <c>Label(...)</c>), not with <c>new</c>.
/// </summary>
/// <remarks>
/// <para>
/// A control function adds the element to the block being built, applies the parameters every element takes (bound
/// to signals, owned by the block) and builds its children in its theme; a window function also keeps its block, to
/// build it again under hot reload. An element made with <c>new</c> does none of that: in a block it isn't shown,
/// and its bindings are wired by hand.
/// </para>
/// <para>
/// A type is a control here when it is a class of <c>Cis.UI</c> (the namespace of <c>Markup</c>) and
/// <c>Cis.UI.Markup</c> has a public static function of its name: <c>Markup.Button</c> makes a <c>Button</c>,
/// <c>Markup.VirtualList</c> a <c>VirtualList</c> or a <c>VirtualList&lt;T&gt;</c>, <c>Markup.Window</c> a
/// <c>Window</c>, and <c>Markup.Dialog</c>, which returns nothing, shows a <c>Dialog</c> while a signal says to. That
/// is read from the compilation's reference to Cis.UI, so it follows the functions there are. A type made by a
/// function of another name (<c>Column</c> makes a <c>TableColumn&lt;T&gt;</c>, <c>EditMenu</c> a
/// <c>StandardMenuEntry</c>, <c>Bind</c> a <c>Computed&lt;T&gt;</c>) has no function of its own to call instead, and
/// isn't reported; neither is a type of the app's own, though it derives from a control, nor anything but a
/// <c>new</c> (a cast, <c>is</c>, <c>typeof</c>, a variable of the type).
/// </para>
/// <para>
/// Code in a type deriving from <c>Cis.UI.Element</c> isn't reported: an element of the app's own (or a library's)
/// makes its children itself, as Cis.UI's controls do (a check box's <c>new Label(text)</c>), where no block is built
/// for a control function to add to.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NewControlAnalyzer : DiagnosticAnalyzer
{
    /// <summary>A control of Cis.UI made with <c>new</c> rather than its control function.</summary>
    public const string NewControlId = "CIS0004";

    private const string Category = "Usage";

    private static readonly DiagnosticDescriptor s_newControl = new(
        NewControlId,
        title: "Control made with new rather than its control function",
        messageFormat: "Make a {0} with its control function '{0}(...)' (using static Cis.UI.Markup), not 'new {0}': the " +
            "function puts it in place (in the block being built), follows the signals it is given and builds its content " +
            "as a block, none of which new does",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Each control of Cis.UI has a function of its name in Cis.UI.Markup that makes it in a content block: " +
            "Button(...) rather than new Button(...). An element made with new isn't added to the block, and what it shows " +
            "doesn't follow signals unless bound by hand. An element of the app's own that makes its children itself, in " +
            "its own code, isn't reported.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(s_newControl);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var markup = start.Compilation.GetTypeByMetadataName("Cis.UI.Markup");
            // Without Cis.UI there is nothing to check.
            if (markup is null) return;
            var controls = Controls(markup);
            if (controls.IsEmpty) return;
            var element = start.Compilation.GetTypeByMetadataName("Cis.UI.Element");
            start.RegisterOperationAction(context => OnCreation(context, controls, element), OperationKind.ObjectCreation);
        });
    }

    /// <summary>
    /// The classes of <paramref name="markup"/>'s namespace named as a public static function of it is, of any arity
    /// (the function <c>VirtualList</c> makes both <c>VirtualList</c> and <c>VirtualList&lt;T&gt;</c>).
    /// </summary>
    private static ImmutableHashSet<INamedTypeSymbol> Controls(INamedTypeSymbol markup)
    {
        var controls = ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var member in markup.GetMembers())
        {
            if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary, IsStatic: true, DeclaredAccessibility: Accessibility.Public } method) continue;
            foreach (var type in markup.ContainingNamespace.GetTypeMembers(method.Name))
            {
                if (type.TypeKind == TypeKind.Class && type.DeclaredAccessibility == Accessibility.Public) controls.Add(type);
            }
        }
        return controls.ToImmutable();
    }

    private static void OnCreation(OperationAnalysisContext context, ImmutableHashSet<INamedTypeSymbol> controls, INamedTypeSymbol? element)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.IsImplicit || creation.Type is not INamedTypeSymbol type || !controls.Contains(type.OriginalDefinition)) return;
        if (element is not null && InElement(context.ContainingSymbol, element)) return;
        context.ReportDiagnostic(Diagnostic.Create(s_newControl, TypeLocation(creation), type.Name));
    }

    // Whether the code is a member of a type deriving from Element, or of a type nested in one.
    private static bool InElement(ISymbol symbol, INamedTypeSymbol element)
    {
        for (var type = symbol as INamedTypeSymbol ?? symbol.ContainingType; type is not null; type = type.ContainingType)
        {
            for (var t = type.BaseType; t is not null; t = t.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, element)) return true;
            }
        }
        return false;
    }

    // The type named, not the whole creation with its arguments and initializer (which may be many lines); for a
    // target-typed new(), the new and its arguments.
    private static Location TypeLocation(IObjectCreationOperation creation) => creation.Syntax switch
    {
        ObjectCreationExpressionSyntax explicitType => explicitType.Type.GetLocation(),
        ImplicitObjectCreationExpressionSyntax implicitType => Location.Create(implicitType.SyntaxTree,
            TextSpan.FromBounds(implicitType.NewKeyword.SpanStart, implicitType.ArgumentList.Span.End)),
        var syntax => syntax.GetLocation(),
    };
}
