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
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RedundantDocCodeFix)), Shared]
public sealed class RedundantDocCodeFix : CodeFixProvider
{
    private const string Title = "Remove redundant documentation";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(RedundantDocAnalyzer.DiagnosticId);

    // `dotnet format` only applies fixes that support fix-all.
    public override FixAllProvider GetFixAllProvider() => RedundantDocFixAllProvider.Instance;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var text = await context.Document.GetTextAsync(context.CancellationToken).ConfigureAwait(false);
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        foreach (var diagnostic in context.Diagnostics)
        {
            var spans = GetRemovableLineSpans(text, diagnostic);
            if (spans is null || spans.Count == 0)
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    _ => Task.FromResult(LineRemoval.Apply(context.Document, text, root, spans)),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    internal static List<TextSpan>? GetRemovableLineSpans(SourceText text, Diagnostic diagnostic)
    {
        if (diagnostic.Properties.ContainsKey(RedundantDocAnalyzer.NoFixProperty))
            return null;

        if (diagnostic.Properties.TryGetValue(RedundantDocAnalyzer.WholeBlockSpanProperty, out var block)
            && TryParseSpan(block, out var blockSpan))
        {
            return LineRemoval.TryGetExclusiveLineSpan(text, blockSpan, allowDocPrefix: false, out var blockLines)
                ? new List<TextSpan> { blockLines }
                : null;
        }

        if (diagnostic.Properties.TryGetValue(RedundantDocAnalyzer.SiblingGroupSpansProperty, out var group)
            && !string.IsNullOrEmpty(group))
        {
            var result = new List<TextSpan>();
            foreach (var part in group!.Split(';'))
            {
                if (!TryParseSpan(part, out var memberSpan)
                    || !LineRemoval.TryGetExclusiveLineSpan(text, memberSpan, allowDocPrefix: true, out var lineSpan))
                    return null;

                result.Add(lineSpan);
            }

            return result;
        }

        if (!LineRemoval.TryGetExclusiveLineSpan(text, diagnostic.Location.SourceSpan, allowDocPrefix: true, out var singleLineSpan))
            return null;

        return new List<TextSpan> { singleLineSpan };
    }

    private static bool TryParseSpan(string? value, out TextSpan span)
    {
        span = default;
        var colon = value?.IndexOf(':') ?? -1;
        if (colon <= 0
            || !int.TryParse(value!.Substring(0, colon), out var start)
            || !int.TryParse(value.Substring(colon + 1), out var length))
            return false;

        span = new TextSpan(start, length);
        return true;
    }

    private sealed class RedundantDocFixAllProvider : FixAllProvider
    {
        public static readonly RedundantDocFixAllProvider Instance = new();

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext)
        {
            return Task.FromResult<CodeAction?>(CodeAction.Create(
                Title,
                ct => FixAllAsync(fixAllContext, ct),
                equivalenceKey: Title));
        }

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

                foreach (var group in diagnostics.Where(d => d.Id == RedundantDocAnalyzer.DiagnosticId)
                    .GroupBy(d => d.Location.SourceTree))
                {
                    if (group.Key is null)
                        continue;

                    var doc = solution.GetDocument(group.Key);
                    if (doc is null)
                        continue;

                    var text = await doc.GetTextAsync(ct).ConfigureAwait(false);
                    var root = await doc.GetSyntaxRootAsync(ct).ConfigureAwait(false);
                    var spans = new List<TextSpan>();
                    foreach (var diag in group)
                    {
                        var diagSpans = GetRemovableLineSpans(text, diag);
                        if (diagSpans is not null)
                            spans.AddRange(diagSpans);
                    }

                    if (spans.Count > 0)
                    {
                        var updated = LineRemoval.Apply(doc, text, root, spans);
                        solution = updated.Project.Solution;
                    }
                }
            }

            return solution;
        }
    }
}
