using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

/// <summary>
/// Deletes whole lines and tidies the blank lines left behind, so a fix never introduces
/// two blank lines in a row (SA1507), a blank line after '{' (SA1505) or a blank line before '}' (SA1508).
/// </summary>
internal static class LineRemoval
{
    /// <summary>The whole lines covering <paramref name="span"/>, when nothing but whitespace (or a doc '///' prefix) shares them.</summary>
    public static bool TryGetExclusiveLineSpan(SourceText text, TextSpan span, bool allowDocPrefix, out TextSpan lineSpan)
    {
        lineSpan = default;
        if (span.Start < 0 || span.End > text.Length)
            return false;

        var first = text.Lines.GetLineFromPosition(span.Start);
        var last = text.Lines.GetLineFromPosition(span.End);

        var before = text.ToString(TextSpan.FromBounds(first.Start, span.Start)).Trim();
        if (allowDocPrefix)
            before = before.Trim('/').Trim();
        var after = text.ToString(TextSpan.FromBounds(span.End, last.End));
        if (before.Length > 0 || after.Trim().Length > 0)
            return false;

        lineSpan = TextSpan.FromBounds(first.Start, last.EndIncludingLineBreak);
        return true;
    }

    /// <summary>
    /// Removes <paramref name="lineSpans"/> (each a run of whole lines) plus the blank lines that would be left dangling,
    /// and rewrites the lines in <paramref name="replacements"/> (line number to new content).
    /// Only blank lines that are pure trivia are ever removed, never a line inside a string literal.
    /// </summary>
    public static Document Apply(
        Document document,
        SourceText text,
        SyntaxNode? root,
        IEnumerable<TextSpan> lineSpans,
        IReadOnlyDictionary<int, string>? replacements = null)
    {
        replacements ??= new Dictionary<int, string>();
        var removed = new SortedSet<int>();
        foreach (var span in lineSpans)
        {
            if (span.IsEmpty)
                continue;

            var first = text.Lines.GetLineFromPosition(span.Start).LineNumber;
            var last = text.Lines.GetLineFromPosition(Math.Max(span.Start, span.End - 1)).LineNumber;
            for (var i = first; i <= last; i++)
                removed.Add(i);
        }

        if (removed.Count == 0 && replacements.Count == 0)
            return document;

        // A comment directly followed by a blank line (SA1512) reads as detached from what it labels.
        foreach (var line in replacements.Keys)
        {
            removed.Remove(line);
            if (line + 1 < text.Lines.Count && !removed.Contains(line + 1) && IsBlank(text, root, line + 1))
                removed.Add(line + 1);
        }

        CollapseBlankLines(text, root, removed);

        var changes = Runs(removed)
            .Select(run => new TextChange(
                TextSpan.FromBounds(text.Lines[run.First].Start, text.Lines[run.Last].EndIncludingLineBreak), ""))
            .Concat(replacements.Select(r => new TextChange(text.Lines[r.Key].Span, r.Value)))
            .OrderBy(c => c.Span.Start);
        return document.WithText(text.WithChanges(changes));
    }

    private static void CollapseBlankLines(SourceText text, SyntaxNode? root, SortedSet<int> removed)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (first, last) in Runs(removed).ToList())
            {
                var prev = first - 1;
                var next = last + 1;
                var prevBlank = prev >= 0 && IsBlank(text, root, prev);
                var nextBlank = next < text.Lines.Count && IsBlank(text, root, next);

                int? extra = null;
                if (nextBlank && (prev < 0 || prevBlank || TrimmedLine(text, prev).EndsWith("{", StringComparison.Ordinal)))
                    extra = next;
                else if (prevBlank && (next >= text.Lines.Count || TrimmedLine(text, next).StartsWith("}", StringComparison.Ordinal)))
                    extra = prev;

                if (extra is { } line && removed.Add(line))
                    changed = true;
            }
        }
    }

    private static bool IsBlank(SourceText text, SyntaxNode? root, int lineNumber)
    {
        var line = text.Lines[lineNumber];
        if (text.ToString(line.Span).Trim().Length > 0)
            return false;

        // A blank line inside a verbatim or raw string literal is content, not layout.
        if (root is null)
            return false;

        var token = root.FindToken(line.Start);
        return !token.Span.IntersectsWith(line.Span) && !(token.Span.Start < line.Start && token.Span.End > line.End);
    }

    private static string TrimmedLine(SourceText text, int lineNumber) => text.ToString(text.Lines[lineNumber].Span).Trim();

    private static IEnumerable<(int First, int Last)> Runs(SortedSet<int> lines)
    {
        int? start = null, end = null;
        foreach (var line in lines)
        {
            if (start is null)
            {
                start = end = line;
            }
            else if (line == end + 1)
            {
                end = line;
            }
            else
            {
                yield return (start.Value, end!.Value);
                start = end = line;
            }
        }

        if (start is not null)
            yield return (start.Value, end!.Value);
    }
}
