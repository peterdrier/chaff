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

    // Recursion limit when proving a local non-null through the values assigned to it.
    private const int MaxProofDepth = 4;

    private const string NoForgiving = "; do not substitute '!'";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Redundant null-coalescing or conditional access",
        messageFormat: "{0}",
        category: "Chaff.Nullability",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "Flags `?? \"\"` / `?? string.Empty` inside plain string interpolations, and `??` or `?.` on expressions that nullable flow analysis proves non-null. " +
            "A non-null annotation alone is not proof: configuration POCOs, EF navigations and deserialized models are routinely null despite one. " +
            "A member, field or parameter is trusted only when it is declared nullable (`T?`) and a C# null check dominates the use; " +
            "a local only when every value assigned to it is proven or inherently non-null, or a check dominates the use. " +
            "`x!`, `Debug.Assert` and attributes such as `[DoesNotReturnIf]` or `[NotNull]` are not checks. " +
            "A check on a field or property holds until the next call, property/indexer read, `await` or assignment, including later condition operands. " +
            "User-defined conversions and `new T()` without constraints excluding nullable value types are not proof.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeCoalesce, SyntaxKind.CoalesceExpression);
        context.RegisterSyntaxNodeAction(AnalyzeConditionalAccess, SyntaxKind.ConditionalAccessExpression);
    }

    private static void AnalyzeCoalesce(SyntaxNodeAnalysisContext context)
    {
        var coalesce = (BinaryExpressionSyntax)context.Node;
        var model = context.SemanticModel;
        var ct = context.CancellationToken;

        if (IsRedundantInterpolationCoalesce(coalesce, model, ct))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule,
                coalesce.GetLocation(),
                "Null and the empty fallback render identically in this interpolation"));
            return;
        }

        if (!IsNullableAnalysisEnabled(model, coalesce.SpanStart))
            return;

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
                    "Expression is already non-null; remove redundant '?.' and '??'" + NoForgiving));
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
            coalesce.Left.IsKind(SyntaxKind.AddExpression)
                ? "'??' never applies here: '+' binds tighter than '??'; check operator precedence before removing it"
                : "Expression is never null here; remove redundant '??'" + NoForgiving));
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
            "Expression is never null here; replace '?.' with '.'" + NoForgiving));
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

    private static bool IsRedundantInterpolationCoalesce(BinaryExpressionSyntax coalesce, SemanticModel model, CancellationToken ct)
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

        if (!IsEmptyStringExpression(coalesce.Right, model, ct))
            return false;

        // A handler or FormattableString can observe the difference between null and an empty string.
        if (model.GetTypeInfo(interpolatedString, ct).ConvertedType?.SpecialType != SpecialType.System_String)
            return false;

        // A non-string left side could use an implicit conversion to string before interpolation.
        return model.GetTypeInfo(coalesce.Left, ct).Type?.SpecialType == SpecialType.System_String;
    }

    private static bool IsEmptyStringExpression(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
    {
        expression = UnwrapParens(expression);
        if (expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            return literal.Token.ValueText.Length == 0;

        var name = expression switch
        {
            MemberAccessExpressionSyntax member => member.Name,
            IdentifierNameSyntax identifier => identifier,
            _ => null,
        };
        return name?.Identifier.ValueText == "Empty"
            && model.GetSymbolInfo(expression, ct).Symbol is IFieldSymbol field
            && field.ContainingType?.SpecialType == SpecialType.System_String;
    }

    private static ExpressionSyntax UnwrapParens(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax paren)
            expression = paren.Expression;
        return expression;
    }
}
