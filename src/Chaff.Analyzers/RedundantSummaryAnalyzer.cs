using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RedundantSummaryAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0001";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "XML summary only restates the member name",
        messageFormat: "The summary of '{0}' says nothing its name does not",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "A doc comment that is only a <summary>, whose every word is already in the member name, its containing type, its parameter names, or a filler word.");

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex Exterior = new(@"^\s*///", Options | RegexOptions.Multiline);
    private static readonly Regex OnlySummary = new(@"^\s*<summary>(.*)</summary>\s*$", Options | RegexOptions.Singleline);
    private static readonly Regex Reference = new(@"<\w+\s+\w+\s*=\s*""([^""]*)""\s*/>", Options);
    private static readonly Regex Tag = new("<[^>]*>", Options);
    private static readonly Regex Word = new("[A-Z]+(?![a-z])|[A-Z]?[a-z]+", Options);

    private static readonly ImmutableHashSet<string> FillerWords = ImmutableHashSet.CreateRange(System.Linq.Enumerable.Select(new[]
    {
        "a", "an", "the", "this", "that", "of", "for", "to", "in", "on", "by", "with", "from", "as", "at",
        "and", "or", "is", "are", "be", "it", "its", "which", "whether", "indicating",
        "get", "set", "return", "represent", "initialize", "create", "new", "instance", "value",
        "class", "struct", "interface", "enum", "record", "type", "object", "method", "property", "field", "event",
        "used", "given", "specified", "current",
    }, Normalize));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(
            Analyze,
            SymbolKind.NamedType, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var symbol = context.Symbol;
        var known = new HashSet<string>(FillerWords);
        AddWords(known, symbol.Name);
        AddWords(known, symbol.ContainingType?.Name);
        if (symbol is IMethodSymbol method)
        {
            foreach (var parameter in method.Parameters)
                AddWords(known, parameter.Name);
        }

        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            var node = reference.GetSyntax(context.CancellationToken);
            if (node is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } declarator)
            {
                // `int a, b;` shares one doc comment; judge it once, against the first name.
                if (declaration.Variables[0] != declarator)
                    continue;
                node = declaration.Parent;
            }

            // Anything else (a record's positional parameters, its primary constructor) has no doc comment of its own.
            if (node is not MemberDeclarationSyntax || (symbol is IMethodSymbol && node is not BaseMethodDeclarationSyntax))
                continue;

            if (FindRedundantSummary(node, known, context.CancellationToken) is { } span)
            {
                var name = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: { } type } ? type.Name : symbol.Name;
                context.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(node.SyntaxTree, span), name));
            }
        }
    }

    private static TextSpan? FindRedundantSummary(SyntaxNode node, HashSet<string> known, System.Threading.CancellationToken cancellationToken)
    {
        // Without /doc the compiler leaves `///` lines as plain comments, so read the text rather than the XML nodes.
        int start = -1, end = -1;
        foreach (var trivia in node.GetLeadingTrivia())
        {
            var isDoc = trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && IsDocLine(trivia.ToString()));
            if (!isDoc)
                continue;

            if (start < 0)
                start = trivia.FullSpan.Start;
            end = trivia.FullSpan.End;
        }

        if (start < 0)
            return null;

        var text = node.SyntaxTree.GetText(cancellationToken).ToString(TextSpan.FromBounds(start, end)).TrimEnd();
        var summary = OnlySummary.Match(Exterior.Replace(text, ""));
        if (!summary.Success)
            return null;

        var prose = Tag.Replace(Reference.Replace(summary.Groups[1].Value, " $1 "), " ");
        foreach (Match word in Word.Matches(prose))
        {
            if (!known.Contains(Normalize(word.Value)))
                return null;
        }

        return new TextSpan(start, text.Length);
    }

    private static bool IsDocLine(string comment) => comment.StartsWith("///", System.StringComparison.Ordinal) && !comment.StartsWith("////", System.StringComparison.Ordinal);

    private static void AddWords(HashSet<string> words, string? identifier)
    {
        if (identifier is null)
            return;

        foreach (Match word in Word.Matches(identifier))
            words.Add(Normalize(word.Value));
    }

    // "Gets" and "get", "users" and "user" count as the same word.
    private static string Normalize(string word)
    {
        word = word.ToLowerInvariant();
        return word.Length > 3 && word.EndsWith("s", System.StringComparison.Ordinal) ? word.Substring(0, word.Length - 1) : word;
    }
}
