using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TrivialAsyncPassthroughAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0003";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Trivial async/await pass-through",
        messageFormat: "'{0}' only awaits a single expression matching its return type; return the task directly instead of using async/await",
        category: "Chaff.Async",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "An async method whose entire body is a single await with no using, try/catch/finally, lock, or prior statements adds a state machine for little benefit. Test, setup, teardown and benchmark methods are skipped. There is deliberately no code fix: dropping async/await changes when exceptions surface (a synchronous throw in the callee escapes directly instead of inside the returned Task) and drops the method from async stack traces, so review each site by hand.");

    // A framework calls these, and a test reads best as the awaited call it makes; the state machine costs nothing there.
    private static readonly ImmutableHashSet<string> FrameworkAttributes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "FactAttribute", "TheoryAttribute", "TestAttribute", "TestCaseAttribute", "TestCaseSourceAttribute",
        "TestMethodAttribute", "SetUpAttribute", "TearDownAttribute", "OneTimeSetUpAttribute", "OneTimeTearDownAttribute",
        "TestInitializeAttribute", "TestCleanupAttribute", "ClassInitializeAttribute", "ClassCleanupAttribute",
        "BenchmarkAttribute", "GlobalSetupAttribute", "GlobalCleanupAttribute", "IterationSetupAttribute",
        "IterationCleanupAttribute", "ArgumentsAttribute", "MethodDataSourceAttribute");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var taskType = start.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            var genericTaskType = start.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
            if (taskType is null && genericTaskType is null)
                return;

            start.RegisterSyntaxNodeAction(c => AnalyzeMethod(c, taskType, genericTaskType), SyntaxKind.MethodDeclaration);
        });
    }

    private static void AnalyzeMethod(SyntaxNodeAnalysisContext context, INamedTypeSymbol? taskType, INamedTypeSymbol? genericTaskType)
    {
        var method = (MethodDeclarationSyntax)context.Node;
        var asyncKeyword = method.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.AsyncKeyword));
        if (asyncKeyword == default)
            return;

        if (!TryGetSingleAwait(method, out var awaitExpression, out var isReturnStatement))
            return;

        if (ContainsNestedAwait(awaitExpression.Expression))
            return;

        var symbol = context.SemanticModel.GetDeclaredSymbol(method, context.CancellationToken);
        if (symbol is null || (method.AttributeLists.Count > 0 && HasFrameworkAttribute(symbol)))
            return;

        var returnType = symbol.ReturnType;
        var isNonGenericTask = taskType is not null && SymbolEqualityComparer.Default.Equals(returnType, taskType);
        var isGenericTask = genericTaskType is not null
            && returnType is INamedTypeSymbol namedReturn
            && SymbolEqualityComparer.Default.Equals(namedReturn.OriginalDefinition, genericTaskType);

        if (!isNonGenericTask && !isGenericTask)
            return;

        // For non-generic Task with `return await expr;`, that's invalid C# anyway; for Task<T> with `await expr;`, also invalid.
        if (isNonGenericTask && isReturnStatement)
            return;

        var awaitedTypeInfo = context.SemanticModel.GetTypeInfo(awaitExpression.Expression, context.CancellationToken);
        if (awaitedTypeInfo.Type is null || awaitedTypeInfo.Type.TypeKind == TypeKind.Error)
            return;

        // Require exact Task / Task<T> match (including nullability) so removing async/await never introduces
        // covariant/implicit conversions or nullability warnings (CS8619), and automatically skips ValueTask and ConfigureAwait.
        if (!SymbolEqualityComparer.IncludeNullability.Equals(awaitedTypeInfo.Type, returnType))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, asyncKeyword.GetLocation(), symbol.Name));
    }

    private static bool HasFrameworkAttribute(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
        {
            for (var current = attribute.AttributeClass; current is not null; current = current.BaseType)
            {
                if (FrameworkAttributes.Contains(current.Name))
                    return true;
            }
        }

        return false;
    }

    internal static bool TryGetSingleAwait(
        MethodDeclarationSyntax method,
        out AwaitExpressionSyntax awaitExpression,
        out bool isReturnStatement)
    {
        awaitExpression = null!;
        isReturnStatement = false;

        if (method.ExpressionBody is { Expression: AwaitExpressionSyntax exprAwait })
        {
            awaitExpression = exprAwait;
            return true;
        }

        if (method.Body is { Statements.Count: 1 } body)
        {
            var single = body.Statements[0];
            if (single is ReturnStatementSyntax { Expression: AwaitExpressionSyntax returnAwait })
            {
                awaitExpression = returnAwait;
                isReturnStatement = true;
                return true;
            }

            if (single is ExpressionStatementSyntax { Expression: AwaitExpressionSyntax stmtAwait })
            {
                awaitExpression = stmtAwait;
                return true;
            }
        }

        return false;
    }

    private static bool ContainsNestedAwait(ExpressionSyntax expression)
    {
        foreach (var node in expression.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax))
        {
            if (node is AwaitExpressionSyntax)
                return true;
        }

        return false;
    }
}
