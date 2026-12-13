using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Cis.Analyzers;

/// <summary>
/// Checks where the control functions of <c>Cis.UI.Markup</c> (and anything else marked
/// <c>[RequiresContentBlock]</c>) are called, where the app's own components are called, and what is read while a
/// block is built.
/// </summary>
/// <remarks>
/// <para>
/// A content block is a lambda converted to <c>Cis.UI.Content</c>, or passed to a parameter marked
/// <c>[ContentBlock]</c> (a list's row template, a <c>For</c>'s). Such a lambda runs while its block is built.
/// </para>
/// <para>
/// <see cref="OutsideBlockId"/>: a call that needs a block, made in a lambda that isn't one, is an error. That lambda
/// runs later or somewhere else (an event handler, a <c>Bind</c>, a timer), where no block is built and the call throws.
/// Only lambdas are judged. A method or local function may be called from a block, so the call in its body may be
/// right, and isn't reported.
/// </para>
/// <para>
/// <see cref="ComponentOutsideBlockId"/>: the same for a method of the app's own that builds, a component. A method or
/// local function in the compilation builds if its body (not a lambda in it) calls a block function, or calls another
/// method that builds. This needs every body seen, so it is worked out when the compilation ends, and it is a warning:
/// a method that builds only on some paths is counted as building.
/// </para>
/// <para>
/// <see cref="SignalReadId"/>: reading a signal's <c>Value</c> where a block is built reads it once. What is built from
/// it doesn't follow it, which is the usual mistake: <c>Label($"{count.Value} items")</c> where
/// <c>Label(Bind(() =&gt; $"{count.Value} items"))</c> was meant. A block is built in a content-block lambda, and in a
/// method or local function body that calls a block function directly, or that is itself marked
/// <c>[RequiresContentBlock]</c>. Reading on purpose, to start something with the value it has now, is spelled
/// <c>Peek()</c>. Reads in a nested lambda run when that lambda runs and are judged there. So are writes
/// (<c>count.Value = 0</c>, <c>count.Value++</c>) and <c>nameof</c>. A <c>ReactiveList</c> read the same way is too:
/// its <c>Count</c>, an item by index, <c>IndexOf</c>, <c>Contains</c>, and a <c>foreach</c> over it, which builds
/// once for the items it has now where <c>For(items, ...)</c> follows them. A list handed on (to <c>For</c>, or to a
/// method taking a sequence) isn't judged: what it is handed to may enumerate it where that is followed.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContentBlockAnalyzer : DiagnosticAnalyzer
{
    /// <summary>A function that needs a block, called in a lambda that isn't one.</summary>
    public const string OutsideBlockId = "CIS0001";

    /// <summary>A signal's value, or a reactive list, read once while a block is built.</summary>
    public const string SignalReadId = "CIS0002";

    /// <summary>A method of the app's own that builds, called in a lambda that isn't a block.</summary>
    public const string ComponentOutsideBlockId = "CIS0003";

    private const string Category = "Usage";

    private const string WhereBlocksAre =
        "Call it in a content block (a lambda given as a Content, or to a parameter marked [ContentBlock]); loop with " +
        "foreach or For rather than a callback (List.ForEach); to show something else from a handler, change the state " +
        "a Show, Switch or For builds from.";

    private static readonly DiagnosticDescriptor s_outsideBlock = new(
        OutsideBlockId,
        title: "Called where no content block is built",
        messageFormat: "'{0}' works only while a content block is built, and this lambda, {1}, isn't one: it may run " +
            "when no block is built (a handler, a Bind, a timer), and then the call throws. " + WhereBlocksAre,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Control functions (Label, StackPanel, ...), Show, Switch, For, UseTheme, UseWindow, OnCleanup, Themed " +
            "and methods marked [RequiresContentBlock] add to or read the content block being built. A lambda that runs " +
            "later, such as an event handler, a Bind or a timer's callback, runs when no block is built, and the call throws.");

    private static readonly DiagnosticDescriptor s_componentOutsideBlock = new(
        ComponentOutsideBlockId,
        title: "Component called where no content block is built",
        messageFormat: "'{0}' builds elements (it calls '{2}'), and this lambda, {1}, isn't a content block: it may run " +
            "when no block is built (a handler, a Bind, a timer), and then the call throws. " + WhereBlocksAre,
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A method whose body calls a control function, or another method that does, builds where it is " +
            "called. Called from a lambda that runs later, such as an event handler, it throws.",
        helpLinkUri: null,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor s_signalRead = new(
        SignalReadId,
        title: "Reactive value read once while a block is built",
        messageFormat: "'{0}' is read once here, while the block is built, so what is built from it won't follow it. " +
            "Read it in a function that is run again (Bind(() => ...), Show's condition, a Func<string> text), build a " +
            "list's items with For or VirtualList, or call Peek() to read it once on purpose.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A block is built once, without tracking, so a signal or reactive list read directly in it is read only " +
            "once. Pass the signal, or a function reading it, to the control, which follows it; give a list to For or " +
            "VirtualList. Peek() reads a value once, saying so.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(s_outsideBlock, s_signalRead, s_componentOutsideBlock);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var requires = start.Compilation.GetTypeByMetadataName("Cis.UI.RequiresContentBlockAttribute");
            // Without Cis.UI there is nothing to check.
            if (requires is null) return;
            var symbols = new Symbols(
                requires,
                start.Compilation.GetTypeByMetadataName("Cis.UI.ContentBlockAttribute"),
                start.Compilation.GetTypeByMetadataName("Cis.UI.Content"),
                start.Compilation.GetTypeByMetadataName("Cis.Reactive.IReadOnlySignal`1"),
                start.Compilation.GetTypeByMetadataName("Cis.Reactive.ReactiveList`1"));
            var components = new Components();
            start.RegisterOperationBlockStartAction(block => new Member(symbols, components, block.OwningSymbol).Register(block));
            start.RegisterCompilationEndAction(components.Report);
        });
    }

    /// <summary>Whether a lambda is a content block: yes, no, or not known (the code around it doesn't compile).</summary>
    private enum Block
    {
        Yes,
        No,
        Unknown,
    }

    /// <summary>The types the rules look for, from the compilation's references.</summary>
    private sealed class Symbols(
        INamedTypeSymbol requiresContentBlock, INamedTypeSymbol? contentBlock, INamedTypeSymbol? content, INamedTypeSymbol? signal,
        INamedTypeSymbol? reactiveList)
    {
        public bool RequiresBlock(IMethodSymbol method) => Has(method.ReducedFrom ?? method, requiresContentBlock);

        /// <summary>
        /// Whether <paramref name="lambda"/> is a content block. If it isn't, <paramref name="runsAs"/> says what it is,
        /// for the message.
        /// </summary>
        /// <remarks>
        /// A lambda that wasn't made into a delegate at all is neither: that happens only where the code around it
        /// doesn't compile (a call with a misspelt argument, of something that doesn't exist), whose lambda isn't
        /// converted to the parameter's type while the call doesn't bind. What it would be isn't known, and reporting
        /// what is in it would pile the rules' errors on the one the compiler gives.
        /// </remarks>
        public Block Judge(IAnonymousFunctionOperation lambda, out string runsAs)
        {
            runsAs = "a lambda";
            if (lambda.Parent is not IDelegateCreationOperation creation) return Block.Unknown;
            if (content is not null && SymbolEqualityComparer.Default.Equals(creation.Type?.OriginalDefinition, content)) return Block.Yes;
            // Up to the argument through what passes the delegate on: a cast, either side of ?: or ??.
            IOperation outer = creation;
            while (outer.Parent is IConversionOperation or IConditionalOperation or ICoalesceOperation) outer = outer.Parent;
            if (outer.Parent is IInvalidOperation || outer.Parent is IArgumentOperation { Parent: IInvalidOperation }) return Block.Unknown;
            if (outer.Parent is IArgumentOperation { Parameter: { } parameter })
            {
                if (contentBlock is not null && Has(parameter.OriginalDefinition, contentBlock)) return Block.Yes;
                runsAs = $"given as '{parameter.Name}' to '{parameter.ContainingSymbol.Name}'";
                return Block.No;
            }
            if (creation.Type is { } type) runsAs = $"made into a '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'";
            return Block.No;
        }

        public bool IsSignalValue(IPropertySymbol property)
        {
            if (signal is null || property.IsStatic || property.Name != "Value") return false;
            var type = property.ContainingType;
            if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, signal)) return true;
            foreach (var implemented in type.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, signal)) return true;
            }
            return false;
        }

        /// <summary>Whether reading <paramref name="property"/> reads a reactive list, subscribing to it: its count, or an item.</summary>
        public bool IsListRead(IPropertySymbol property) =>
            IsReactiveList(property.ContainingType) && (property.IsIndexer || property.Name == "Count");

        /// <summary>Whether calling <paramref name="method"/> reads a reactive list, subscribing to it.</summary>
        public bool IsListRead(IMethodSymbol method) =>
            IsReactiveList(method.ContainingType) && method.Name is "IndexOf" or "Contains" or "GetEnumerator";

        public bool IsReactiveList(ITypeSymbol? type) =>
            reactiveList is not null && SymbolEqualityComparer.Default.Equals(type?.OriginalDefinition, reactiveList);

        public bool MarkedRequiresBlock(ISymbol? symbol) => symbol is IMethodSymbol method && RequiresBlock(method);

        private static bool Has(ISymbol symbol, INamedTypeSymbol attribute)
        {
            foreach (var data in symbol.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The compilation's methods and local functions that build, worked out when every body has been seen, and the
    /// calls to them made in lambdas that aren't blocks.
    /// </summary>
    private sealed class Components
    {
        // A method whose body calls a block function directly, and the name of one it calls.
        private readonly ConcurrentDictionary<IMethodSymbol, string> _direct = new(SymbolEqualityComparer.Default);
        // A method whose body calls another of the compilation's methods directly.
        private readonly ConcurrentBag<(IMethodSymbol Caller, IMethodSymbol Callee)> _calls = new();
        private readonly ConcurrentBag<(IMethodSymbol Callee, Location Location, string RunsAs)> _fromLambdas = new();

        public void BuildsDirectly(IMethodSymbol method, string calls) => _direct.TryAdd(method, calls);

        public void Calls(IMethodSymbol caller, IMethodSymbol callee) => _calls.Add((caller, callee));

        public void CalledFromLambda(IMethodSymbol callee, Location location, string runsAs) => _fromLambdas.Add((callee, location, runsAs));

        public void Report(CompilationAnalysisContext context)
        {
            if (_fromLambdas.IsEmpty) return;
            var building = new Dictionary<IMethodSymbol, string>(_direct, SymbolEqualityComparer.Default);
            var calls = _calls.ToArray();
            // Grow the set until no caller of a method in it is left out; each pass adds at least one or ends.
            for (var grew = true; grew;)
            {
                grew = false;
                foreach (var (caller, callee) in calls)
                {
                    if (building.ContainsKey(caller) || !building.ContainsKey(callee)) continue;
                    building[caller] = Describe(callee);
                    grew = true;
                }
            }
            foreach (var (callee, location, runsAs) in _fromLambdas)
            {
                if (building.TryGetValue(callee, out var why))
                {
                    context.ReportDiagnostic(Diagnostic.Create(s_componentOutsideBlock, location, Describe(callee), runsAs, why));
                }
            }
        }

        // A method as the app would name it: its type's name and its own, or a local function's name.
        private static string Describe(IMethodSymbol method) =>
            method.MethodKind == MethodKind.LocalFunction ? method.Name : $"{method.ContainingType.Name}.{method.Name}";
    }

    /// <summary>
    /// One member's code: which of its functions call a block function directly, and the signal reads in each, so the
    /// reads in a method body are judged once the whole body has been seen.
    /// </summary>
    /// <remarks>A function is its lambda or local function operation; the member's own body is <see langword="null"/>.</remarks>
    private sealed class Member(Symbols symbols, Components components, ISymbol owner)
    {
        private readonly object _gate = new();
        private readonly HashSet<IOperation> _building = new();
        private bool _bodyBuilds;
        // Each read of a signal or a reactive list, in the function it is in, and what it reads, for the message.
        private readonly List<(IOperation? Function, IOperation Read, string What)> _reads = new();

        public void Register(OperationBlockStartAnalysisContext block)
        {
            block.RegisterOperationAction(OnInvocation, OperationKind.Invocation);
            block.RegisterOperationAction(OnPropertyReference, OperationKind.PropertyReference);
            block.RegisterOperationAction(OnLoop, OperationKind.Loop);
            block.RegisterOperationBlockEndAction(OnEnd);
        }

        private void OnInvocation(OperationAnalysisContext context)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var target = invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod;
            var function = EnclosingFunction(invocation);
            if (symbols.IsListRead(target) && !InNameOf(invocation))
            {
                lock (_gate) _reads.Add((function, invocation, invocation.Syntax.ToString()));
                return;
            }
            // The method or local function whose body makes the call; none for a lambda.
            var caller = function switch
            {
                null => owner as IMethodSymbol,
                ILocalFunctionOperation local => local.Symbol,
                _ => null,
            };
            if (symbols.RequiresBlock(target))
            {
                lock (_gate)
                {
                    if (function is null) _bodyBuilds = true;
                    else _building.Add(function);
                }
                if (caller is not null) components.BuildsDirectly(caller.OriginalDefinition, target.Name);
                if (function is IAnonymousFunctionOperation lambda && symbols.Judge(lambda, out var runsAs) == Block.No)
                {
                    context.ReportDiagnostic(Diagnostic.Create(s_outsideBlock, NameLocation(invocation), target.Name, runsAs));
                }
                return;
            }
            // Only the compilation's own methods can be told to build, from their bodies.
            if (!target.OriginalDefinition.Locations.Any(location => location.IsInSource)) return;
            if (caller is not null)
            {
                components.Calls(caller.OriginalDefinition, target.OriginalDefinition);
            }
            else if (function is IAnonymousFunctionOperation lambda && symbols.Judge(lambda, out var runsAs) == Block.No)
            {
                components.CalledFromLambda(target.OriginalDefinition, NameLocation(invocation), runsAs);
            }
        }

        private void OnPropertyReference(OperationAnalysisContext context)
        {
            var reference = (IPropertyReferenceOperation)context.Operation;
            if (!(symbols.IsSignalValue(reference.Property) || symbols.IsListRead(reference.Property)) || IsWritten(reference) ||
                InNameOf(reference))
            {
                return;
            }
            var function = EnclosingFunction(reference);
            lock (_gate) _reads.Add((function, reference, reference.Syntax.ToString()));
        }

        private void OnLoop(OperationAnalysisContext context)
        {
            if (context.Operation is not IForEachLoopOperation loop) return;
            var collection = loop.Collection;
            while (collection is IConversionOperation conversion) collection = conversion.Operand;
            if (!symbols.IsReactiveList(collection.Type)) return;
            var function = EnclosingFunction(loop);
            lock (_gate) _reads.Add((function, collection, $"foreach over {collection.Syntax}"));
        }

        private void OnEnd(OperationBlockAnalysisContext context)
        {
            lock (_gate)
            {
                foreach (var (function, read, what) in _reads)
                {
                    if (IsBuilt(function)) context.ReportDiagnostic(Diagnostic.Create(s_signalRead, read.Syntax.GetLocation(), what));
                }
            }
        }

        // Whether a block is built where the function runs: a block's lambda, or a body building one directly.
        private bool IsBuilt(IOperation? function) => function switch
        {
            null => _bodyBuilds || symbols.MarkedRequiresBlock(owner),
            IAnonymousFunctionOperation lambda => symbols.Judge(lambda, out _) == Block.Yes,
            ILocalFunctionOperation local => _building.Contains(local) || symbols.MarkedRequiresBlock(local.Symbol),
            _ => false,
        };

        private static IOperation? EnclosingFunction(IOperation operation)
        {
            for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is IAnonymousFunctionOperation or ILocalFunctionOperation) return parent;
            }
            return null;
        }

        private static bool IsWritten(IPropertyReferenceOperation reference) => reference.Parent switch
        {
            IAssignmentOperation assignment => assignment.Target == reference,
            IIncrementOrDecrementOperation => true,
            _ => false,
        };

        private static bool InNameOf(IOperation operation)
        {
            for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is INameOfOperation) return true;
            }
            return false;
        }

        // The called name, not the whole call with its arguments (which may be a block of many lines).
        private static Location NameLocation(IInvocationOperation invocation) => invocation.Syntax switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => access.Name.GetLocation(),
            InvocationExpressionSyntax { Expression: var expression } => expression.GetLocation(),
            var syntax => syntax.GetLocation(),
        };
    }
}
