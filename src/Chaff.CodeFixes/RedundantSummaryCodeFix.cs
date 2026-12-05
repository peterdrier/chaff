using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RedundantSummaryCodeFix)), Shared]
public sealed class RedundantSummaryCodeFix : CodeFixProvider
{
    private const string Title = "Remove redundant summary";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(RedundantSummaryAnalyzer.DiagnosticId);

    // `dotnet format` only applies fixes that support fix-all.
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            var span = diagnostic.Location.SourceSpan;
            context.RegisterCodeFix(
                CodeAction.Create(Title, ct => RemoveLinesAsync(context.Document, span, ct), equivalenceKey: Title),
                diagnostic);
        }

        return Task.CompletedTask;
    }

    private static async Task<Document> RemoveLinesAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var start = text.Lines.GetLineFromPosition(span.Start).Start;
        var end = text.Lines.GetLineFromPosition(span.End).EndIncludingLineBreak;
        return document.WithText(text.Replace(TextSpan.FromBounds(start, end), ""));
    }
}
