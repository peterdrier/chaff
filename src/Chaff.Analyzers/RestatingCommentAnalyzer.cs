using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RestatingCommentAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0006";
    public const string AaaDiagnosticId = "SLOP0012";
    public const string RegionDiagnosticId = "SLOP0013";

    private static readonly DiagnosticDescriptor RestatingRule = new(
        DiagnosticId,
        title: "Comment restates the code or adds scaffold noise",
        messageFormat: "{0}",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A single-line comment that only restates the next statement, or an ASCII divider banner. " +
            "Comments of fewer than two words, comments with notation (==, ->, [, arithmetic), section headings above an if/foreach/while with a multi-statement body, " +
            "and dividers framing a license header or an ASCII diagram are left alone.");

    private static readonly DiagnosticDescriptor AaaRule = new(
        AaaDiagnosticId,
        title: "Arrange/Act/Assert scaffold comment",
        messageFormat: "{0}",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(AaaDiagnosticId),
        description: "A standalone `// Arrange`, `// Act` or `// Assert` label. Separate from SLOP0006 because many teams keep these on purpose.");

    private static readonly DiagnosticDescriptor RegionRule = new(
        RegionDiagnosticId,
        title: "#region directive",
        messageFormat: "{0}",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        // Off by default: regions are a team convention, and many codebases use them on purpose. Opt in per repo.
        isEnabledByDefault: false,
        helpLinkUri: HelpLinks.For(RegionDiagnosticId),
        description: "A #region/#endregion pair. Disabled by default; enable it with dotnet_diagnostic.SLOP0013.severity. " +
            "There is no fix: how to restructure a region is the team's call.");

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex AaaScaffold = new(
        @"^(?:arrange|act|assert)(?:\s*[/&]\s*(?:arrange|act|assert))?\s*[.:]?\s*$",
        Options | RegexOptions.IgnoreCase);

    private static readonly Regex DividerBanner = new(
        @"^[-=*_~#\u2500\u2550\u2501\u00B7\u2022\s]{4,}$",
        Options);

    private static readonly Regex DirectiveOrMarker = new(
        @"^(?:todo|fixme|hack|bug|note|undone|xxx|review|warn|warning|optimize|perf|safety|invariant|arch|resharper|nolint|pragma|noinspection|nullable|nosonar|suppress|cspell|prettier|eslint|sonar|cs\d+|ca\d+|ide\d+|slop\d+|sa\d+)\b|^\s*[a-zA-Z_][a-zA-Z0-9_-]*\s*:",
        Options | RegexOptions.IgnoreCase);

    // Notation says something the code's words don't: "// x == y", "// a -> b", "// [start, end)", "// floor(n / 2)".
    private static readonly Regex Notation = new(
        @"==|->|\[|\b(?:floor|ceil(?:ing)?|round|min|max|abs|sqrt|pow|log|exp|mod)\s*\(|[\w)]\s*[+*/%^]\s*[\w(]|[\w)]\s+-\s+[\w(]",
        Options | RegexOptions.IgnoreCase);

    private static readonly Regex Whitespace = new(@"\s+", Options);

    private static readonly Regex FrameText = new(@"\b(?:copyright|licen[cs]e[ds]?)\b", Options | RegexOptions.IgnoreCase);

    private static readonly ImmutableHashSet<string> MeaningfulWords = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "not", "never", "no", "except", "unless", "without", "only", "because", "since",
        "avoid", "prevent", "ensure", "workaround", "must", "cannot", "instead", "otherwise",
        "before", "after", "first", "then", "already", "still", "yet", "always", "or");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(RestatingRule, AaaRule, RegionRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxTreeAction(AnalyzeTree);
    }

    private static void AnalyzeTree(SyntaxTreeAnalysisContext context)
    {
        var root = context.Tree.GetRoot(context.CancellationToken);
        var reportedSpans = new HashSet<int>();

        // Scaffold trivia anywhere in the tree (#region/#endregion, standalone AAA comments, ASCII dividers), and
        // comments restating the statement below them.
        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (trivia.IsKind(SyntaxKind.RegionDirectiveTrivia) || trivia.IsKind(SyntaxKind.EndRegionDirectiveTrivia))
            {
                if (reportedSpans.Add(trivia.SpanStart))
                {
                    var kind = trivia.IsKind(SyntaxKind.RegionDirectiveTrivia) ? "#region" : "#endregion";
                    var location = trivia.GetStructure() is DirectiveTriviaSyntax dir
                        ? Location.Create(context.Tree, dir.Span)
                        : trivia.GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(
                        RegionRule,
                        location,
                        $"Remove '{kind}' scaffold directive"));
                }

                continue;
            }

            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                continue;

            var raw = trivia.ToString();
            if (IsDocComment(raw))
                continue;

            var body = raw.Substring(2).Trim();
            if (body.Length == 0)
                continue;

            if (IsDividerBanner(body))
            {
                if (!FramesLicenseOrDiagram(trivia) && reportedSpans.Add(trivia.SpanStart))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        RestatingRule,
                        trivia.GetLocation(),
                        "Remove ASCII divider banner comment"));
                }

                continue;
            }

            if (AaaScaffold.IsMatch(body) && IsStandaloneAaaComment(trivia))
            {
                if (reportedSpans.Add(trivia.SpanStart))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        AaaRule,
                        trivia.GetLocation(),
                        $"Remove standalone '// {body}' scaffold comment"));
                }

                continue;
            }

            // A `//` comment directly before a statement, restating that statement.
            if (RestatesOwningStatement(trivia, body) && reportedSpans.Add(trivia.SpanStart))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    RestatingRule,
                    trivia.GetLocation(),
                    "Comment only restates the following statement"));
            }
        }

    }

    /// <summary>
    /// The statements <paramref name="comment"/> sits directly above, outermost first: the non-block statements whose
    /// first token carries it as leading trivia. One trivia walk finds both scaffold and restating comments.
    /// </summary>
    private static IEnumerable<StatementSyntax> OwningStatements(SyntaxTrivia comment)
    {
        var token = comment.Token;
        if (!token.LeadingTrivia.Contains(comment))
            yield break;

        var owners = new List<StatementSyntax>();
        for (var node = token.Parent; node is not null; node = node.Parent)
        {
            if (node is StatementSyntax statement)
            {
                if (statement.GetFirstToken() != token)
                    break;
                if (statement is not BlockSyntax)
                    owners.Add(statement);
            }
            else if (node.GetFirstToken() != token)
            {
                break;
            }
        }

        for (var i = owners.Count - 1; i >= 0; i--)
            yield return owners[i];
    }

    private static bool RestatesOwningStatement(SyntaxTrivia comment, string body)
    {
        // "// PetaPoco", "// SByte": a one-token label is low value, but not a restatement.
        if (Whitespace.Split(body).Length < 2)
            return false;

        if (DirectiveOrMarker.IsMatch(body) || WordTokenizer.ContainsRouteOrUrl(body) || Notation.IsMatch(body))
            return false;

        foreach (var statement in OwningStatements(comment))
        {
            if (FindSingleDirectComment(statement.GetLeadingTrivia()) is not { } direct || direct != comment)
                continue;

            if (!IsSectionHeading(statement) && RestatesStatement(body, statement))
                return true;
        }

        return false;
    }

    private static bool IsDocComment(string raw) =>
        raw.StartsWith("///", StringComparison.Ordinal) && !raw.StartsWith("////", StringComparison.Ordinal);

    private static bool IsDividerBanner(string body)
    {
        if (!DividerBanner.IsMatch(body))
            return false;

        var symbolCount = 0;
        foreach (var ch in body)
        {
            if (!char.IsWhiteSpace(ch))
                symbolCount++;
        }

        return symbolCount >= 4;
    }

    /// <summary>
    /// A divider in a comment block that holds a copyright or license notice, or an ASCII diagram
    /// (lines starting with <c>|</c> or <c>+-</c>), is part of that frame or drawing.
    /// </summary>
    private static bool FramesLicenseOrDiagram(SyntaxTrivia divider)
    {
        var token = divider.Token;
        var list = token.LeadingTrivia.Contains(divider) ? token.LeadingTrivia : token.TrailingTrivia;
        var index = list.IndexOf(divider);
        if (index < 0)
            return false;

        foreach (var direction in new[] { -1, 1 })
        {
            var eols = 0;
            for (var i = index + direction; i >= 0 && i < list.Count; i += direction)
            {
                var trivia = list[i];
                if (trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                    continue;
                if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                {
                    if (++eols > 1)
                        break;
                    continue;
                }

                if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
                    break;

                eols = 0;
                var text = trivia.ToString();
                if (FrameText.IsMatch(text))
                    return true;

                var line = trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ? text.TrimStart('/').Trim() : "";
                if (line.StartsWith("|", StringComparison.Ordinal) || line.StartsWith("+-", StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    private static bool IsStandaloneAaaComment(SyntaxTrivia trivia)
    {
        var token = trivia.Token;
        var list = token.LeadingTrivia;
        var idx = list.IndexOf(trivia);
        return idx >= 0;
    }

    private static SyntaxTrivia? FindSingleDirectComment(SyntaxTriviaList list)
    {
        // Walk backwards from the end of leading trivia: skip whitespace, expect one EndOfLine, then a SingleLineCommentTrivia.
        var i = list.Count - 1;
        while (i >= 0 && list[i].IsKind(SyntaxKind.WhitespaceTrivia))
            i--;

        if (i < 0 || !list[i].IsKind(SyntaxKind.EndOfLineTrivia))
            return null;
        i--;

        if (i < 0 || !list[i].IsKind(SyntaxKind.SingleLineCommentTrivia))
            return null;

        var commentIndex = i;

        // Must be a single-line comment (not part of a multi-line prose comment block above it).
        // Ignore adjacent scaffold lines (AAA labels / divider banners) so `// Act` + `// Save user` still flags both.
        if (HasAdjacentProseComment(list, commentIndex, -1))
            return null;

        return list[commentIndex];
    }

    private static bool HasAdjacentProseComment(SyntaxTriviaList list, int index, int direction)
    {
        var eols = 0;
        for (var i = index + direction; i >= 0 && i < list.Count; i += direction)
        {
            var kind = list[i].Kind();
            if (kind == SyntaxKind.WhitespaceTrivia)
                continue;
            if (kind == SyntaxKind.EndOfLineTrivia)
            {
                eols++;
                if (eols > 1)
                    return false;
                continue;
            }

            if (kind == SyntaxKind.MultiLineCommentTrivia)
                return true;

            if (kind == SyntaxKind.SingleLineCommentTrivia)
            {
                var raw = list[i].ToString();
                if (IsDocComment(raw))
                    return false;

                var body = raw.Substring(2).Trim();
                if (body.Length == 0 || IsDividerBanner(body) || AaaScaffold.IsMatch(body))
                    return false;

                return true;
            }

            return false;
        }

        return false;
    }

    private static bool RestatesStatement(string body, StatementSyntax statement)
    {
        var normalized = WordTokenizer.NormalizeText(body);

        var known = new HashSet<string>(WordTokenizer.BaseFillerWords, StringComparer.Ordinal);
        var knownNumbers = new HashSet<string>(StringComparer.Ordinal);
        var rawIdentifiers = new List<string>();

        CollectStatementTokens(statement, known, knownNumbers, rawIdentifiers);

        foreach (var compound in WordTokenizer.CompoundIdentifiers(normalized))
        {
            if (!rawIdentifiers.Any(raw => raw.IndexOf(compound, StringComparison.OrdinalIgnoreCase) >= 0))
                return false;
        }

        foreach (var number in WordTokenizer.Numbers(normalized))
        {
            if (!knownNumbers.Contains(number))
                return false;
        }

        var nonFillerCount = 0;
        foreach (var word in WordTokenizer.Words(normalized))
        {
            var lower = word.ToLowerInvariant();
            if (MeaningfulWords.Contains(lower))
                return false;

            var stemmed = WordTokenizer.Stem(word);
            if (!known.Contains(stemmed))
                return false;

            if (!WordTokenizer.BaseFillerWords.Contains(stemmed))
                nonFillerCount++;
        }

        // "// passengers", "// Journey": a one-word label is low value, but not a restatement.
        return nonFillerCount >= 2;
    }

    /// <summary>A comment above a compound statement with a multi-statement body labels the body, not the header.</summary>
    private static bool IsSectionHeading(StatementSyntax statement)
    {
        var body = statement switch
        {
            IfStatementSyntax s => s.Statement,
            CommonForEachStatementSyntax s => s.Statement,
            WhileStatementSyntax s => s.Statement,
            _ => null,
        };

        return body is BlockSyntax { Statements.Count: > 1 };
    }

    private static void CollectStatementTokens(
        StatementSyntax statement,
        HashSet<string> known,
        HashSet<string> knownNumbers,
        List<string> rawIdentifiers)
    {
        // For compound statements (if/foreach/for/while/switch/try/using/lock), only inspect the header,
        // never nested block bodies — a comment above a multi-line block summarizes the whole block.
        IEnumerable<SyntaxToken> tokens = statement switch
        {
            IfStatementSyntax s => s.Condition.DescendantTokens().Prepend(s.IfKeyword),
            ForEachStatementSyntax s => s.Identifier.AsEnumerable()
                .Concat(s.Type.DescendantTokens())
                .Concat(s.Expression.DescendantTokens())
                .Prepend(s.ForEachKeyword),
            ForEachVariableStatementSyntax s => s.Variable.DescendantTokens()
                .Concat(s.Expression.DescendantTokens())
                .Prepend(s.ForEachKeyword),
            WhileStatementSyntax s => s.Condition.DescendantTokens().Prepend(s.WhileKeyword),
            ForStatementSyntax s => (s.Declaration?.DescendantTokens() ?? Enumerable.Empty<SyntaxToken>())
                .Concat(s.Initializers.SelectMany(e => e.DescendantTokens()))
                .Concat(s.Condition?.DescendantTokens() ?? Enumerable.Empty<SyntaxToken>())
                .Concat(s.Incrementors.SelectMany(e => e.DescendantTokens()))
                .Prepend(s.ForKeyword),
            SwitchStatementSyntax s => s.Expression.DescendantTokens().Prepend(s.SwitchKeyword),
            UsingStatementSyntax s => (s.Declaration?.DescendantTokens() ?? Enumerable.Empty<SyntaxToken>())
                .Concat(s.Expression?.DescendantTokens() ?? Enumerable.Empty<SyntaxToken>())
                .Prepend(s.UsingKeyword),
            LockStatementSyntax s => s.Expression.DescendantTokens().Prepend(s.LockKeyword),
            TryStatementSyntax => Enumerable.Empty<SyntaxToken>(),
            DoStatementSyntax => Enumerable.Empty<SyntaxToken>(),
            _ => statement.DescendantTokens(),
        };

        foreach (var token in tokens)
        {
            if (token.IsKind(SyntaxKind.IdentifierToken))
            {
                var value = token.ValueText;
                rawIdentifiers.Add(value);
                WordTokenizer.AddStemmedWords(known, value);
                WordTokenizer.AddNumbers(knownNumbers, value);
            }
            else if (token.IsKind(SyntaxKind.NumericLiteralToken))
            {
                WordTokenizer.AddNumbers(knownNumbers, token.Text);
            }
            else if (token.Kind() is SyntaxKind.ReturnKeyword or SyntaxKind.ThrowKeyword
                or SyntaxKind.NullKeyword or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword
                or SyntaxKind.NewKeyword or SyntaxKind.AwaitKeyword or SyntaxKind.BreakKeyword
                or SyntaxKind.ContinueKeyword or SyntaxKind.IfKeyword or SyntaxKind.ForEachKeyword
                or SyntaxKind.WhileKeyword or SyntaxKind.SwitchKeyword or SyntaxKind.UsingKeyword
                or SyntaxKind.LockKeyword or SyntaxKind.DefaultKeyword)
            {
                var value = token.ValueText;
                rawIdentifiers.Add(value);
                WordTokenizer.AddStemmedWords(known, value);
            }
        }
    }
}

internal static class SyntaxTokenExtensions
{
    public static IEnumerable<SyntaxToken> AsEnumerable(this SyntaxToken token)
    {
        yield return token;
    }
}
