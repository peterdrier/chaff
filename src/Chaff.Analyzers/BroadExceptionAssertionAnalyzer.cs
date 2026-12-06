using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BroadExceptionAssertionAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0005";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Type-only throw assertion on a broad exception",
        messageFormat: "Throw assertion only checks broad exception type '{0}'; {1}",
        category: "Chaff.Testing",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "Checking only that a broad BCL exception type was thrown passes for unrelated failures; capture the exception or chain a message/predicate assertion. " +
            "When the test itself injects an exception of that type (Throws, ThrowsAsync, Task.FromException), the message suggests asserting it is that same instance.");

    private const string GeneralAdvice = "assert on the exception message, parameter name, or inner exception as well";
    private const string InjectedAdvice = "this test injects that exception, so assert it is the same instance (.Which.Should().BeSameAs(injected)) or check its message (.WithMessage(...))";

    private static readonly ImmutableHashSet<string> InjectionMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Throws",
        "ThrowsAsync",
        "ThrowsForAnyArgs",
        "ThrowsAsyncForAnyArgs",
        "FromException",
        "SetException");

    private static readonly ImmutableHashSet<string> BroadExceptions = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.Exception",
        "System.InvalidOperationException",
        "System.ArgumentException",
        "System.ArgumentOutOfRangeException",
        "System.NotSupportedException");

    private static readonly ImmutableHashSet<string> AssertThrowMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Throws",
        "ThrowsAsync",
        "ThrowsAny",
        "ThrowsAnyAsync");

    private static readonly ImmutableHashSet<string> FluentThrowMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Throw",
        "ThrowAsync",
        "ThrowExactly",
        "ThrowExactlyAsync");

    private static readonly ImmutableHashSet<string> FluentChainMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "WithMessage",
        "Where",
        "WithParameterName",
        "WithInnerException",
        "WithInnerExceptionExactly",
        "Which");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        // Cheap syntactic prefilter: binding every invocation in a build costs far more than the few hits.
        var calledName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            _ => null,
        };
        if (calledName is null || !(AssertThrowMethods.Contains(calledName) || FluentThrowMethods.Contains(calledName)))
            return;

        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method)
            return;

        if (method.TypeArguments.Length != 1)
            return;

        var exceptionType = method.TypeArguments[0];
        var fullName = exceptionType.ToDisplayString();
        if (!BroadExceptions.Contains(fullName))
            return;

        if (IsAssertThrows(method))
        {
            // xUnit Assert.Throws<ArgumentException>("paramName", ...) already verifies paramName.
            if (method.Parameters.Length >= 2 && method.Parameters[0].Type.SpecialType == SpecialType.System_String)
                return;

            if (IsResultDiscarded(invocation, context.SemanticModel, context.CancellationToken))
                context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.GetLocation(), exceptionType.Name, Advice(invocation, exceptionType, context.SemanticModel, context.CancellationToken)));

            return;
        }

        if (IsFluentThrow(invocation, method))
        {
            if (!IsFluentChainedOrAssigned(invocation, context.SemanticModel, context.CancellationToken))
                context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.GetLocation(), exceptionType.Name, Advice(invocation, exceptionType, context.SemanticModel, context.CancellationToken)));
        }
    }

    private static string Advice(InvocationExpressionSyntax assertion, ITypeSymbol exceptionType, SemanticModel model, System.Threading.CancellationToken ct)
    {
        var body = assertion.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        if (body is null)
            return GeneralAdvice;

        foreach (var creation in body.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            // new X(...) passed straight to a stub's Throws/ThrowsAsync or to Task.FromException.
            if (creation.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } })
                continue;

            var name = call.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => null,
            };
            if (name is null || !InjectionMethods.Contains(name) || call == assertion)
                continue;

            if (SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(creation, ct).Type, exceptionType))
                return InjectedAdvice;
        }

        return GeneralAdvice;
    }

    private static bool IsAssertThrows(IMethodSymbol method) =>
        AssertThrowMethods.Contains(method.Name)
        && method.ContainingType is { Name: "Assert" };

    private static bool IsFluentThrow(InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        if (!FluentThrowMethods.Contains(method.Name))
            return false;

        if (method.ContainingNamespace is { } ns)
        {
            var nsName = ns.ToDisplayString();
            if (nsName.StartsWith("FluentAssertions", StringComparison.Ordinal)
                || nsName.StartsWith("AwesomeAssertions", StringComparison.Ordinal))
                return true;
        }

        if (method.ContainingType?.Name.EndsWith("Assertions", StringComparison.Ordinal) == true)
            return true;

        return invocation.Expression is MemberAccessExpressionSyntax
        {
            Expression: InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Should" }
            }
        };
    }

    private static bool IsResultDiscarded(InvocationExpressionSyntax invocation, SemanticModel semanticModel, System.Threading.CancellationToken ct)
    {
        SyntaxNode current = WalkUpWrappers(invocation);

        if (current.Parent is ExpressionStatementSyntax)
            return true;

        if (current.Parent is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "_" } })
            return true;

        if (current.Parent is ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax methodDecl })
        {
            var methodSym = semanticModel.GetDeclaredSymbol(methodDecl, ct);
            if (methodSym is not null && (methodSym.ReturnsVoid || methodSym.ReturnType.ToDisplayString() == "System.Threading.Tasks.Task"))
                return true;
        }

        return false;
    }

    private static bool IsFluentChainedOrAssigned(InvocationExpressionSyntax invocation, SemanticModel semanticModel, System.Threading.CancellationToken ct)
    {
        SyntaxNode current = WalkUpWrappers(invocation);

        // Chained with .WithMessage / .Where / .WithParameterName / .WithInnerException / .Which
        if (current.Parent is MemberAccessExpressionSyntax memberAccess
            && memberAccess.Expression == current
            && FluentChainMethods.Contains(memberAccess.Name.Identifier.ValueText))
        {
            return true;
        }

        // Assigned to a non-discard variable, returned from a non-Task/void method, or passed to another method.
        if (IsResultDiscarded(invocation, semanticModel, ct))
            return false;

        return true;
    }

    private static SyntaxNode WalkUpWrappers(SyntaxNode node)
    {
        var current = node;
        while (true)
        {
            if (current.Parent is ParenthesizedExpressionSyntax or AwaitExpressionSyntax)
            {
                current = current.Parent;
                continue;
            }

            if (current.Parent is MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "ConfigureAwait",
                    Parent: InvocationExpressionSyntax configureCall
                } access && access.Expression == current)
            {
                current = configureCall;
                continue;
            }

            break;
        }

        return current;
    }
}
