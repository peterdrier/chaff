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
    internal const string FixCoalesce = "Coalesce";
    internal const string FixConditionalAccess = "ConditionalAccess";
    internal const string FixUnwrapConditionalCoalesce = "UnwrapConditionalCoalesce";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Redundant null-coalescing or conditional access",
        messageFormat: "{0}",
        category: "Chaff.Nullability",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Flags `?? \"\"` / `?? string.Empty` inside string interpolations, and `??` or `?.` on expressions that nullable flow analysis already proves non-null.");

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

        var properties = ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixCoalesce);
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

        var left = UnwrapParens(coalesce.Left);

        // Special case: `nonNull?.ValueProp ?? fallback` where `?.` alone lifted a non-nullable value type to Nullable<T>.
        if (left is ConditionalAccessExpressionSyntax condAccess
            && IsDirectLiftedNonNullableValueType(condAccess, context.SemanticModel, context.CancellationToken)
            && IsNonNullReference(condAccess.Expression, context.SemanticModel, context.CancellationToken))
        {
            var properties = ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixUnwrapConditionalCoalesce);
            context.ReportDiagnostic(Diagnostic.Create(
                Rule,
                coalesce.GetLocation(),
                properties,
                "Expression is already non-null; remove redundant '?.' and '??'"));
            return;
        }

        if (!IsNonNullReference(left, context.SemanticModel, context.CancellationToken))
            return;

        var props = ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixCoalesce);
        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            coalesce.GetLocation(),
            props,
            "Expression is never null here; remove redundant '??'"));
    }

    private static void AnalyzeConditionalAccess(SyntaxNodeAnalysisContext context)
    {
        var conditionalAccess = (ConditionalAccessExpressionSyntax)context.Node;
        if (!IsNullableAnalysisEnabled(context.SemanticModel, conditionalAccess.SpanStart))
            return;

        // If this `?.` directly lifted a non-nullable value type to Nullable<T> and is the left side of `??`,
        // AnalyzeCoalesce handles the combined `s?.Length ?? 0` -> `s.Length` so fixing doesn't break compilation.
        if (IsDirectLiftedNonNullableValueType(conditionalAccess, context.SemanticModel, context.CancellationToken)
            && IsLeftOfCoalesce(conditionalAccess))
        {
            return;
        }

        if (!IsNonNullReference(conditionalAccess.Expression, context.SemanticModel, context.CancellationToken))
            return;

        var props = ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixConditionalAccess);
        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            conditionalAccess.OperatorToken.GetLocation(),
            props,
            "Expression is never null here; replace '?.' with '.'"));
    }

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

        // Skip oblivious types from #nullable-disabled assemblies (Annotation == None reports FlowState == NotNull
        // even though nullability is unknown and runtime nulls are common).
        if (typeInfo.Nullability.Annotation == NullableAnnotation.None)
            return false;

        if (typeInfo.Nullability.FlowState != NullableFlowState.NotNull)
            return false;

        if (IsPublicOrProtectedParameter(expression, model, ct))
            return false;

        return true;
    }

    private static bool IsPublicOrProtectedParameter(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
    {
        if (model.GetSymbolInfo(expression, ct).Symbol is not IParameterSymbol param)
            return false;

        var owner = param.ContainingSymbol;
        if (owner is null)
            return false;

        return owner.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;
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

    private static bool IsLeftOfCoalesce(SyntaxNode node)
    {
        var current = node;
        while (current.Parent is ParenthesizedExpressionSyntax)
            current = current.Parent;

        return current.Parent is BinaryExpressionSyntax binary
            && binary.IsKind(SyntaxKind.CoalesceExpression)
            && binary.Left == current;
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
