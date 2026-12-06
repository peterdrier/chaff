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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DeadOptionalParameterCodeFix)), Shared]
public sealed class DeadOptionalParameterCodeFix : CodeFixProvider
{
    private const string Title = "Remove unused default parameter value";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(DeadOptionalParameterAnalyzer.DiagnosticId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.ContainsKey(DeadOptionalParameterAnalyzer.CanRemoveDefaultProperty))
                continue;

            var parameter = root.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<ParameterSyntax>();
            if (parameter?.Default is null)
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    ct => RemoveDefaultAsync(context.Document, parameter, ct),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    private static async Task<Document> RemoveDefaultAsync(
        Document document,
        ParameterSyntax parameter,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || parameter.Default is null)
            return document;

        var trailing = parameter.Default.GetTrailingTrivia();
        var updated = parameter
            .WithDefault(null)
            .WithIdentifier(parameter.Identifier.WithTrailingTrivia(trailing));

        return document.WithSyntaxRoot(root.ReplaceNode(parameter, updated));
    }
}
