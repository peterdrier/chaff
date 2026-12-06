using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chaff;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(TrivialAsyncPassthroughCodeFix)), Shared]
public sealed class TrivialAsyncPassthroughCodeFix : CodeFixProvider
{
    private const string Title = "Remove trivial async/await";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(TrivialAsyncPassthroughAnalyzer.DiagnosticId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindToken(diagnostic.Location.SourceSpan.Start).Parent;
            if (node is not MethodDeclarationSyntax method)
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    ct => RemoveAsyncAwaitAsync(context.Document, method, ct),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    private static async Task<Document> RemoveAsyncAwaitAsync(
        Document document,
        MethodDeclarationSyntax method,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        var asyncIndex = -1;
        for (var i = 0; i < method.Modifiers.Count; i++)
        {
            if (method.Modifiers[i].IsKind(SyntaxKind.AsyncKeyword))
            {
                asyncIndex = i;
                break;
            }
        }

        if (asyncIndex < 0)
            return document;

        var asyncToken = method.Modifiers[asyncIndex];
        var newModifiers = method.Modifiers.RemoveAt(asyncIndex);

        var updated = method.WithModifiers(newModifiers);
        if (asyncIndex == 0)
        {
            if (newModifiers.Count > 0)
            {
                var first = newModifiers[0];
                updated = updated.WithModifiers(newModifiers.Replace(first, first.WithLeadingTrivia(asyncToken.LeadingTrivia)));
            }
            else
            {
                updated = updated.WithReturnType(updated.ReturnType.WithLeadingTrivia(asyncToken.LeadingTrivia));
            }
        }

        if (updated.ExpressionBody is { Expression: AwaitExpressionSyntax exprAwait } arrow)
        {
            var inner = exprAwait.Expression.WithLeadingTrivia(exprAwait.GetLeadingTrivia());
            updated = updated.WithExpressionBody(arrow.WithExpression(inner));
        }
        else if (updated.Body is { Statements.Count: 1 } body)
        {
            var single = body.Statements[0];
            if (single is ReturnStatementSyntax { Expression: AwaitExpressionSyntax returnAwait } ret)
            {
                var inner = returnAwait.Expression.WithLeadingTrivia(returnAwait.GetLeadingTrivia());
                updated = updated.WithBody(body.WithStatements(SyntaxFactory.SingletonList<StatementSyntax>(ret.WithExpression(inner))));
            }
            else if (single is ExpressionStatementSyntax { Expression: AwaitExpressionSyntax stmtAwait } exprStmt)
            {
                var inner = stmtAwait.Expression.WithoutLeadingTrivia();
                var returnStmt = SyntaxFactory.ReturnStatement(
                    SyntaxFactory.Token(SyntaxKind.ReturnKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                    inner,
                    exprStmt.SemicolonToken)
                    .WithLeadingTrivia(exprStmt.GetLeadingTrivia())
                    .WithTrailingTrivia(exprStmt.GetTrailingTrivia());
                updated = updated.WithBody(body.WithStatements(SyntaxFactory.SingletonList<StatementSyntax>(returnStmt)));
            }
        }

        return document.WithSyntaxRoot(root.ReplaceNode(method, updated));
    }
}
