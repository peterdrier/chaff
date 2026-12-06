using System;
using System.Collections.Generic;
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
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

/// <summary>
/// Removes restating comments, divider banners (SLOP0006), Arrange/Act/Assert labels (SLOP0012) and #region pairs (SLOP0013).
/// A named region keeps its name as a `//` comment so no information is lost, and the blank lines left behind are
/// collapsed (see <see cref="LineRemoval"/>).
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RestatingCommentCodeFix)), Shared]
public sealed class RestatingCommentCodeFix : CodeFixProvider
{
    private const string Title = "Remove redundant comment or directive";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(
        RestatingCommentAnalyzer.DiagnosticId,
        RestatingCommentAnalyzer.AaaDiagnosticId,
        RestatingCommentAnalyzer.RegionDiagnosticId);

    public override FixAllProvider GetFixAllProvider() => RestatingCommentFixAllProvider.Instance;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var text = await context.Document.GetTextAsync(context.CancellationToken).ConfigureAwait(false);
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);

        foreach (var diagnostic in context.Diagnostics)
        {
            var edits = new Edits();
            if (!AddEdits(root, text, diagnostic, edits))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    _ => Task.FromResult(LineRemoval.Apply(context.Document, text, root, edits.Removals, edits.Replacements)),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    private sealed class Edits
    {
        public List<TextSpan> Removals { get; } = new();

        public Dictionary<int, string> Replacements { get; } = new();
    }

    private static bool AddEdits(SyntaxNode? root, SourceText text, Diagnostic diagnostic, Edits edits)
    {
        var span = diagnostic.Location.SourceSpan;

        if (root?.FindToken(span.Start, findInsideTrivia: true).Parent is DirectiveTriviaSyntax directive
            && (directive.IsKind(SyntaxKind.RegionDirectiveTrivia) || directive.IsKind(SyntaxKind.EndRegionDirectiveTrivia)))
        {
            // Both directives go together, or the fix would leave CS1028/CS1027 behind.
            var pair = directive.GetRelatedDirectives();
            var region = pair.FirstOrDefault(d => d.IsKind(SyntaxKind.RegionDirectiveTrivia));
            var endRegion = pair.FirstOrDefault(d => d.IsKind(SyntaxKind.EndRegionDirectiveTrivia));
            if (region is null || endRegion is null
                || !LineRemoval.TryGetExclusiveLineSpan(text, region.Span, allowDocPrefix: false, out var regionLine)
                || !LineRemoval.TryGetExclusiveLineSpan(text, endRegion.Span, allowDocPrefix: false, out var endRegionLine))
                return false;

            var name = Message(region);
            var endName = Message(endRegion);
            AddLine(text, regionLine, name, edits);
            AddLine(text, endRegionLine, endName.Length > 0 && !string.Equals(endName, name, StringComparison.OrdinalIgnoreCase) ? endName : "", edits);
            return true;
        }

        if (!LineRemoval.TryGetExclusiveLineSpan(text, span, allowDocPrefix: false, out var lineSpan))
            return false;

        edits.Removals.Add(lineSpan);
        return true;
    }

    private static void AddLine(SourceText text, TextSpan lineSpan, string keep, Edits edits)
    {
        if (keep.Length == 0)
        {
            edits.Removals.Add(lineSpan);
            return;
        }

        var line = text.Lines.GetLineFromPosition(lineSpan.Start);
        var content = text.ToString(line.Span);
        var indent = content.Substring(0, content.Length - content.TrimStart().Length);
        edits.Replacements[line.LineNumber] = indent + "// " + keep;
    }

    private static string Message(DirectiveTriviaSyntax directive) =>
        string.Concat(directive.EndOfDirectiveToken.LeadingTrivia
            .Where(t => t.IsKind(SyntaxKind.PreprocessingMessageTrivia))
            .Select(t => t.ToString())).Trim();

    private sealed class RestatingCommentFixAllProvider : FixAllProvider
    {
        public static readonly RestatingCommentFixAllProvider Instance = new();

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext) =>
            Task.FromResult<CodeAction?>(CodeAction.Create(
                Title,
                ct => FixAllAsync(fixAllContext, ct),
                equivalenceKey: Title));

        private static async Task<Solution> FixAllAsync(FixAllContext fixAllContext, CancellationToken ct)
        {
            var solution = fixAllContext.Solution;
            var projects = fixAllContext.Scope switch
            {
                FixAllScope.Document => new[] { fixAllContext.Project },
                FixAllScope.Project => new[] { fixAllContext.Project },
                FixAllScope.Solution => fixAllContext.Solution.Projects.ToArray(),
                _ => Array.Empty<Project>(),
            };

            foreach (var project in projects)
            {
                var diagnostics = fixAllContext.Scope == FixAllScope.Document && fixAllContext.Document is not null
                    ? await fixAllContext.GetDocumentDiagnosticsAsync(fixAllContext.Document).ConfigureAwait(false)
                    : await fixAllContext.GetAllDiagnosticsAsync(project).ConfigureAwait(false);

                foreach (var group in diagnostics.Where(d => fixAllContext.DiagnosticIds.Contains(d.Id))
                    .GroupBy(d => d.Location.SourceTree))
                {
                    if (group.Key is null)
                        continue;

                    var doc = solution.GetDocument(group.Key);
                    if (doc is null)
                        continue;

                    var text = await doc.GetTextAsync(ct).ConfigureAwait(false);
                    var root = await doc.GetSyntaxRootAsync(ct).ConfigureAwait(false);
                    var edits = new Edits();
                    foreach (var diag in group)
                        AddEdits(root, text, diag, edits);

                    if (edits.Removals.Count > 0 || edits.Replacements.Count > 0)
                        solution = LineRemoval.Apply(doc, text, root, edits.Removals, edits.Replacements).Project.Solution;
                }
            }

            return solution;
        }
    }
}
