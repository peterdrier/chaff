using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SectionBannerAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0016";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Titled section banner comment",
        messageFormat: "Banner '{0}' groups code by comment; delete it, or move the group into its own type. A plain comment is the same banner.",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A '//' comment whose title is fenced by a run of three or more divider characters, such as '// ── Helpers ──' or '// === Validation'. " +
            "Pure dividers are SLOP0006. Comment blocks that look like license headers, tables or diagrams are left alone. There is no fix.");

    // Box-drawing lines are decorative at any length (`// ── Helpers ──`); ASCII needs three, so `// --flag` is prose.
    private static int MinimumRun(char ch) => ch is '\u2500' or '\u2550' or '\u2501' ? 2 : 3;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxTreeAction(AnalyzeTree);
    }

    private static void AnalyzeTree(SyntaxTreeAnalysisContext context)
    {
        var root = context.Tree.GetRoot(context.CancellationToken);
        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: false))
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                continue;

            if (IsBanner(trivia, trivia.ToString(), out var title))
                context.ReportDiagnostic(Diagnostic.Create(Rule, trivia.GetLocation(), title));
        }
    }

    internal static bool IsBanner(SyntaxTrivia comment, string raw, out string title)
    {
        title = "";
        // A trailing fence can close a preceding line of prose or a wrapped title.
        return !raw.StartsWith("///", StringComparison.Ordinal) && EdgeIsDivider(raw)
            && TryGetTitle(raw.Substring(2), out title, out var fencedAtStart)
            && (fencedAtStart || !HasCommentLineAbove(comment))
            && !InExemptBlock(comment);
    }

    /// <summary>
    /// The title of a banner: text fenced by a run of the same divider character (three, or two box-drawing) on at
    /// least one side, separated from the run by whitespace (so <c>-----BEGIN KEY-----</c> and <c>---&gt; B</c> are not banners).
    /// </summary>
    internal static bool TryGetTitle(string body, out string title, out bool fencedAtStart)
    {
        title = "";
        fencedAtStart = false;
        var text = body.Trim();
        if (text.Length == 0)
            return false;

        var start = 0;
        var end = text.Length;

        var leading = RunLength(text, 0, 1);
        if (leading >= MinimumRun(text[0]) && leading < text.Length && char.IsWhiteSpace(text[leading]))
            start = leading;

        var trailing = RunLength(text, text.Length - 1, -1);
        if (trailing >= MinimumRun(text[text.Length - 1]) && trailing < text.Length && char.IsWhiteSpace(text[text.Length - trailing - 1]))
            end = text.Length - trailing;

        if (start == 0 && end == text.Length || start >= end)
            return false;

        // A one-sided `***` is emphasis (`// *** Make the string invalid`), not a banner.
        if (start == 0 && text[text.Length - 1] == '*' || end == text.Length && text[0] == '*')
            return false;

        // The other side may carry a shorter run: `// ── Actions ──────────`.
        title = TrimDividers(text.Substring(start, end - start));
        if (!HasLetterOrDigit(title)
            || title.EndsWith(":", StringComparison.Ordinal)
            || title.IndexOf("://", StringComparison.Ordinal) >= 0
            || StartsWithTaskMarker(title))
            return false;

        fencedAtStart = start > 0;
        return true;
    }

    // Cheap prefilter before any allocation: a banner starts or ends with a divider character.
    private static bool EdgeIsDivider(string raw)
    {
        var first = 2;
        while (first < raw.Length && char.IsWhiteSpace(raw[first]))
            first++;
        var last = raw.Length - 1;
        while (last >= first && char.IsWhiteSpace(raw[last]))
            last--;

        return last >= first && (IsDividerChar(raw[first]) || IsDividerChar(raw[last]));
    }

    private static string TrimDividers(string text)
    {
        var first = 0;
        var last = text.Length - 1;
        while (first <= last && (char.IsWhiteSpace(text[first]) || IsDividerChar(text[first])))
            first++;
        while (last >= first && (char.IsWhiteSpace(text[last]) || IsDividerChar(text[last])))
            last--;

        return text.Substring(first, last - first + 1);
    }

    private static int RunLength(string text, int from, int step)
    {
        if (!IsDividerChar(text[from]))
            return 0;

        var ch = text[from];
        var length = 0;
        for (var i = from; i >= 0 && i < text.Length && text[i] == ch; i += step)
            length++;

        return length;
    }

    private static bool IsDividerChar(char ch) => ch switch
    {
        '-' or '=' or '*' or '_' or '~' or '#' => true,
        '─' or '═' or '━' or '·' or '•' => true,
        _ => false,
    };

    private static bool HasLetterOrDigit(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
                return true;
        }

        return false;
    }

    private static bool StartsWithTaskMarker(string title)
    {
        foreach (var marker in TaskMarkers)
        {
            if (title.StartsWith(marker, StringComparison.OrdinalIgnoreCase)
                && (title.Length == marker.Length || !char.IsLetterOrDigit(title[marker.Length])))
                return true;
        }

        return false;
    }

    private static bool HasCommentLineAbove(SyntaxTrivia comment)
    {
        var list = comment.Token.LeadingTrivia;
        var index = list.IndexOf(comment);
        var lineBreaks = 0;
        for (var i = index - 1; i >= 0; i--)
        {
            if (list[i].IsKind(SyntaxKind.WhitespaceTrivia))
                continue;
            if (list[i].IsKind(SyntaxKind.EndOfLineTrivia) && ++lineBreaks == 1)
                continue;

            return lineBreaks == 1 && list[i].IsKind(SyntaxKind.SingleLineCommentTrivia);
        }

        return false;
    }

    // Adjacent lines can straddle two tokens when a trailing comment opens a block.
    internal static bool InExemptBlock(SyntaxTrivia comment)
    {
        var token = comment.Token;
        var leading = comment.SpanStart < token.SpanStart;
        var list = leading ? token.LeadingTrivia : token.TrailingTrivia;
        var index = list.IndexOf(comment);
        if (index < 0)
            return false;

        if (leading)
        {
            var previous = token.GetPreviousToken().TrailingTrivia;
            index += previous.Count;
            list = previous.AddRange(list);
        }
        else
        {
            list = list.AddRange(token.GetNextToken(includeZeroWidth: true).LeadingTrivia);
        }

        return IsExemptLine(comment.ToString()) || ScanBlock(list, index, -1) || ScanBlock(list, index, 1);
    }

    private static bool ScanBlock(SyntaxTriviaList list, int index, int direction)
    {
        var lineBreaks = 0;
        for (var i = index + direction; i >= 0 && i < list.Count; i += direction)
        {
            var item = list[i];
            if (item.IsKind(SyntaxKind.WhitespaceTrivia))
                continue;

            if (item.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                if (++lineBreaks > 1)
                    return false;
                continue;
            }

            if (!item.IsKind(SyntaxKind.SingleLineCommentTrivia) && !item.IsKind(SyntaxKind.MultiLineCommentTrivia))
                return false;

            if (IsExemptLine(item.ToString()))
                return true;

            lineBreaks = 0;
        }

        return false;
    }

    private static bool IsExemptLine(string comment) =>
        comment.IndexOf("copyright", StringComparison.OrdinalIgnoreCase) >= 0
        || comment.IndexOf("license", StringComparison.OrdinalIgnoreCase) >= 0
        || comment.IndexOf("licence", StringComparison.OrdinalIgnoreCase) >= 0
        || comment.IndexOfAny(DrawingChars) >= 0
        || comment.IndexOf("+-", StringComparison.Ordinal) >= 0
        || comment.IndexOf("-+", StringComparison.Ordinal) >= 0
        || comment.IndexOf("->", StringComparison.Ordinal) >= 0
        || comment.IndexOf("<-", StringComparison.Ordinal) >= 0
        || comment.IndexOf("=>", StringComparison.Ordinal) >= 0
        || comment.IndexOf("<=", StringComparison.Ordinal) >= 0;

    private static readonly string[] TaskMarkers = { "TODO", "FIXME", "HACK", "XXX", "UNDONE" };

    private static readonly char[] DrawingChars =
    {
        '|', '│', '┃', '║', '┌', '┐', '└', '┘', '├', '┤', '┬', '┴', '┼',
        '╔', '╗', '╚', '╝', '╠', '╣', '→', '←', '↑', '↓', '▶', '▼',
    };
}
