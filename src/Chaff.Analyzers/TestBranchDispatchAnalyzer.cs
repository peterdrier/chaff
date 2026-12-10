using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestBranchDispatchAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0004";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Switch or branch dispatch in parameterized test",
        messageFormat: "Parameterized test '{0}' branches on parameter '{1}'; {2}",
        category: "Chaff.Testing",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A parameterized test that switches or branches on a string or integral parameter hides unrelated test cases behind one theory. " +
            "Reported once per test method. A switch that only looks up a value says to put the value in the data row; a switch inside an assertion says to add an expected-value column.");

    private const string SplitAdvice = "split distinct scenarios into separate tests, or pass the action itself as MemberData when one rule is proven across several calls";
    private const string ValueLookupAdvice = "the switch only looks up a value: put the value in the data row instead";
    private const string ExpectedValueAdvice = "the expected value is computed by a switch: add an expected-value column to the data row instead";

    private static readonly ImmutableHashSet<string> AssertionMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Be", "BeEquivalentTo", "BeSameAs", "Equal", "StrictEqual", "Equivalent", "AreEqual", "AreSame", "That",
        "EqualTo", "Contain", "ContainKey", "HaveCount", "Match", "BeOfType");

    private static readonly ImmutableHashSet<string> ParameterizedTestAttributes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "TheoryAttribute",
        "TestCaseAttribute",
        "TestCaseSourceAttribute",
        "DataRowAttribute",
        "DynamicDataAttribute",
        "ArgumentsAttribute",
        "MethodDataSourceAttribute");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeMethod, SyntaxKind.MethodDeclaration);
    }

    private static void AnalyzeMethod(SyntaxNodeAnalysisContext context)
    {
        var method = (MethodDeclarationSyntax)context.Node;
        if (method.Body is null && method.ExpressionBody is null)
            return;

        if (method.ParameterList.Parameters.Count == 0 || method.AttributeLists.Count == 0)
            return;

        var symbol = context.SemanticModel.GetDeclaredSymbol(method, context.CancellationToken);
        if (symbol is null || !IsParameterizedTest(symbol))
            return;

        var eligibleParams = new HashSet<IParameterSymbol>(SymbolEqualityComparer.Default);
        foreach (var param in symbol.Parameters)
        {
            if (IsStringOrIntegral(param.Type))
                eligibleParams.Add(param);
        }

        if (eligibleParams.Count == 0)
            return;

        // One report per method, at its first dispatch. A real dispatch outranks a value lookup or an expected-value
        // switch, since splitting the test is then the advice that matters.
        (SyntaxToken Keyword, IParameterSymbol Parameter, string Advice, int Rank)? best = null;
        void Consider(SyntaxToken keyword, IParameterSymbol parameter, string? advice)
        {
            if (advice is null)
                return;

            var rank = advice == SplitAdvice ? 0 : 1;
            if (best is null || rank < best.Value.Rank)
                best = (keyword, parameter, advice, rank);
        }

        SyntaxNode root = (SyntaxNode?)method.Body ?? method.ExpressionBody!;
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case SwitchStatementSyntax switchStmt:
                    if (TryGetEligibleParameter(context.SemanticModel, switchStmt.Expression, eligibleParams, context.CancellationToken, out var switchParam))
                        Consider(switchStmt.SwitchKeyword, switchParam, SplitAdvice);

                    break;

                case SwitchExpressionSyntax switchExpr:
                    if (TryGetEligibleParameter(context.SemanticModel, switchExpr.GoverningExpression, eligibleParams, context.CancellationToken, out var exprParam))
                        Consider(switchExpr.SwitchKeyword, exprParam, SwitchExpressionAdvice(context.SemanticModel, switchExpr, context.CancellationToken));

                    break;

                case IfStatementSyntax ifStmt when ifStmt.Parent is not ElseClauseSyntax:
                    if (TryGetIfChainDispatchParameter(context.SemanticModel, ifStmt, eligibleParams, context.CancellationToken, out var ifParam))
                        Consider(ifStmt.IfKeyword, ifParam, SplitAdvice);

                    break;
            }
        }

        if (best is { } found)
            context.ReportDiagnostic(Diagnostic.Create(Rule, found.Keyword.GetLocation(), symbol.Name, found.Parameter.Name, found.Advice));
    }

    /// <summary>The advice for a switch expression, or null when it only builds the fixture or input for each row.</summary>
    private static string? SwitchExpressionAdvice(SemanticModel model, SwitchExpressionSyntax switchExpr, System.Threading.CancellationToken ct)
    {
        if (IsAssertionArgument(switchExpr))
            return ExpectedValueAdvice;

        var plain = true;
        foreach (var arm in switchExpr.Arms)
        {
            if (IsPlainValue(model, arm.Expression, ct))
                continue;
            if (!IsConstructionLike(arm.Expression))
                return SplitAdvice;
            plain = false;
        }

        return plain ? ValueLookupAdvice : null;
    }

    /// <summary>
    /// An object the row's arrange step needs: <c>new T { ... }</c>, <c>new() { ... }</c>, an anonymous object, a
    /// <c>with</c> copy, a field or property, a conditional of those, or a fluent chain rooted at <c>new</c>.
    /// Building different inputs is what a data row is for; it doesn't dispatch to different steps.
    /// </summary>
    private static bool IsConstructionLike(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax paren:
                    expression = paren.Expression;
                    continue;
                case CastExpressionSyntax cast:
                    expression = cast.Expression;
                    continue;
                case BaseObjectCreationExpressionSyntax or AnonymousObjectCreationExpressionSyntax or WithExpressionSyntax
                    or IdentifierNameSyntax or MemberAccessExpressionSyntax:
                    return true;
                case ConditionalExpressionSyntax conditional:
                    return IsConstructionLike(conditional.WhenTrue) && IsConstructionLike(conditional.WhenFalse);
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member }:
                    // new Builder().WithName("x").Build()
                    expression = member.Expression;
                    while (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner })
                        expression = inner.Expression;
                    return UnwrapParens(expression) is BaseObjectCreationExpressionSyntax;
                default:
                    return false;
            }
        }
    }

    /// <summary><c>x.Should().Be(p switch { ... })</c> or <c>Assert.Equal(p switch { ... }, x)</c>.</summary>
    private static bool IsAssertionArgument(SwitchExpressionSyntax switchExpr)
    {
        SyntaxNode current = switchExpr;
        while (current.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
            current = current.Parent;

        if (current.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } })
            return false;

        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };
        return name is not null && AssertionMethods.Contains(name);
    }

    /// <summary>A literal, a constant, <c>null</c>/<c>default</c>, a plain <c>new T(...)</c> of plain values, or a throw.</summary>
    private static bool IsPlainValue(SemanticModel model, ExpressionSyntax expression, System.Threading.CancellationToken ct)
    {
        expression = UnwrapParens(expression);
        switch (expression)
        {
            case ThrowExpressionSyntax:
            case LiteralExpressionSyntax:
            case DefaultExpressionSyntax:
                return true;
            case InterpolatedStringExpressionSyntax interpolated:
                return interpolated.Contents.OfType<InterpolationSyntax>().All(i => IsPlainValue(model, i.Expression, ct));
            case BaseObjectCreationExpressionSyntax creation:
                return creation.Initializer is null
                    && (creation.ArgumentList is null || creation.ArgumentList.Arguments.All(a => IsPlainValue(model, a.Expression, ct)));
            case PrefixUnaryExpressionSyntax or MemberAccessExpressionSyntax or IdentifierNameSyntax or BinaryExpressionSyntax:
                return model.GetConstantValue(expression, ct).HasValue;
            default:
                return false;
        }
    }

    private static bool IsParameterizedTest(IMethodSymbol method)
    {
        foreach (var attr in method.GetAttributes())
        {
            for (var current = attr.AttributeClass; current is not null; current = current.BaseType)
            {
                if (ParameterizedTestAttributes.Contains(current.Name))
                    return true;
            }
        }

        return false;
    }

    private static bool IsStringOrIntegral(ITypeSymbol type) => type.SpecialType switch
    {
        SpecialType.System_String => true,
        SpecialType.System_SByte => true,
        SpecialType.System_Byte => true,
        SpecialType.System_Int16 => true,
        SpecialType.System_UInt16 => true,
        SpecialType.System_Int32 => true,
        SpecialType.System_UInt32 => true,
        SpecialType.System_Int64 => true,
        SpecialType.System_UInt64 => true,
        SpecialType.System_IntPtr => true,
        SpecialType.System_UIntPtr => true,
        _ => false,
    };

    private static bool TryGetEligibleParameter(
        SemanticModel semanticModel,
        ExpressionSyntax expression,
        HashSet<IParameterSymbol> eligibleParams,
        System.Threading.CancellationToken ct,
        out IParameterSymbol parameter)
    {
        parameter = null!;
        expression = UnwrapParens(expression);
        if (semanticModel.GetSymbolInfo(expression, ct).Symbol is IParameterSymbol sym && eligibleParams.Contains(sym))
        {
            parameter = sym;
            return true;
        }

        return false;
    }

    private static bool TryGetIfChainDispatchParameter(
        SemanticModel semanticModel,
        IfStatementSyntax head,
        HashSet<IParameterSymbol> eligibleParams,
        System.Threading.CancellationToken ct,
        out IParameterSymbol matchedParam)
    {
        matchedParam = null!;
        if (head.Else?.Statement is not IfStatementSyntax)
            return false;

        var counts = new Dictionary<IParameterSymbol, int>(SymbolEqualityComparer.Default);
        for (IfStatementSyntax? current = head; current is not null; current = current.Else?.Statement as IfStatementSyntax)
        {
            if (TryGetComparedLiteralParameter(semanticModel, current.Condition, eligibleParams, ct, out var param))
            {
                counts.TryGetValue(param, out var count);
                counts[param] = count + 1;
            }
        }

        foreach (var entry in counts)
        {
            if (entry.Value >= 2)
            {
                matchedParam = entry.Key;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetComparedLiteralParameter(
        SemanticModel semanticModel,
        ExpressionSyntax condition,
        HashSet<IParameterSymbol> eligibleParams,
        System.Threading.CancellationToken ct,
        out IParameterSymbol parameter)
    {
        parameter = null!;
        condition = UnwrapParens(condition);

        if (condition is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.EqualsExpression))
        {
            if (IsStringOrIntegralLiteral(binary.Right)
                && TryGetEligibleParameter(semanticModel, binary.Left, eligibleParams, ct, out parameter))
                return true;

            if (IsStringOrIntegralLiteral(binary.Left)
                && TryGetEligibleParameter(semanticModel, binary.Right, eligibleParams, ct, out parameter))
                return true;
        }
        else if (condition is IsPatternExpressionSyntax isPattern
            && isPattern.Pattern is ConstantPatternSyntax constantPattern
            && IsStringOrIntegralLiteral(constantPattern.Expression)
            && TryGetEligibleParameter(semanticModel, isPattern.Expression, eligibleParams, ct, out parameter))
        {
            return true;
        }
        else if (condition is InvocationExpressionSyntax invocation
            && invocation.Expression is MemberAccessExpressionSyntax memberAccess
            && string.Equals(memberAccess.Name.Identifier.ValueText, "Equals", StringComparison.Ordinal))
        {
            var args = invocation.ArgumentList.Arguments;
            if (args.Count is 1 or 2
                && IsStringOrIntegralLiteral(args[0].Expression)
                && TryGetEligibleParameter(semanticModel, memberAccess.Expression, eligibleParams, ct, out parameter))
            {
                return true;
            }

            if (args.Count is 2 or 3)
            {
                if (IsStringOrIntegralLiteral(args[1].Expression)
                    && TryGetEligibleParameter(semanticModel, args[0].Expression, eligibleParams, ct, out parameter))
                    return true;
                if (IsStringOrIntegralLiteral(args[0].Expression)
                    && TryGetEligibleParameter(semanticModel, args[1].Expression, eligibleParams, ct, out parameter))
                    return true;
            }
        }

        return false;
    }

    private static bool IsStringOrIntegralLiteral(ExpressionSyntax expression)
    {
        expression = UnwrapParens(expression);
        if (expression is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression or (int)SyntaxKind.UnaryPlusExpression } unary)
            expression = UnwrapParens(unary.Operand);

        return expression.IsKind(SyntaxKind.StringLiteralExpression)
            || expression.IsKind(SyntaxKind.NumericLiteralExpression);
    }

    private static ExpressionSyntax UnwrapParens(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax paren)
            expression = paren.Expression;
        return expression;
    }
}
