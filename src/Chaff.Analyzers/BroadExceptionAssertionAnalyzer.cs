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
        messageFormat: "Throw assertion only checks broad exception type '{0}'; {1}. Capturing the exception without checking it proves nothing.",
        category: "Chaff.Testing",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "Checking only that a broad BCL exception type was thrown passes for unrelated failures; read the captured exception or chain a message/predicate assertion. A captured exception that is never read checks nothing. " +
            "When the test itself injects an exception of that type (Throws, ThrowsAsync, Task.FromException), the message suggests asserting it is that same instance. " +
            "A test that injects only the type, through a stub's Throws<T>(), has nothing more to check and is not reported. .WithMessage(\"*\") checks nothing.");

    private const string GeneralAdvice = "assert on the exception message, parameter name, or inner exception as well";
    private const string InjectedAdvice = "this test injects that exception, so assert it is the same instance (.Which.Should().BeSameAs(injected)) or check its message (.WithMessage(...))";

    private static readonly ImmutableHashSet<string> InjectionMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Throws",
        "ThrowsAsync",
        "ThrowsForAnyArgs",
        "ThrowsAsyncForAnyArgs",
        "FromException",
        "SetException",
        "FirstThrow",
        "ThenThrow",
        "ThenKeepThrowing");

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

            // xUnit v3 runs a supplied inspector even when the caller discards the exception.
            if (method.ContainingNamespace.Name == "Xunit"
                && method.Parameters.Length == 2 && invocation.ArgumentList.Arguments.Count == 2
                && method.Parameters[1].Type is INamedTypeSymbol { DelegateInvokeMethod: { Parameters.Length: 1 } inspect }
                && inspect.ReturnType.SpecialType == SpecialType.System_String
                && SymbolEqualityComparer.Default.Equals(inspect.Parameters[0].Type, exceptionType))
                return;

            if (IsResultDiscarded(invocation, context.SemanticModel, context.CancellationToken))
                Report(context, invocation, exceptionType);

            return;
        }

        if (IsFluentThrow(method))
        {
            if (!IsFluentChainedOrAssigned(invocation, context.SemanticModel, context.CancellationToken))
                Report(context, invocation, exceptionType);
        }
    }

    private static void Report(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax assertion, ITypeSymbol exceptionType)
    {
        if (Advice(assertion, exceptionType, context.SemanticModel, context.CancellationToken) is { } advice)
            context.ReportDiagnostic(Diagnostic.Create(Rule, assertion.GetLocation(), exceptionType.Name, advice));
    }

    /// <summary>The advice for a type-only assertion, or null when the test injects only the type, so there is nothing more to check.</summary>
    private static string? Advice(InvocationExpressionSyntax assertion, ITypeSymbol exceptionType, SemanticModel model, System.Threading.CancellationToken ct)
    {
        var body = assertion.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        if (body is null)
            return GeneralAdvice;

        var injected = false;
        foreach (var node in body.DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax call when call != assertion:
                    var name = call.Expression switch
                    {
                        MemberAccessExpressionSyntax member => member.Name,
                        SimpleNameSyntax simple => simple,
                        _ => null,
                    };
                    if (name is null || !InjectionMethods.Contains(name.Identifier.ValueText))
                        break;

                    // stub.Throws<InvalidOperationException>(): the test controls only the type, and the assertion checks it.
                    if (call.ArgumentList.Arguments.Count == 0
                        && name is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } generic
                        && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(generic.TypeArgumentList.Arguments[0], ct).Type, exceptionType))
                        return null;

                    // new X(...), or a local holding one, passed to a stub's Throws/ThrowsAsync or to Task.FromException.
                    injected |= call.ArgumentList.Arguments.Any(a => CreatesException(a.Expression, exceptionType, model, ct));
                    break;

                case ThrowStatementSyntax { Expression: { } thrown }:
                    injected |= CreatesException(thrown, exceptionType, model, ct);
                    break;

                case ThrowExpressionSyntax throwExpression:
                    injected |= CreatesException(throwExpression.Expression, exceptionType, model, ct);
                    break;
            }
        }

        return injected ? InjectedAdvice : GeneralAdvice;
    }

    private static bool CreatesException(ExpressionSyntax expression, ITypeSymbol exceptionType, SemanticModel model, System.Threading.CancellationToken ct)
    {
        while (expression is ParenthesizedExpressionSyntax paren)
            expression = paren.Expression;

        if (expression is IdentifierNameSyntax
            && model.GetSymbolInfo(expression, ct).Symbol is ILocalSymbol local
            && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is VariableDeclaratorSyntax { Initializer.Value: { } initializer })
            expression = initializer;

        return expression is BaseObjectCreationExpressionSyntax creation
            && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(creation, ct).Type, exceptionType);
    }

    private static bool IsAssertThrows(IMethodSymbol method) =>
        AssertThrowMethods.Contains(method.Name)
        && method.ContainingType is { Name: "Assert" } type
        && type.ContainingNamespace.ToDisplayString() is "Xunit" or "NUnit.Framework" or "Microsoft.VisualStudio.TestTools.UnitTesting";

    private static bool IsFluentThrow(IMethodSymbol method)
    {
        if (!FluentThrowMethods.Contains(method.Name))
            return false;

        var ns = method.ContainingNamespace.ToDisplayString();
        return ns is "FluentAssertions" or "AwesomeAssertions"
            || ns.StartsWith("FluentAssertions.", StringComparison.Ordinal)
            || ns.StartsWith("AwesomeAssertions.", StringComparison.Ordinal);
    }

    private static bool IsResultDiscarded(InvocationExpressionSyntax invocation, SemanticModel semanticModel, System.Threading.CancellationToken ct)
    {
        SyntaxNode current = WalkUpWrappers(invocation);

        if (current.Parent is ExpressionStatementSyntax)
            return true;

        if (current.Parent is AssignmentExpressionSyntax { Left: var target }
            && IsDiscardTarget(target, semanticModel, ct))
            return true;

        // `var ex = Assert.Throws<T>(...);` with `ex` never read checks no more than discarding the result.
        if (current.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }
            && IsUnreadLocal(declarator, semanticModel, ct))
            return true;

        if (current.Parent is ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax methodDecl })
        {
            var methodSym = semanticModel.GetDeclaredSymbol(methodDecl, ct);
            if (methodSym is not null && (methodSym.ReturnsVoid || methodSym.ReturnType.ToDisplayString() == "System.Threading.Tasks.Task"))
                return true;
        }

        return false;
    }

    /// <summary>
    /// A local declared by <paramref name="declarator"/> (in a plain block or switch section) that nothing in its scope
    /// mentions, except a `_ = local;` discard. Any other mention, even a write or a nameof, counts as a read.
    /// </summary>
    private static bool IsUnreadLocal(VariableDeclaratorSyntax declarator, SemanticModel model, System.Threading.CancellationToken ct)
    {
        if (declarator.Parent is not VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax statement }
            || statement.UsingKeyword.IsKind(SyntaxKind.UsingKeyword)
            || statement.Parent is not (BlockSyntax or SwitchSectionSyntax)
            || model.GetDeclaredSymbol(declarator, ct) is not ILocalSymbol { DeclaringSyntaxReferences.Length: 1 } local)
            return false;

        // A switch section's locals are in scope across the whole switch.
        var scope = statement.Parent is SwitchSectionSyntax section ? section.Parent! : statement.Parent;
        var name = local.Name;
        foreach (var node in scope.DescendantNodes())
        {
            if (node is not IdentifierNameSyntax identifier || identifier.Identifier.ValueText != name)
                continue;

            if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, ct).Symbol, local))
                continue;

            if (identifier.Parent is AssignmentExpressionSyntax { Left: var target, Parent: ExpressionStatementSyntax } discard
                && discard.Right == identifier
                && IsDiscardTarget(target, model, ct))
                continue;

            return false;
        }

        return true;
    }

    private static bool IsDiscardTarget(ExpressionSyntax target, SemanticModel model, System.Threading.CancellationToken ct) =>
        target is IdentifierNameSyntax { Identifier.ValueText: "_" }
        && model.GetSymbolInfo(target, ct).Symbol is IDiscardSymbol;

    private static bool IsFluentChainedOrAssigned(InvocationExpressionSyntax invocation, SemanticModel semanticModel, System.Threading.CancellationToken ct)
    {
        SyntaxNode current = WalkUpWrappers(invocation);

        // Chained with .WithMessage / .Where / .WithParameterName / .WithInnerException / .Which
        if (current.Parent is MemberAccessExpressionSyntax memberAccess
            && memberAccess.Expression == current
            && FluentChainMethods.Contains(memberAccess.Name.Identifier.ValueText))
        {
            // .WithMessage("*") matches any message: judge what follows it instead.
            if (memberAccess.Parent is InvocationExpressionSyntax chained && IsWildcardMessage(memberAccess, chained))
                return IsFluentChainedOrAssigned(chained, semanticModel, ct);

            return true;
        }

        // Assigned to a variable that is read, returned from a non-Task/void method, or passed to another method.
        if (IsResultDiscarded(invocation, semanticModel, ct))
            return false;

        return true;
    }

    private static bool IsWildcardMessage(MemberAccessExpressionSyntax access, InvocationExpressionSyntax call) =>
        access.Name.Identifier.ValueText == "WithMessage"
        && call.Expression == access
        && call.ArgumentList.Arguments.Count == 1
        && call.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax literal
        && literal.IsKind(SyntaxKind.StringLiteralExpression)
        && literal.Token.ValueText.Length > 0
        && literal.Token.ValueText.Trim('*').Length == 0;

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
