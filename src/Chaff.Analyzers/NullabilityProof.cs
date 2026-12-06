using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Chaff;

/// <summary>
/// Separates "flow analysis proved this non-null" from "it was declared non-null". A non-null annotation is a promise
/// the compiler only warns about (CS8618 and friends), so SLOP0011 needs evidence that something was actually checked
/// or is non-null by construction.
/// </summary>
/// <remarks>
/// Like the compiler, this assumes a property read twice in the same method returns the same value: a check on
/// <c>x.P</c> stays valid for later reads of <c>x.P</c> in that method.
/// </remarks>
internal static class NullabilityProof
{
    /// <summary>True when <paramref name="expression"/> is non-null at its position and that is not merely declared.</summary>
    public static bool IsProvenNonNull(ExpressionSyntax expression, SemanticModel model, int depth, CancellationToken ct)
    {
        expression = Unwrap(expression);
        if (IsInherentlyNonNull(expression, model, ct))
            return true;

        var nullability = model.GetTypeInfo(expression, ct).Nullability;

        // Oblivious (#nullable disable) types report NotNull while knowing nothing.
        if (nullability.Annotation == NullableAnnotation.None || nullability.FlowState != NullableFlowState.NotNull)
            return false;

        return IsFlowProven(expression, model, depth, ct);
    }

    private static bool IsFlowProven(ExpressionSyntax expression, SemanticModel model, int depth, CancellationToken ct)
    {
        if (depth <= 0)
            return false;

        switch (expression)
        {
            case CastExpressionSyntax cast:
                return IsProvenNonNull(cast.Expression, model, depth - 1, ct);
            case ConditionalExpressionSyntax conditional:
                return IsProvenNonNull(conditional.WhenTrue, model, depth - 1, ct)
                    && IsProvenNonNull(conditional.WhenFalse, model, depth - 1, ct);
            case BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression):
                return IsProvenNonNull(coalesce.Right, model, depth - 1, ct);
        }

        switch (model.GetSymbolInfo(expression, ct).Symbol)
        {
            // A lambda parameter's annotation comes from inference over the delegate type, not from a declaration.
            case IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.LambdaMethod or MethodKind.AnonymousFunction } }:
                return false;

            // Declared nullable, yet NotNull here: flow analysis saw a check (or an assignment of a non-null value).
            case IParameterSymbol parameter:
                return parameter.RefKind == RefKind.None && parameter.NullableAnnotation == NullableAnnotation.Annotated;
            case IPropertySymbol property:
                return property.NullableAnnotation == NullableAnnotation.Annotated;
            case IFieldSymbol field:
                return field.NullableAnnotation == NullableAnnotation.Annotated;

            case ILocalSymbol local:
                return IsLocalProven(local, model, depth - 1, ct);

            // Method results (NotNullIfNotNull and friends only forward the trust placed in their arguments),
            // `x!`, `await`, array elements and anything else: untrusted.
            default:
                return false;
        }
    }

    private static bool IsInherentlyNonNull(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
    {
        switch (expression.Kind())
        {
            case SyntaxKind.ObjectCreationExpression:
            case SyntaxKind.ImplicitObjectCreationExpression:
            case SyntaxKind.AnonymousObjectCreationExpression:
            case SyntaxKind.ArrayCreationExpression:
            case SyntaxKind.ImplicitArrayCreationExpression:
            case SyntaxKind.CollectionExpression:
            case SyntaxKind.StringLiteralExpression:
            case SyntaxKind.NumericLiteralExpression:
            case SyntaxKind.InterpolatedStringExpression:
            case SyntaxKind.ThisExpression:
            case SyntaxKind.BaseExpression:
            case SyntaxKind.TypeOfExpression:
            case SyntaxKind.SimpleLambdaExpression:
            case SyntaxKind.ParenthesizedLambdaExpression:
            case SyntaxKind.AnonymousMethodExpression:
                return true;

            case SyntaxKind.AddExpression:
                return model.GetOperation(expression, ct) is IBinaryOperation
                {
                    OperatorMethod: null,
                    Type.SpecialType: SpecialType.System_String,
                };
        }

        // Constants: nameof(...), const strings.
        var constant = model.GetConstantValue(expression, ct);
        return constant.HasValue && constant.Value is not null;
    }

    private static bool IsLocalProven(ILocalSymbol local, SemanticModel model, int depth, CancellationToken ct)
    {
        if (depth <= 0 || local.IsRef || local.DeclaringSyntaxReferences.Length != 1)
            return false;

        var declaration = local.DeclaringSyntaxReferences[0].GetSyntax(ct);
        if (declaration.SyntaxTree != model.SyntaxTree)
            return false;

        switch (declaration)
        {
            case VariableDeclaratorSyntax declarator:
                if (declarator.Initializer is { } initializer && !IsTrustedValue(initializer.Value, model, depth, ct))
                    return false;
                break;

            // `is T x`, `is { } x`, `case T x`: the pattern itself rejects null.
            case SingleVariableDesignationSyntax { Parent: DeclarationPatternSyntax or RecursivePatternSyntax }:
                break;

            case CatchDeclarationSyntax:
                break;

            case ForEachStatementSyntax forEach:
                if (model.GetForEachStatementInfo(forEach).ElementType?.NullableAnnotation != NullableAnnotation.Annotated)
                    return false;
                break;

            // `out var x`, deconstruction, `is var x`, `foreach (var (a, b) in ...)`, query variables...
            default:
                return false;
        }

        var scope = Scope(declaration);
        if (scope is null)
            return false;

        foreach (var identifier in scope.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (identifier.Identifier.ValueText != local.Name
                || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, ct).Symbol, local))
                continue;

            if (!IsTrustedUse(identifier, model, depth, ct))
                return false;
        }

        return true;
    }

    /// <summary>A read is fine; every write must store a trusted value.</summary>
    private static bool IsTrustedUse(IdentifierNameSyntax identifier, SemanticModel model, int depth, CancellationToken ct)
    {
        SyntaxNode node = identifier;
        while (node.Parent is ParenthesizedExpressionSyntax)
            node = node.Parent;

        switch (node.Parent)
        {
            case AssignmentExpressionSyntax assignment when assignment.Left == node:
                return assignment.Kind() switch
                {
                    SyntaxKind.SimpleAssignmentExpression => assignment.RefKeyword() is false && IsTrustedValue(assignment.Right, model, depth, ct),
                    SyntaxKind.CoalesceAssignmentExpression => IsTrustedValue(assignment.Right, model, depth, ct),
                    SyntaxKind.AddAssignmentExpression => model.GetOperation(assignment, ct) is ICompoundAssignmentOperation
                    {
                        OperatorMethod: null,
                        Type.SpecialType: SpecialType.System_String,
                        Value: var operand,
                    } && operand.Type?.TypeKind != TypeKind.Dynamic,
                    _ => false,
                };

            case ArgumentSyntax argument when !argument.RefKindKeyword.IsKind(SyntaxKind.None):
                // `ref x` / `out x` let the callee store anything; `in x` cannot write.
                return argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword) && !IsDeconstructionTarget(argument);

            case ArgumentSyntax argument when IsDeconstructionTarget(argument):
                return false;

            case RefExpressionSyntax:
            case PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression):
            case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression):
                return false;

            default:
                return true;
        }
    }

    /// <summary>`(x, y) = ...`: the local is an element of a tuple on the left of an assignment.</summary>
    private static bool IsDeconstructionTarget(ArgumentSyntax argument)
    {
        SyntaxNode node = argument;
        while (node.Parent is TupleExpressionSyntax tuple)
        {
            node = tuple;
            while (node.Parent is ParenthesizedExpressionSyntax)
                node = node.Parent;

            if (node.Parent is AssignmentExpressionSyntax assignment && assignment.Left == node)
                return true;
            if (node.Parent is not ArgumentSyntax outer)
                return false;
            node = outer;
        }

        return false;
    }

    /// <summary>
    /// A value stored into the local. Maybe-null values are fine (a later NotNull then proves a check);
    /// a NotNull value must itself be proven, not merely declared.
    /// </summary>
    private static bool IsTrustedValue(ExpressionSyntax value, SemanticModel model, int depth, CancellationToken ct)
    {
        value = Unwrap(value);
        if (IsInherentlyNonNull(value, model, ct))
            return true;

        var info = model.GetTypeInfo(value, ct);
        if (info.Type is { IsValueType: true })
            return false;

        var nullability = info.Nullability;
        if (nullability.Annotation == NullableAnnotation.None)
            return false;

        if (nullability.FlowState == NullableFlowState.MaybeNull)
            return true;

        return IsFlowProven(value, model, depth, ct);
    }

    private static SyntaxNode? Scope(SyntaxNode declaration)
    {
        foreach (var ancestor in declaration.Ancestors())
        {
            switch (ancestor)
            {
                case GlobalStatementSyntax global:
                    return global.Parent;
                case MemberDeclarationSyntax member:
                    return member;
            }
        }

        return null;
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax paren)
            expression = paren.Expression;
        return expression;
    }

    private static bool RefKeyword(this AssignmentExpressionSyntax assignment) =>
        assignment.Right is RefExpressionSyntax;
}
