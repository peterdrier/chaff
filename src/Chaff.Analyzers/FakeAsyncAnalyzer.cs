using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FakeAsyncAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0017";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Fake async: every await is an already-completed task",
        messageFormat: "This async {0} only awaits already-completed tasks; drop 'async' and return the value or task directly",
        category: "Chaff.Async",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "An async method, local function or lambda whose every await is Task.CompletedTask, ValueTask.CompletedTask, " +
            "Task.FromResult, ValueTask.FromResult, default(ValueTask) or new ValueTask(...). Async iterators are left alone. " +
            "There is no fix: dropping async changes when exceptions surface.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var types = new TaskTypes(start.Compilation);
            if (types.Task is null)
                return;

            start.RegisterSyntaxNodeAction(
                node => Analyze(node, types),
                SyntaxKind.MethodDeclaration,
                SyntaxKind.LocalFunctionStatement,
                SyntaxKind.ParenthesizedLambdaExpression,
                SyntaxKind.SimpleLambdaExpression,
                SyntaxKind.AnonymousMethodExpression);
        });
    }

    private sealed class TaskTypes
    {
        public TaskTypes(Compilation compilation)
        {
            Task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            GenericTask = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
            ValueTask = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask");
            GenericValueTask = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");
            ConfigureAwaitOptions = compilation.GetTypeByMetadataName("System.Threading.Tasks.ConfigureAwaitOptions");
            ForceYieldingValue = ConfigureAwaitOptions?.GetMembers("ForceYielding")
                .OfType<IFieldSymbol>()
                .FirstOrDefault(f => f.HasConstantValue && f.ConstantValue is not null)
                ?.ConstantValue is { } value
                ? System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)
                : 4L;
        }

        public INamedTypeSymbol? Task { get; }
        public INamedTypeSymbol? GenericTask { get; }
        public INamedTypeSymbol? ValueTask { get; }
        public INamedTypeSymbol? GenericValueTask { get; }
        public INamedTypeSymbol? ConfigureAwaitOptions { get; }
        public long ForceYieldingValue { get; }

        public bool IsTaskOrValueTask(ITypeSymbol? type) =>
            type is not null
            && (SymbolEqualityComparer.Default.Equals(type, Task) || SymbolEqualityComparer.Default.Equals(type, ValueTask));

        public bool IsAnyValueTask(ITypeSymbol? type) =>
            type is not null
            && (SymbolEqualityComparer.Default.Equals(type, ValueTask)
                || SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, GenericValueTask));
    }

    private static void Analyze(SyntaxNodeAnalysisContext context, TaskTypes types)
    {
        SyntaxToken asyncKeyword;
        SyntaxNode? body;
        string kind;
        switch (context.Node)
        {
            case MethodDeclarationSyntax method:
                asyncKeyword = method.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.AsyncKeyword));
                body = (SyntaxNode?)method.Body ?? method.ExpressionBody?.Expression;
                kind = $"method '{method.Identifier.ValueText}'";
                break;
            case LocalFunctionStatementSyntax local:
                asyncKeyword = local.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.AsyncKeyword));
                body = (SyntaxNode?)local.Body ?? local.ExpressionBody?.Expression;
                kind = $"local function '{local.Identifier.ValueText}'";
                break;
            case AnonymousFunctionExpressionSyntax function:
                asyncKeyword = function.AsyncKeyword;
                body = function.Body;
                kind = function is AnonymousMethodExpressionSyntax ? "anonymous method" : "lambda";
                break;
            default:
                return;
        }

        if (!asyncKeyword.IsKind(SyntaxKind.AsyncKeyword) || body is null || HasDisabledCode(body))
            return;

        // Syntax first: every await (outside nested functions) must look like a completed task, and nothing may make
        // the function an iterator or await something else (await foreach, await using).
        var awaits = new List<ExpressionSyntax>();
        foreach (var node in body.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax))
        {
            switch (node)
            {
                case YieldStatementSyntax:
                    return;
                case CommonForEachStatementSyntax { AwaitKeyword.RawKind: (int)SyntaxKind.AwaitKeyword }:
                case UsingStatementSyntax { AwaitKeyword.RawKind: (int)SyntaxKind.AwaitKeyword }:
                case LocalDeclarationStatementSyntax { AwaitKeyword.RawKind: (int)SyntaxKind.AwaitKeyword }:
                    return;
                case AwaitExpressionSyntax awaitExpression:
                    var operand = Unwrap(awaitExpression.Expression);
                    if (!LooksCompleted(operand))
                        return;
                    awaits.Add(awaitExpression.Expression);
                    break;
            }
        }

        if (awaits.Count == 0)
            return;

        var model = context.SemanticModel;
        foreach (var operand in awaits)
        {
            if (!IsCompleted(model, operand, types, context))
                return;
        }

        if (context.Node is MethodDeclarationSyntax declaration && awaits.Count == 1 && ReportedBySlop0003(declaration, model, types, context))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, asyncKeyword.GetLocation(), kind));
    }

    // Code under an inactive #if may hold the real await another target framework or configuration needs.
    private static bool HasDisabledCode(SyntaxNode body) =>
        body.ContainsDirectives && body.DescendantTrivia().Any(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia));

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } configure,
                }:
                    expression = configure.Expression;
                    continue;
                default:
                    return expression;
            }
        }
    }

    private static bool LooksCompleted(ExpressionSyntax operand) => operand switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CompletedTask" } => true,
        IdentifierNameSyntax { Identifier.ValueText: "CompletedTask" } => true,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FromResult" } } => true,
        InvocationExpressionSyntax { Expression: SimpleNameSyntax { Identifier.ValueText: "FromResult" } } => true,
        DefaultExpressionSyntax => true,
        BaseObjectCreationExpressionSyntax => true,
        _ => false,
    };

    private static bool IsCompleted(SemanticModel model, ExpressionSyntax expression, TaskTypes types, SyntaxNodeAnalysisContext context)
    {
        if (!TryUnwrapNonYieldingConfigureAwait(model, expression, types, context.CancellationToken, out var operand))
            return false;

        switch (operand)
        {
            case DefaultExpressionSyntax:
                return types.IsAnyValueTask(model.GetTypeInfo(operand, context.CancellationToken).Type);

            case BaseObjectCreationExpressionSyntax creation:
                if (!types.IsAnyValueTask(model.GetTypeInfo(operand, context.CancellationToken).Type))
                    return false;
                if (creation.ArgumentList is null || creation.ArgumentList.Arguments.Count == 0)
                    return creation.Initializer is null;

                // new ValueTask<T>(result) is completed; new ValueTask<T>(task) and the IValueTaskSource forms are not.
                return creation.ArgumentList.Arguments.Count == 1
                    && model.GetSymbolInfo(operand, context.CancellationToken).Symbol is IMethodSymbol { Parameters.Length: 1 } constructor
                    && constructor.OriginalDefinition.Parameters[0].Type.TypeKind == TypeKind.TypeParameter;

            default:
                var symbol = model.GetSymbolInfo(operand, context.CancellationToken).Symbol;
                return symbol switch
                {
                    IPropertySymbol { Name: "CompletedTask", IsStatic: true } property => types.IsTaskOrValueTask(property.ContainingType),
                    IMethodSymbol { Name: "FromResult", IsStatic: true } method => types.IsTaskOrValueTask(method.ContainingType),
                    _ => false,
                };
        }
    }

    private static bool TryUnwrapNonYieldingConfigureAwait(
        SemanticModel model,
        ExpressionSyntax expression,
        TaskTypes types,
        System.Threading.CancellationToken cancellationToken,
        out ExpressionSyntax operand)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } configure,
                } invocation:
                    if (!IsNonYieldingConfigureAwait(model, invocation, types, cancellationToken))
                    {
                        operand = expression;
                        return false;
                    }

                    expression = configure.Expression;
                    continue;
                default:
                    operand = expression;
                    return true;
            }
        }
    }

    // ConfigureAwait(bool) never forces a yield; ConfigureAwait(ConfigureAwaitOptions) yields when ForceYielding is set
    // or when the options value is not a compile-time constant that proves ForceYielding is absent.
    private static bool IsNonYieldingConfigureAwait(
        SemanticModel model,
        InvocationExpressionSyntax invocation,
        TaskTypes types,
        System.Threading.CancellationToken cancellationToken)
    {
        if (invocation.ArgumentList.Arguments.Count != 1
            || model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { Parameters.Length: 1 } method)
            return false;

        var parameterType = method.Parameters[0].Type;
        if (parameterType.SpecialType == SpecialType.System_Boolean)
            return true;

        if (types.ConfigureAwaitOptions is null
            || !SymbolEqualityComparer.Default.Equals(parameterType, types.ConfigureAwaitOptions))
            return false;

        var constant = model.GetConstantValue(invocation.ArgumentList.Arguments[0].Expression, cancellationToken);
        if (!constant.HasValue || constant.Value is null)
            return false;

        var flags = System.Convert.ToInt64(constant.Value, System.Globalization.CultureInfo.InvariantCulture);
        return (flags & types.ForceYieldingValue) == 0;
    }

    /// <summary>SLOP0003 already reports a method whose whole body is one await of exactly its Task return type.</summary>
    private static bool ReportedBySlop0003(MethodDeclarationSyntax method, SemanticModel model, TaskTypes types, SyntaxNodeAnalysisContext context)
    {
        if (!TrivialAsyncPassthroughAnalyzer.TryGetSingleAwait(method, out var single, out var isReturnStatement)
            || model.GetDeclaredSymbol(method, context.CancellationToken) is not { } symbol)
            return false;

        var returnType = symbol.ReturnType;
        var isNonGenericTask = SymbolEqualityComparer.Default.Equals(returnType, types.Task);
        var isGenericTask = types.GenericTask is not null
            && SymbolEqualityComparer.Default.Equals(returnType.OriginalDefinition, types.GenericTask);
        if (!isNonGenericTask && !isGenericTask || isNonGenericTask && isReturnStatement)
            return false;

        var awaited = model.GetTypeInfo(single.Expression, context.CancellationToken).Type;
        return awaited is not null
            && awaited.TypeKind != TypeKind.Error
            && SymbolEqualityComparer.IncludeNullability.Equals(awaited, returnType);
    }
}
