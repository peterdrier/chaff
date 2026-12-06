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
        messageFormat: "Parameterized test '{0}' branches on parameter '{1}'; split distinct scenarios into separate tests instead of dispatching on a parameter",
        category: "Chaff.Testing",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A parameterized test that switches or branches on a string or integral parameter hides unrelated test cases behind one theory.");

    private static readonly ImmutableHashSet<string> ParameterizedTestAttributes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "TheoryAttribute",
        "TestCaseAttribute",
        "TestCaseSourceAttribute",
        "DataRowAttribute",
        "DynamicDataAttribute");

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

        SyntaxNode root = (SyntaxNode?)method.Body ?? method.ExpressionBody!;
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case SwitchStatementSyntax switchStmt:
                    if (TryGetEligibleParameter(context.SemanticModel, switchStmt.Expression, eligibleParams, context.CancellationToken, out var switchParam))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Rule, switchStmt.SwitchKeyword.GetLocation(), symbol.Name, switchParam.Name));
                    }

                    break;

                case SwitchExpressionSyntax switchExpr:
                    if (TryGetEligibleParameter(context.SemanticModel, switchExpr.GoverningExpression, eligibleParams, context.CancellationToken, out var exprParam))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Rule, switchExpr.SwitchKeyword.GetLocation(), symbol.Name, exprParam.Name));
                    }

                    break;

                case IfStatementSyntax ifStmt when ifStmt.Parent is not ElseClauseSyntax:
                    if (TryGetIfChainDispatchParameter(context.SemanticModel, ifStmt, eligibleParams, context.CancellationToken, out var ifParam))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Rule, ifStmt.IfKeyword.GetLocation(), symbol.Name, ifParam.Name));
                    }

                    break;
            }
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
