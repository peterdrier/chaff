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
/// Removes restating comments, divider banners (SLOP0006) and Arrange/Act/Assert labels (SLOP0012), and collapses the
/// blank lines left behind (see <see cref="LineRemoval"/>). SLOP0013 (#region) has no fix: regions are a team's
/// deliberate structure, and no rewrite of them is better for the team that chose them.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RestatingCommentCodeFix)), Shared]
public sealed class RestatingCommentCodeFix : CodeFixProvider
{
    private const string Title = "Remove redundant comment or directive";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(
        RestatingCommentAnalyzer.DiagnosticId,
        RestatingCommentAnalyzer.AaaDiagnosticId);

    public override FixAllProvider GetFixAllProvider() => RestatingCommentFixAllProvider.Instance;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var text = await context.Document.GetTextAsync(context.CancellationToken).ConfigureAwait(false);
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);

        foreach (var diagnostic in context.Diagnostics)
        {
            var removals = new List<TextSpan>();
            if (!AddRemoval(text, diagnostic, removals))
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    _ => Task.FromResult(LineRemoval.Apply(context.Document, text, root, removals)),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    private static bool AddRemoval(SourceText text, Diagnostic diagnostic, List<TextSpan> removals)
    {
        if (diagnostic.Id is not (RestatingCommentAnalyzer.DiagnosticId or RestatingCommentAnalyzer.AaaDiagnosticId)
            || !LineRemoval.TryGetExclusiveLineSpan(text, diagnostic.Location.SourceSpan, allowDocPrefix: false, out var lineSpan))
            return false;

        removals.Add(lineSpan);
        return true;
    }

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
                    var removals = new List<TextSpan>();
                    foreach (var diag in group)
                        AddRemoval(text, diag, removals);

                    if (removals.Count > 0)
                        solution = LineRemoval.Apply(doc, text, root, removals).Project.Solution;
                }
            }

            return solution;
        }
    }
}
