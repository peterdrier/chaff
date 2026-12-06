using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RedundantDocCodeFix)), Shared]
public sealed class RedundantDocCodeFix : CodeFixProvider
{
    private const string Title = "Remove redundant documentation";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(RedundantDocAnalyzer.DiagnosticId);

    // `dotnet format` only applies fixes that support fix-all.
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var text = await context.Document.GetTextAsync(context.CancellationToken).ConfigureAwait(false);
        foreach (var diagnostic in context.Diagnostics)
        {
            var span = diagnostic.Location.SourceSpan;
            var first = text.Lines.GetLineFromPosition(span.Start);
            var last = text.Lines.GetLineFromPosition(span.End);

            // The fix deletes whole lines, so the element must have its lines to itself.
            var before = text.ToString(TextSpan.FromBounds(first.Start, span.Start));
            var after = text.ToString(TextSpan.FromBounds(span.End, last.End));
            if (before.Trim().Trim('/').Trim().Length > 0 || after.Trim().Length > 0)
                continue;

            var lines = TextSpan.FromBounds(first.Start, last.EndIncludingLineBreak);
            context.RegisterCodeFix(
                CodeAction.Create(Title, _ => Task.FromResult(context.Document.WithText(text.Replace(lines, ""))), equivalenceKey: Title),
                diagnostic);
        }
    }
}
