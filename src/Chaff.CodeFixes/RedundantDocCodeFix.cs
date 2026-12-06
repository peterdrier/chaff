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
        foreach (var diagnostic in context.Diagnostics)
        {
            var spans = GetRemovableLineSpans(text, diagnostic);
            if (spans is null || spans.Count == 0)
                continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    _ => Task.FromResult(ApplyRemovals(context.Document, text, spans)),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    internal static List<TextSpan>? GetRemovableLineSpans(SourceText text, Diagnostic diagnostic)
    {
        if (diagnostic.Properties.ContainsKey(RedundantDocAnalyzer.PartialParamSetProperty))
            return null;

        if (diagnostic.Properties.TryGetValue(RedundantDocAnalyzer.SiblingGroupSpansProperty, out var group)
            && !string.IsNullOrEmpty(group))
        {
            var result = new List<TextSpan>();
            foreach (var part in group!.Split(';'))
            {
                var colon = part.IndexOf(':');
                if (colon <= 0
                    || !int.TryParse(part.Substring(0, colon), out var start)
                    || !int.TryParse(part.Substring(colon + 1), out var length))
                    return null;

                var memberSpan = new TextSpan(start, length);
                if (!TryGetExclusiveLineSpan(text, memberSpan, out var lineSpan))
                    return null;

                result.Add(lineSpan);
            }

            return result;
        }

        if (!TryGetExclusiveLineSpan(text, diagnostic.Location.SourceSpan, out var singleLineSpan))
            return null;

        return new List<TextSpan> { singleLineSpan };
    }

    internal static Document ApplyRemovals(Document document, SourceText text, IEnumerable<TextSpan> spans)
    {
        var merged = MergeSpans(spans);
        if (merged.Count == 0)
            return document;

        var changes = merged.Select(s => new TextChange(s, ""));
        return document.WithText(text.WithChanges(changes));
    }

    private static bool TryGetExclusiveLineSpan(SourceText text, TextSpan span, out TextSpan lineSpan)
    {
        lineSpan = default;
        if (span.Start < 0 || span.End > text.Length)
            return false;

        var first = text.Lines.GetLineFromPosition(span.Start);
        var last = text.Lines.GetLineFromPosition(span.End);

        // The fix deletes whole lines, so the element must have its lines to itself.
        var before = text.ToString(TextSpan.FromBounds(first.Start, span.Start));
        var after = text.ToString(TextSpan.FromBounds(span.End, last.End));
        if (before.Trim().Trim('/').Trim().Length > 0 || after.Trim().Length > 0)
            return false;

        lineSpan = TextSpan.FromBounds(first.Start, last.EndIncludingLineBreak);
        return true;
    }

    private static List<TextSpan> MergeSpans(IEnumerable<TextSpan> spans)
    {
        var ordered = spans.OrderBy(s => s.Start).ThenBy(s => s.End).ToList();
        var merged = new List<TextSpan>(ordered.Count);
        foreach (var span in ordered)
        {
            if (merged.Count == 0 || span.Start > merged[merged.Count - 1].End)
            {
                merged.Add(span);
            }
            else
            {
                var prev = merged[merged.Count - 1];
                merged[merged.Count - 1] = TextSpan.FromBounds(prev.Start, Math.Max(prev.End, span.End));
            }
        }

        return merged;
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
                    var spans = new List<TextSpan>();
                    foreach (var diag in group)
                    {
                        var diagSpans = GetRemovableLineSpans(text, diag);
                        if (diagSpans is not null)
                            spans.AddRange(diagSpans);
                    }

                    if (spans.Count > 0)
                    {
                        var updated = ApplyRemovals(doc, text, spans);
                        solution = updated.Project.Solution;
                    }
                }
            }

            return solution;
        }
    }
}
