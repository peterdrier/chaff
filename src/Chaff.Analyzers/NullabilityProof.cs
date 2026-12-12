using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

/// <summary>
/// Separates "the code proved this non-null" from "it was declared non-null". A non-null annotation is a promise
/// the compiler only warns about (CS8618 and friends), and compiler flow state also trusts `x!`, attributes such as
/// <c>[DoesNotReturnIf]</c> and <c>[NotNull]</c>, and <c>[Conditional]</c> asserts. So SLOP0011 needs the compiler's
/// NotNull flow state and a C# null guard that dominates the use, or a value that is non-null by construction.
/// </summary>
/// <remarks>
/// A guard on a field, property or captured variable holds only until the next call, object creation, <c>await</c>,
/// property/indexer read, assignment, increment, <c>yield</c>, <c>foreach</c> or query; between those, like the compiler, this assumes a
/// property read twice returns the same value.
/// </remarks>
internal static class NullabilityProof
{
    /// <summary>True when <paramref name="expression"/> is non-null at its position and that is not merely declared.</summary>
    public static bool IsProvenNonNull(ExpressionSyntax expression, SemanticModel model, int depth, CancellationToken ct)
    {
        if (HasUntrustedConversion(expression, model, ct))
            return false;
        expression = Unwrap(expression);
        if (expression.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            return false;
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
                return model.GetOperation(coalesce, ct) is ICoalesceOperation { ValueConversion.IsUserDefined: false }
                    && IsProvenNonNull(coalesce.Right, model, depth - 1, ct);
        }

        switch (model.GetSymbolInfo(expression, ct).Symbol)
        {
            // A lambda parameter's annotation comes from inference over the delegate type, not from a declaration.
            case IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.LambdaMethod or MethodKind.AnonymousFunction } }:
                return false;

            // Declared nullable, and a guard dominates this use.
            case IParameterSymbol parameter:
                return parameter.RefKind == RefKind.None && parameter.NullableAnnotation == NullableAnnotation.Annotated
                    && IsGuarded(expression, model, depth - 1, ct);
            case IPropertySymbol property:
                return property.NullableAnnotation == NullableAnnotation.Annotated && IsGuarded(expression, model, depth - 1, ct);
            case IFieldSymbol field:
                return field.NullableAnnotation == NullableAnnotation.Annotated && IsGuarded(expression, model, depth - 1, ct);

            case ILocalSymbol local:
                return !local.IsRef && (IsLocalProven(local, model, depth - 1, ct) || IsGuarded(expression, model, depth - 1, ct));

            // Method results (NotNullIfNotNull and friends only forward the trust placed in their arguments),
            // `await`, array elements and anything else: untrusted.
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
                // `new T()` can be default(Nullable<U>) under only a `new()` constraint.
                var createdType = model.GetTypeInfo(expression, ct).Type;
                return createdType is { IsReferenceType: true }
                    || (createdType is { IsValueType: true }
                        && createdType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T);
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

    /// <summary>Every value the local ever holds is proven non-null: no guard needed.</summary>
    private static bool IsLocalProven(ILocalSymbol local, SemanticModel model, int depth, CancellationToken ct)
    {
        if (depth <= 0 || local.DeclaringSyntaxReferences.Length != 1)
            return false;

        var declaration = local.DeclaringSyntaxReferences[0].GetSyntax(ct);
        if (declaration.SyntaxTree != model.SyntaxTree)
            return false;

        switch (declaration)
        {
            case VariableDeclaratorSyntax declarator:
                if (declarator.Initializer is { } initializer && !IsProvenValue(initializer.Value, model, depth, ct))
                    return false;
                break;

            // `is T x`, `is { } x`, `case T x`: the pattern itself rejects null.
            case SingleVariableDesignationSyntax { Parent: DeclarationPatternSyntax or RecursivePatternSyntax }:
                break;

            case CatchDeclarationSyntax:
                break;

            // `out var x`, deconstruction, `is var x`, foreach variables, query variables...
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

    /// <summary>A read is fine; every write must store a proven non-null value.</summary>
    private static bool IsTrustedUse(IdentifierNameSyntax identifier, SemanticModel model, int depth, CancellationToken ct)
    {
        var node = SkipParentheses(identifier);
        switch (node.Parent)
        {
            case AssignmentExpressionSyntax assignment when assignment.Left == node:
                return IsNonNullAssignment(assignment, model, depth, ct);

            case ArgumentSyntax argument when !argument.RefKindKeyword.IsKind(SyntaxKind.None):
                // `ref x` / `out x` let the callee store anything; `in x` cannot write.
                return argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword) && !IsDeconstructionTarget(argument);

            default:
                return !IsWrite(identifier);
        }
    }

    /// <summary>After <paramref name="assignment"/>, its target holds a proven non-null value.</summary>
    private static bool IsNonNullAssignment(AssignmentExpressionSyntax assignment, SemanticModel model, int depth, CancellationToken ct) =>
        assignment.Kind() switch
        {
            SyntaxKind.SimpleAssignmentExpression => assignment.Right is not RefExpressionSyntax && IsProvenValue(assignment.Right, model, depth, ct),
            SyntaxKind.CoalesceAssignmentExpression => IsProvenValue(assignment.Right, model, depth, ct),
            SyntaxKind.AddAssignmentExpression => model.GetOperation(assignment, ct) is ICompoundAssignmentOperation
            {
                OperatorMethod: null,
                Type.SpecialType: SpecialType.System_String,
                Value: var operand,
            } && operand.Type?.TypeKind != TypeKind.Dynamic,
            _ => false,
        };

    /// <summary>Assignment, `ref`/`out` argument, deconstruction target, `ref x`, increment or decrement.</summary>
    private static bool IsWrite(IdentifierNameSyntax identifier)
    {
        var node = SkipParentheses(identifier);
        switch (node.Parent)
        {
            case AssignmentExpressionSyntax assignment:
                return assignment.Left == node;
            case ArgumentSyntax argument:
                return (!argument.RefKindKeyword.IsKind(SyntaxKind.None) && !argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword))
                    || IsDeconstructionTarget(argument);
            case RefExpressionSyntax:
                return true;
            case PrefixUnaryExpressionSyntax prefix:
                return prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression);
            case PostfixUnaryExpressionSyntax postfix:
                return postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression);
            default:
                return false;
        }
    }

    /// <summary>`(x, y) = ...`: the local is an element of a tuple on the left of an assignment.</summary>
    private static bool IsDeconstructionTarget(ArgumentSyntax argument)
    {
        SyntaxNode node = argument;
        while (node.Parent is TupleExpressionSyntax tuple)
        {
            node = SkipParentheses(tuple);
            if (node.Parent is AssignmentExpressionSyntax assignment && assignment.Left == node)
                return true;
            if (node.Parent is not ArgumentSyntax outer)
                return false;
            node = outer;
        }

        return false;
    }

    /// <summary>A value stored into a local: inherently non-null, or itself proven non-null.</summary>
    private static bool IsProvenValue(ExpressionSyntax value, SemanticModel model, int depth, CancellationToken ct)
    {
        if (HasUntrustedConversion(value, model, ct))
            return false;
        value = Unwrap(value);
        if (value.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            return false;
        if (IsInherentlyNonNull(value, model, ct))
            return true;

        var info = model.GetTypeInfo(value, ct);
        if (info.Type is { IsValueType: true })
            return false;

        var nullability = info.Nullability;
        if (nullability.Annotation == NullableAnnotation.None || nullability.FlowState != NullableFlowState.NotNull)
            return false;

        return IsFlowProven(value, model, depth, ct);
    }

    private static bool HasUntrustedConversion(ExpressionSyntax value, SemanticModel model, CancellationToken ct)
    {
        var conversion = model.GetConversion(value, ct);
        if (conversion.IsUserDefined || conversion.IsDynamic)
            return true;

        return Unwrap(value) is CastExpressionSyntax cast
            && model.GetOperation(cast, ct) is IConversionOperation operation
            && (operation.OperatorMethod is not null || operation.Operand.Type?.TypeKind == TypeKind.Dynamic);
    }

    /// <summary>
    /// A C# null guard dominates <paramref name="use"/> within its own function, and nothing between the guard and the
    /// use can have changed the guarded value.
    /// </summary>
    private static bool IsGuarded(ExpressionSyntax use, SemanticModel model, int depth, CancellationToken ct)
    {
        if (depth <= 0)
            return false;

        var target = PathOf(use, null, model, ct);
        if (target is null || target.Count == 0)
            return false;

        var guards = new List<(int End, SyntaxNode? SurvivingBranch)>();
        SyntaxNode child = use;
        var node = use.Parent;
        for (; node is not null && !IsFunctionBoundary(node); child = node, node = node.Parent)
            CollectGuards(node, child, target, model, depth, ct, guards);

        // A `goto` can reach a label without passing the guard.
        if (node is null || guards.Count == 0 || node.DescendantNodes().OfType<LabeledStatementSyntax>().Any())
            return false;

        var function = node;
        var variable = target.Count == 1 && target[0] is ILocalSymbol or IParameterSymbol && IsDeclaredWithin(target[0], function)
            ? target[0]
            : null;
        if (variable is not null && IsAliasedOrWrittenInNestedFunction(variable, function, model, ct))
            return false;

        return guards.Any(guard =>
            (guard.SurvivingBranch is null || !HasInvalidation(guard.SurvivingBranch, guard.SurvivingBranch.Span, variable, model, ct))
            && !IsInvalidated(guard.End, use, function, variable, model, ct));
    }

    private static bool IsFunctionBoundary(SyntaxNode node) =>
        node is AnonymousFunctionExpressionSyntax
            or LocalFunctionStatementSyntax
            or MemberDeclarationSyntax
            or AccessorDeclarationSyntax
            or QueryExpressionSyntax
            or CompilationUnitSyntax;

    /// <summary>Adds the end of every guard that <paramref name="node"/> places before <paramref name="child"/>.</summary>
    private static void CollectGuards(SyntaxNode node, SyntaxNode child, List<ISymbol> target, SemanticModel model, int depth, CancellationToken ct, List<(int End, SyntaxNode? SurvivingBranch)> guards)
    {
        switch (node)
        {
            case IfStatementSyntax ifStatement when child == ifStatement.Statement || child == ifStatement.Else:
                if (Implies(ifStatement.Condition, child == ifStatement.Statement, target, model, ct))
                    guards.Add((ifStatement.Condition.Span.End, null));
                break;

            case WhileStatementSyntax whileStatement when child == whileStatement.Statement:
                if (Implies(whileStatement.Condition, true, target, model, ct))
                    guards.Add((whileStatement.Condition.Span.End, null));
                break;

            case ConditionalExpressionSyntax conditional when child == conditional.WhenTrue || child == conditional.WhenFalse:
                if (Implies(conditional.Condition, child == conditional.WhenTrue, target, model, ct))
                    guards.Add((conditional.Condition.Span.End, null));
                break;

            case BinaryExpressionSyntax logical when child == logical.Right
                && (logical.IsKind(SyntaxKind.LogicalAndExpression) || logical.IsKind(SyntaxKind.LogicalOrExpression)):
                if (Implies(logical.Left, logical.IsKind(SyntaxKind.LogicalAndExpression), target, model, ct))
                    guards.Add((logical.Left.Span.End, null));
                break;

            case BlockSyntax block:
                CollectStatementGuards(block.Statements, child, target, model, depth, ct, guards);
                break;

            case SwitchSectionSyntax section:
                CollectStatementGuards(section.Statements, child, target, model, depth, ct, guards);
                break;
        }
    }

    private static void CollectStatementGuards(SyntaxList<StatementSyntax> statements, SyntaxNode child, List<ISymbol> target, SemanticModel model, int depth, CancellationToken ct, List<(int End, SyntaxNode? SurvivingBranch)> guards)
    {
        if (child is not StatementSyntax statement)
            return;

        for (var i = statements.IndexOf(statement) - 1; i >= 0; i--)
        {
            if (TryGetStatementGuard(statements[i], target, model, depth, ct, out var end, out var survivingBranch))
                guards.Add((end, survivingBranch));
        }
    }

    /// <summary>
    /// After <paramref name="statement"/> completes normally, <paramref name="target"/> is non-null:
    /// `if (x == null) return;`, `_ = x ?? throw ...;`, `x = new T();`, `x ??= new T();`.
    /// When an early-exit <c>if</c> has a surviving branch, <paramref name="survivingBranch"/> is returned so the
    /// caller can check that branch for invalidating writes or side effects.
    /// </summary>
    private static bool TryGetStatementGuard(StatementSyntax statement, List<ISymbol> target, SemanticModel model, int depth, CancellationToken ct, out int end, out SyntaxNode? survivingBranch)
    {
        end = statement.Span.End;
        survivingBranch = null;
        switch (statement)
        {
            case IfStatementSyntax ifStatement:
                if (Implies(ifStatement.Condition, false, target, model, ct) && !EndPointIsReachable(ifStatement.Statement, model))
                {
                    survivingBranch = ifStatement.Else?.Statement;
                    return true;
                }

                if (ifStatement.Else is { } elseClause
                    && Implies(ifStatement.Condition, true, target, model, ct)
                    && !EndPointIsReachable(elseClause.Statement, model))
                {
                    survivingBranch = ifStatement.Statement;
                    return true;
                }

                return false;

            case ExpressionStatementSyntax { Expression: var expression }:
                if (IsThrowCoalesce(expression, target, model, ct, out var coalesceEnd))
                {
                    end = coalesceEnd;
                    return true;
                }

                return Unwrap(expression) is AssignmentExpressionSyntax assignment
                    && target[target.Count - 1] is not IPropertySymbol
                    && SamePath(PathOf(assignment.Left, null, model, ct), target)
                    && IsNonNullAssignment(assignment, model, depth, ct);

            case LocalDeclarationStatementSyntax local:
                foreach (var declarator in local.Declaration.Variables)
                {
                    if (declarator.Initializer is { } initializer && IsThrowCoalesce(initializer.Value, target, model, ct, out end))
                        return true;
                }

                return false;

            default:
                return false;
        }
    }

    private static bool EndPointIsReachable(StatementSyntax statement, SemanticModel model)
    {
        var flow = model.AnalyzeControlFlow(statement);
        return flow is null || !flow.Succeeded || flow.EndPointIsReachable;
    }

    /// <summary>`x ?? throw ...`, alone or as the value of an assignment.</summary>
    private static bool IsThrowCoalesce(ExpressionSyntax expression, List<ISymbol> target, SemanticModel model, CancellationToken ct, out int end)
    {
        end = expression.Span.End;
        expression = Unwrap(expression);
        var assignment = expression as AssignmentExpressionSyntax;
        var value = assignment is null ? expression : assignment.Right;
        if (Unwrap(value) is not BinaryExpressionSyntax { Right: ThrowExpressionSyntax } coalesce
            || !coalesce.IsKind(SyntaxKind.CoalesceExpression)
            || HasUntrustedConversion(value, model, ct)
            || !ImpliedByNonNull(coalesce.Left, null, target, model, ct))
            return false;

        // A setter or deconstruction can execute arbitrary code after the RHS guard.
        if (assignment is not null && (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
            || (model.GetSymbolInfo(assignment.Left, ct).Symbol is not (ILocalSymbol or IParameterSymbol or IFieldSymbol or IDiscardSymbol)
                && model.GetOperation(assignment.Left, ct) is not IDiscardOperation)))
            return false;

        // Later declarators still execute after the check.
        end = coalesce.Span.End;
        return true;
    }

    /// <summary>When <paramref name="condition"/> evaluates to <paramref name="whenTrue"/>, <paramref name="target"/> is non-null.</summary>
    private static bool Implies(ExpressionSyntax condition, bool whenTrue, List<ISymbol> target, SemanticModel model, CancellationToken ct)
    {
        condition = Unwrap(condition);
        switch (condition.Kind())
        {
            case SyntaxKind.LogicalNotExpression:
                return Implies(((PrefixUnaryExpressionSyntax)condition).Operand, !whenTrue, target, model, ct);

            case SyntaxKind.LogicalAndExpression:
            case SyntaxKind.LogicalOrExpression:
            {
                var binary = (BinaryExpressionSyntax)condition;
                var left = Implies(binary.Left, whenTrue, target, model, ct);
                var right = Implies(binary.Right, whenTrue, target, model, ct);

                // `a && b` is true only when both are; `a || b` is false only when both are.
                // A proof in the left operand must survive the right operand whenever it is evaluated.
                // A proof in the right operand is already after those effects.
                if (condition.IsKind(SyntaxKind.LogicalAndExpression) != whenTrue)
                    return left && right;
                if (right || !left)
                    return right;

                var function = binary.Ancestors().FirstOrDefault(IsFunctionBoundary);
                var variable = target.Count == 1 && target[0] is ILocalSymbol or IParameterSymbol
                    && function is not null && IsDeclaredWithin(target[0], function) ? target[0] : null;
                return !HasInvalidation(binary.Right, binary.Right.Span, variable, model, ct);
            }

            case SyntaxKind.EqualsExpression:
            case SyntaxKind.NotEqualsExpression:
                return EqualityImplies((BinaryExpressionSyntax)condition, whenTrue, target, model, ct);

            case SyntaxKind.IsExpression:
                return whenTrue && ImpliedByNonNull(((BinaryExpressionSyntax)condition).Left, null, target, model, ct);

            case SyntaxKind.IsPatternExpression:
                if (model.GetOperation(condition, ct) is not IIsPatternOperation { Pattern: var pattern })
                    return false;
                var subject = ((IsPatternExpressionSyntax)condition).Expression;
                return whenTrue
                    ? (RejectsNull(pattern) && ImpliedByNonNull(subject, null, target, model, ct))
                        || PatternImplies(pattern, PathOf(subject, null, model, ct), target)
                    : AcceptsNull(pattern) && ImpliedByNonNull(subject, null, target, model, ct);

            default:
                return false;
        }
    }

    /// <summary>`x == null`, `x != null`, `x?.P == constant`: built-in or string equality only.</summary>
    private static bool EqualityImplies(BinaryExpressionSyntax equality, bool whenTrue, List<ISymbol> target, SemanticModel model, CancellationToken ct)
    {
        if (model.GetOperation(equality, ct) is not IBinaryOperation operation
            || operation.OperatorMethod is { ContainingType.SpecialType: not SpecialType.System_String })
            return false;

        var holds = equality.IsKind(SyntaxKind.EqualsExpression) == whenTrue;
        return SideImplies(equality.Left, equality.Right) || SideImplies(equality.Right, equality.Left);

        bool SideImplies(ExpressionSyntax checkedSide, ExpressionSyntax other)
        {
            var constant = model.GetConstantValue(Unwrap(other), ct);
            if (!constant.HasValue)
                return false;

            // Equal to null: non-null when the equality fails. Equal to a non-null constant: non-null when it holds.
            return (constant.Value is null ? !holds : holds) && ImpliedByNonNull(checkedSide, null, target, model, ct);
        }
    }

    private static bool RejectsNull(IPatternOperation pattern) => pattern switch
    {
        IConstantPatternOperation constant => constant.Value.ConstantValue is { HasValue: true, Value: not null },
        IDeclarationPatternOperation declaration => !declaration.MatchesNull,
        ITypePatternOperation or IRecursivePatternOperation or IRelationalPatternOperation => true,
        INegatedPatternOperation negated => AcceptsNull(negated.Pattern),
        IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.And } and => RejectsNull(and.LeftPattern) || RejectsNull(and.RightPattern),
        IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.Or } or => RejectsNull(or.LeftPattern) && RejectsNull(or.RightPattern),
        _ => false,
    };

    private static bool AcceptsNull(IPatternOperation pattern) => pattern switch
    {
        IConstantPatternOperation constant => constant.Value.ConstantValue is { HasValue: true, Value: null },
        IDeclarationPatternOperation declaration => declaration.MatchesNull,
        IDiscardPatternOperation => true,
        INegatedPatternOperation negated => RejectsNull(negated.Pattern),
        IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.And } and => AcceptsNull(and.LeftPattern) && AcceptsNull(and.RightPattern),
        IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.Or } or => AcceptsNull(or.LeftPattern) || AcceptsNull(or.RightPattern),
        _ => false,
    };

    /// <summary>`x is { P: not null }` proves `x.P` when the pattern matches.</summary>
    private static bool PatternImplies(IPatternOperation pattern, List<ISymbol>? subject, List<ISymbol> target)
    {
        if (subject is null)
            return false;

        switch (pattern)
        {
            case IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.And } and:
                return PatternImplies(and.LeftPattern, subject, target) || PatternImplies(and.RightPattern, subject, target);

            case IRecursivePatternOperation recursive:
                foreach (var subpattern in recursive.PropertySubpatterns)
                {
                    // `{ A.B: ... }` nests member references; only direct members of the subject are followed.
                    if (subpattern.Member is not IMemberReferenceOperation { Instance: IInstanceReferenceOperation or null, Member: var member })
                        continue;

                    var path = new List<ISymbol>(subject) { member };
                    if ((SamePath(path, target) && RejectsNull(subpattern.Pattern)) || PatternImplies(subpattern.Pattern, path, target))
                        return true;
                }

                return false;

            default:
                return false;
        }
    }

    /// <summary>
    /// If <paramref name="expression"/> evaluates to non-null, so does <paramref name="target"/>: it is the target, or a
    /// `?.` chain that passed through it (`x?.P?.Q` non-null proves `x` and `x.P`).
    /// </summary>
    private static bool ImpliedByNonNull(ExpressionSyntax expression, List<ISymbol>? binding, List<ISymbol> target, SemanticModel model, CancellationToken ct)
    {
        expression = Unwrap(expression);
        if (SamePath(PathOf(expression, binding, model, ct), target))
            return true;

        return expression is ConditionalAccessExpressionSyntax conditional
            && (ImpliedByNonNull(conditional.Expression, binding, target, model, ct)
                || ImpliedByNonNull(conditional.WhenNotNull, PathOf(conditional.Expression, binding, model, ct), target, model, ct));
    }

    /// <summary>
    /// The chain of variables and members an expression reads (`this.a.B` and `a.B` are both [a, B]), or null for
    /// anything else (calls, indexers, `x!`). <paramref name="binding"/> is the receiver of an enclosing `?.`.
    /// </summary>
    private static List<ISymbol>? PathOf(ExpressionSyntax expression, List<ISymbol>? binding, SemanticModel model, CancellationToken ct)
    {
        expression = Unwrap(expression);
        switch (expression)
        {
            case ThisExpressionSyntax:
                return new List<ISymbol>();

            case IdentifierNameSyntax identifier:
                return model.GetSymbolInfo(identifier, ct).Symbol is { } symbol && IsPathSymbol(symbol) ? new List<ISymbol> { symbol } : null;

            case MemberAccessExpressionSyntax access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                return Append(PathOf(access.Expression, binding, model, ct), access.Name);

            case MemberBindingExpressionSyntax memberBinding:
                return Append(binding, memberBinding.Name);

            default:
                return null;
        }

        List<ISymbol>? Append(List<ISymbol>? prefix, SimpleNameSyntax name) =>
            prefix is not null && model.GetSymbolInfo(name, ct).Symbol is { } member && IsPathSymbol(member)
                ? new List<ISymbol>(prefix) { member }
                : null;
    }

    private static bool IsPathSymbol(ISymbol symbol) =>
        symbol is ILocalSymbol or IParameterSymbol or IFieldSymbol or IPropertySymbol { IsIndexer: false } or INamespaceOrTypeSymbol;

    private static bool SamePath(List<ISymbol>? a, List<ISymbol> b) =>
        a is not null && a.Count == b.Count && a.Zip(b, (x, y) => SymbolEqualityComparer.Default.Equals(x, y)).All(same => same);

    private static bool IsDeclaredWithin(ISymbol symbol, SyntaxNode function) =>
        symbol.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == function.SyntaxTree && function.Span.Contains(reference.Span));

    /// <summary>
    /// A lambda or local function can write <paramref name="variable"/> out of order, and a <c>ref</c> alias
    /// (<c>ref var alias = ref x</c> or a <c>ref</c> argument) lets later code mutate it through another name.
    /// </summary>
    private static bool IsAliasedOrWrittenInNestedFunction(ISymbol variable, SyntaxNode function, SemanticModel model, CancellationToken ct)
    {
        foreach (var identifier in function.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (identifier.Identifier.ValueText != variable.Name)
                continue;

            var node = SkipParentheses(identifier);
            var isRefAlias = node.Parent is RefExpressionSyntax
                || (node.Parent is ArgumentSyntax argument && argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword));
            var isNestedWrite = !isRefAlias && IsWrite(identifier) && IsInsideNestedFunction(identifier, function);
            if ((isRefAlias || isNestedWrite)
                && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, ct).Symbol, variable))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideNestedFunction(SyntaxNode node, SyntaxNode enclosingFunction)
    {
        for (var current = node.Parent; current is not null && current != enclosingFunction; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Something between the guard (ending at <paramref name="guardEnd"/>) and <paramref name="use"/> may have changed
    /// the value: a write to <paramref name="variable"/>, or, for anything else, any side effect. A loop that starts
    /// after the guard repeats its whole body before the use.
    /// </summary>
    private static bool IsInvalidated(int guardEnd, ExpressionSyntax use, SyntaxNode function, ISymbol? variable, SemanticModel model, CancellationToken ct)
    {
        var end = use.SpanStart;
        for (var node = use.Parent; node is not null && node != function; node = node.Parent)
        {
            // A constructor runs before members of its initializer, even though its
            // full syntax span includes the use and won't fit inside the scan below.
            if (variable is null && node is InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax }
                && node.SpanStart >= guardEnd)
                return true;

            if (node is CommonForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                && node.SpanStart >= guardEnd && node.Span.End > end)
            {
                end = node.Span.End;
            }
        }

        return end > guardEnd && HasInvalidation(function, TextSpan.FromBounds(guardEnd, end), variable, model, ct);
    }

    private static bool HasInvalidation(SyntaxNode root, TextSpan region, ISymbol? variable, SemanticModel model, CancellationToken ct)
    {
        foreach (var node in root.DescendantNodesAndSelf(region, n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
        {
            if (!region.Contains(node.Span))
                continue;

            var invalidates = variable is null
                ? IsSideEffect(node, model, ct)
                : node is IdentifierNameSyntax identifier
                    && identifier.Identifier.ValueText == variable.Name
                    && IsWrite(identifier)
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, ct).Symbol, variable);
            if (invalidates)
                return true;
        }

        return false;
    }

    private static bool IsSideEffect(SyntaxNode node, SemanticModel model, CancellationToken ct)
    {
        switch (node.Kind())
        {
            case SyntaxKind.InvocationExpression:
            case SyntaxKind.ObjectCreationExpression:
            case SyntaxKind.ImplicitObjectCreationExpression:
            case SyntaxKind.AwaitExpression:
            case SyntaxKind.PreIncrementExpression:
            case SyntaxKind.PreDecrementExpression:
            case SyntaxKind.PostIncrementExpression:
            case SyntaxKind.PostDecrementExpression:
            case SyntaxKind.YieldReturnStatement:
            case SyntaxKind.ForEachStatement:
            case SyntaxKind.ForEachVariableStatement:
            case SyntaxKind.QueryExpression:
                return true;
            case SyntaxKind.IdentifierName:
            case SyntaxKind.SimpleMemberAccessExpression:
            case SyntaxKind.MemberBindingExpression:
            case SyntaxKind.ElementAccessExpression:
            case SyntaxKind.ElementBindingExpression:
                return model.GetSymbolInfo(node, ct).Symbol is IPropertySymbol
                    || (node is ExpressionSyntax value && HasUntrustedConversion(value, model, ct));
            default:
                return node is AssignmentExpressionSyntax
                    || (node is ExpressionSyntax expression && HasUntrustedConversion(expression, model, ct));
        }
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

    private static SyntaxNode SkipParentheses(SyntaxNode node)
    {
        while (node.Parent is ParenthesizedExpressionSyntax)
            node = node.Parent;
        return node;
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax paren)
            expression = paren.Expression;
        return expression;
    }
}
