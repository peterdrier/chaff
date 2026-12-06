using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RewrittenInheritedDocCodeFix)), Shared]
public sealed class RewrittenInheritedDocCodeFix : CodeFixProvider
{
    private const string Title = "Replace with <inheritdoc />";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(RewrittenInheritedDocAnalyzer.DiagnosticId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.ContainsKey(RewrittenInheritedDocAnalyzer.CoveredByBaseProperty))
                continue;

            var span = diagnostic.Location.SourceSpan;
            context.RegisterCodeFix(
                CodeAction.Create(Title, ct => ReplaceAsync(context.Document, span, ct), equivalenceKey: Title),
                diagnostic);
        }

        return Task.CompletedTask;
    }

    private static async Task<Document> ReplaceAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        return document.WithText(text.Replace(span, "/// <inheritdoc />"));
    }
}
