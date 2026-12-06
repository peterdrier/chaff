using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

/// <summary>
/// Fixes only `{s ?? ""}` inside a string interpolation. The analyzer reports that shape only when the
/// interpolated string converts to <see cref="string"/> (not FormattableString or a custom handler) and
/// <c>s</c> is a string, so null and "" render identically. Every other SLOP0011 diagnostic has no fix:
/// removing a null guard can never be proven safe against a non-null annotation that is not enforced.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RedundantNullCoalescingCodeFix)), Shared]
public sealed class RedundantNullCoalescingCodeFix : CodeFixProvider
{
    private const string Title = "Remove redundant '?? \"\"' in interpolation";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(RedundantNullCoalescingAnalyzer.DiagnosticId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(RedundantNullCoalescingAnalyzer.FixKindProperty, out var fixKind)
                || fixKind != RedundantNullCoalescingAnalyzer.FixInterpolationEmpty)
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    ct => RemoveCoalesceAsync(context.Document, diagnostic.Location.SourceSpan, ct),
                    equivalenceKey: Title),
                diagnostic);
        }

        return Task.CompletedTask;
    }

    private static async Task<Document> RemoveCoalesceAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root?.FindNode(span, getInnermostNodeForTie: true) is not BinaryExpressionSyntax coalesce
            || !coalesce.IsKind(SyntaxKind.CoalesceExpression))
            return document;

        var replacement = coalesce.Left
            .WithLeadingTrivia(coalesce.GetLeadingTrivia())
            .WithTrailingTrivia(coalesce.GetTrailingTrivia());
        return document.WithSyntaxRoot(root.ReplaceNode(coalesce, replacement));
    }
}
