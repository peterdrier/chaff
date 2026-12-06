using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RedundantNullCoalescingAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0011";
    internal const string FixKindProperty = "FixKind";

    /// <summary>The only fixable shape: `?? ""` inside a plain string interpolation, where null already renders as "".</summary>
    internal const string FixInterpolationEmpty = "InterpolationEmpty";

    // Recursion limit when proving a local non-null through the values assigned to it.
    private const int MaxProofDepth = 4;

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Redundant null-coalescing or conditional access",
        messageFormat: "{0}",
        category: "Chaff.Nullability",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "Flags `?? \"\"` / `?? string.Empty` inside string interpolations (fixable), and `??` or `?.` on expressions that nullable flow analysis proves non-null (not fixable). " +
            "A non-null annotation alone is not proof: configuration POCOs, EF navigations and deserialized models are routinely null despite one. " +
            "A member, field or parameter is trusted only when it is declared nullable (`T?`) and flow analysis has seen a check; " +
            "a local only when every value assigned to it is proven or inherently non-null. " +
            "Like the compiler, the rule assumes a property read twice in one method returns the same value.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeInterpolation, SyntaxKind.Interpolation);
        context.RegisterSyntaxNodeAction(AnalyzeCoalesce, SyntaxKind.CoalesceExpression);
        context.RegisterSyntaxNodeAction(AnalyzeConditionalAccess, SyntaxKind.ConditionalAccessExpression);
    }

    private static void AnalyzeInterpolation(SyntaxNodeAnalysisContext context)
    {
        var interpolation = (InterpolationSyntax)context.Node;
        if (interpolation.FormatClause is not null || interpolation.AlignmentClause is not null)
            return;

        if (interpolation.Parent is not InterpolatedStringExpressionSyntax interpolatedString)
            return;

        // Only safe when producing a plain string (not FormattableString / custom SQL handlers where null != "").
        var converted = context.SemanticModel.GetTypeInfo(interpolatedString, context.CancellationToken).ConvertedType;
        if (converted?.SpecialType != SpecialType.System_String)
            return;

        if (UnwrapParens(interpolation.Expression) is not BinaryExpressionSyntax coalesce
            || !coalesce.IsKind(SyntaxKind.CoalesceExpression))
            return;

        if (!IsEmptyStringExpression(coalesce.Right, context.SemanticModel, context.CancellationToken))
            return;

        // A non-string left side (say, a type with an implicit conversion to string) would format differently without the `??`.
        if (context.SemanticModel.GetTypeInfo(coalesce.Left, context.CancellationToken).Type?.SpecialType != SpecialType.System_String)
            return;

        var properties = ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixInterpolationEmpty);
        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            coalesce.GetLocation(),
            properties,
            "Remove redundant '?? \"\"' inside string interpolation; null already interpolates as an empty string"));
    }

    private static void AnalyzeCoalesce(SyntaxNodeAnalysisContext context)
    {
        var coalesce = (BinaryExpressionSyntax)context.Node;

        // Avoid double-reporting if AnalyzeInterpolation already flags this coalesce node.
        if (IsHandledByInterpolation(coalesce, context.SemanticModel, context.CancellationToken))
            return;

        if (!IsNullableAnalysisEnabled(context.SemanticModel, coalesce.SpanStart))
            return;

        var model = context.SemanticModel;
        var ct = context.CancellationToken;
        var left = UnwrapParens(coalesce.Left);
        var coalesceType = model.GetTypeInfo(coalesce, ct).Type;

        // Special case: `nonNull?.ValueProp ?? fallback` where `?.` alone lifted a non-nullable value type to Nullable<T>.
        // Only when dropping both leaves the type unchanged (`int`, not `int?` because the fallback is `int?`).
        if (left is ConditionalAccessExpressionSyntax condAccess
            && IsDirectLiftedNonNullableValueType(condAccess, model, ct))
        {
            if (SameType(coalesceType, model.GetTypeInfo(condAccess.WhenNotNull, ct).Type)
                && IsNonNullReference(condAccess.Expression, model, ct))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Rule,
                    coalesce.GetLocation(),
                    "Expression is already non-null; remove redundant '?.' and '??'"));
            }

            return;
        }

        // `a ?? b` must have the type of `a`, or removing `?? b` changes the expression's type.
        if (!SameType(coalesceType, model.GetTypeInfo(left, ct).Type))
            return;

        if (!IsNonNullReference(left, model, ct))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            coalesce.GetLocation(),
            "Expression is never null here; remove redundant '??'"));
    }

    private static void AnalyzeConditionalAccess(SyntaxNodeAnalysisContext context)
    {
        var conditionalAccess = (ConditionalAccessExpressionSyntax)context.Node;
        if (!IsNullableAnalysisEnabled(context.SemanticModel, conditionalAccess.SpanStart))
            return;

        var model = context.SemanticModel;
        var ct = context.CancellationToken;

        // `x?.Count` is `int?` while `x.Count` is `int`: dropping the `?.` would change the expression's type
        // (CS0019 on a following `?? false`, a different overload for a lambda body, and so on).
        // The `x?.Count ?? 0` form is reported once, by AnalyzeCoalesce.
        if (!SameType(model.GetTypeInfo(conditionalAccess, ct).Type, model.GetTypeInfo(conditionalAccess.WhenNotNull, ct).Type))
            return;

        if (!IsNonNullReference(conditionalAccess.Expression, model, ct))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            conditionalAccess.OperatorToken.GetLocation(),
            "Expression is never null here; replace '?.' with '.'"));
    }

    private static bool SameType(ITypeSymbol? a, ITypeSymbol? b) =>
        a is not null && b is not null && SymbolEqualityComparer.Default.Equals(a, b);

    private static bool IsNullableAnalysisEnabled(SemanticModel model, int position)
    {
        var ctx = model.GetNullableContext(position);
        return (ctx & NullableContext.AnnotationsEnabled) != 0
            && (ctx & NullableContext.WarningsEnabled) != 0;
    }

    private static bool IsNonNullReference(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
    {
        expression = UnwrapParens(expression);
        var typeInfo = model.GetTypeInfo(expression, ct);
        if (typeInfo.Type is null || typeInfo.Type.TypeKind == TypeKind.Error)
            return false;

        // Skip value types (including Nullable<T>, where `??` unwraps T? -> T).
        if (typeInfo.Type.IsValueType)
            return false;

        return NullabilityProof.IsProvenNonNull(expression, model, MaxProofDepth, ct);
    }

    private static bool IsDirectLiftedNonNullableValueType(ConditionalAccessExpressionSyntax condAccess, SemanticModel model, CancellationToken ct)
    {
        var outerType = model.GetTypeInfo(condAccess, ct).Type;
        if (outerType is not INamedTypeSymbol namedOuter
            || namedOuter.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
        {
            return false;
        }

        // Only true if WhenNotNull itself is a non-nullable value type (not already Nullable<T> and no nested `?.`).
        if (condAccess.WhenNotNull is ConditionalAccessExpressionSyntax)
            return false;

        foreach (var descendant in condAccess.WhenNotNull.DescendantNodes())
        {
            if (descendant is ConditionalAccessExpressionSyntax)
                return false;
        }

        var innerType = model.GetTypeInfo(condAccess.WhenNotNull, ct).Type;
        if (innerType is null || !innerType.IsValueType)
            return false;

        return innerType is not INamedTypeSymbol namedInner
            || namedInner.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;
    }

    private static bool IsHandledByInterpolation(BinaryExpressionSyntax coalesce, SemanticModel model, CancellationToken ct)
    {
        SyntaxNode current = coalesce;
        while (current.Parent is ParenthesizedExpressionSyntax)
            current = current.Parent;

        if (current.Parent is not InterpolationSyntax interpolation)
            return false;

        if (interpolation.FormatClause is not null || interpolation.AlignmentClause is not null)
            return false;

        if (interpolation.Parent is not InterpolatedStringExpressionSyntax interpolatedString)
            return false;

        var converted = model.GetTypeInfo(interpolatedString, ct).ConvertedType;
        if (converted?.SpecialType != SpecialType.System_String)
            return false;

        return IsEmptyStringExpression(coalesce.Right, model, ct);
    }

    private static bool IsEmptyStringExpression(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
    {
        expression = UnwrapParens(expression);
        if (expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            return literal.Token.ValueText.Length == 0;

        if (model.GetSymbolInfo(expression, ct).Symbol is IFieldSymbol field
            && field.Name == "Empty"
            && field.ContainingType?.SpecialType == SpecialType.System_String)
        {
            return true;
        }

        return false;
    }

    private static ExpressionSyntax UnwrapParens(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax paren)
            expression = paren.Expression;
        return expression;
    }
}
