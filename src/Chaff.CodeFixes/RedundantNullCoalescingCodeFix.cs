using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chaff;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RedundantNullCoalescingCodeFix)), Shared]
public sealed class RedundantNullCoalescingCodeFix : CodeFixProvider
{
    private const string Title = "Simplify redundant null-coalescing or conditional access";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(RedundantNullCoalescingAnalyzer.DiagnosticId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(RedundantNullCoalescingAnalyzer.FixKindProperty, out var fixKind)
                || fixKind is null)
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    ct => SimplifyAsync(context.Document, diagnostic.Location.SourceSpan, fixKind, ct),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    private static async Task<Document> SimplifyAsync(
        Document document,
        Microsoft.CodeAnalysis.Text.TextSpan span,
        string fixKind,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        switch (fixKind)
        {
            case RedundantNullCoalescingAnalyzer.FixCoalesce:
                if (root.FindNode(span, getInnermostNodeForTie: true) is BinaryExpressionSyntax coalesce)
                {
                    var replacement = coalesce.Left
                        .WithLeadingTrivia(coalesce.GetLeadingTrivia())
                        .WithTrailingTrivia(coalesce.GetTrailingTrivia());
                    return document.WithSyntaxRoot(root.ReplaceNode(coalesce, replacement));
                }

                break;

            case RedundantNullCoalescingAnalyzer.FixConditionalAccess:
                if (root.FindToken(span.Start).Parent is ConditionalAccessExpressionSyntax condAccess)
                {
                    var simplified = UnwrapConditionalAccess(condAccess);
                    if (simplified is not null)
                        return document.WithSyntaxRoot(root.ReplaceNode(condAccess, simplified));
                }

                break;

            case RedundantNullCoalescingAnalyzer.FixUnwrapConditionalCoalesce:
                if (root.FindNode(span, getInnermostNodeForTie: true) is BinaryExpressionSyntax outerCoalesce)
                {
                    var inner = outerCoalesce.Left;
                    while (inner is ParenthesizedExpressionSyntax paren)
                        inner = paren.Expression;

                    if (inner is ConditionalAccessExpressionSyntax innerCond)
                    {
                        var unwrapped = UnwrapConditionalAccess(innerCond);
                        if (unwrapped is not null)
                        {
                            unwrapped = unwrapped
                                .WithLeadingTrivia(outerCoalesce.GetLeadingTrivia())
                                .WithTrailingTrivia(outerCoalesce.GetTrailingTrivia());
                            return document.WithSyntaxRoot(root.ReplaceNode(outerCoalesce, unwrapped));
                        }
                    }
                }

                break;
        }

        return document;
    }

    private static ExpressionSyntax? UnwrapConditionalAccess(ConditionalAccessExpressionSyntax condAccess)
    {
        var receiver = condAccess.Expression.WithoutTrailingTrivia();
        var whenNotNull = condAccess.WhenNotNull;

        var binding = FindLeftmostBinding(whenNotNull);
        if (binding is MemberBindingExpressionSyntax memberBinding)
        {
            var access = SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                receiver,
                memberBinding.OperatorToken,
                memberBinding.Name);

            var result = ReferenceEquals(binding, whenNotNull)
                ? (ExpressionSyntax)access
                : whenNotNull.ReplaceNode(binding, access);

            return result
                .WithLeadingTrivia(condAccess.GetLeadingTrivia())
                .WithTrailingTrivia(condAccess.GetTrailingTrivia());
        }

        if (binding is ElementBindingExpressionSyntax elementBinding)
        {
            var access = SyntaxFactory.ElementAccessExpression(receiver, elementBinding.ArgumentList);
            var result = ReferenceEquals(binding, whenNotNull)
                ? (ExpressionSyntax)access
                : whenNotNull.ReplaceNode(binding, access);

            return result
                .WithLeadingTrivia(condAccess.GetLeadingTrivia())
                .WithTrailingTrivia(condAccess.GetTrailingTrivia());
        }

        return null;
    }

    private static ExpressionSyntax? FindLeftmostBinding(ExpressionSyntax node)
    {
        var current = node;
        while (true)
        {
            switch (current)
            {
                case MemberBindingExpressionSyntax:
                case ElementBindingExpressionSyntax:
                    return current;
                case MemberAccessExpressionSyntax ma:
                    current = ma.Expression;
                    break;
                case InvocationExpressionSyntax inv:
                    current = inv.Expression;
                    break;
                case ElementAccessExpressionSyntax ea:
                    current = ea.Expression;
                    break;
                case ConditionalAccessExpressionSyntax ca:
                    current = ca.Expression;
                    break;
                case PostfixUnaryExpressionSyntax pu:
                    current = pu.Operand;
                    break;
                default:
                    return null;
            }
        }
    }
}
