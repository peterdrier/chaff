using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RedundantDocAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0001";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "XML doc element only restates the declaration",
        messageFormat: "The <{0}> of '{1}' says nothing the declaration does not",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "A <summary>, <param>, <typeparam>, <returns> or <value> whose every word is already in the name or type it documents, or is a filler word.");

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex Element = new(@"<(summary|param|typeparam|returns|value)\b([^>]*)>(.*?)</\1>", Options | RegexOptions.Singleline);
    private static readonly Regex NameAttribute = new(@"name\s*=\s*""([^""]*)""", Options);
    private static readonly Regex Exterior = new(@"^\s*///", Options | RegexOptions.Multiline);
    private static readonly Regex Reference = new(@"<\w+\s+\w+\s*=\s*""([^""]*)""\s*/>", Options);
    private static readonly Regex Tag = new("<[^>]*>", Options);
    private static readonly Regex Word = new("[A-Z]+(?![a-z])|[A-Z]?[a-z]+", Options);

    // The sentence StyleCop's code fix writes for every async method.
    private static readonly Regex TaskBoilerplate = new(@"^\s*an?\s+[\w{}.]+\s+(that\s+)?represent(s|ing)\s+the\s+asynchronous\s+operation\.?\s*$", Options | RegexOptions.IgnoreCase);

    private static readonly ImmutableHashSet<string> FillerWords = ImmutableHashSet.CreateRange(new[]
    {
        "a", "an", "the", "this", "that", "of", "for", "to", "in", "on", "by", "with", "from", "as", "at",
        "and", "or", "is", "are", "be", "was", "it", "its", "which", "whether", "indicating",
        "true", "false", "if", "else", "otherwise",
        "get", "set", "return", "represent", "initialize", "create", "new", "instance", "value",
        "class", "struct", "interface", "enum", "record", "type", "object", "method", "property", "field", "event",
        "used", "given", "specified", "current",
    }.Select(Stem));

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
        var name = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: { } type } ? type.Name : symbol.Name;

        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            if (DocComments.Find(declaration, context.CancellationToken) is not { } block)
                continue;

            foreach (Match element in Element.Matches(block.Text))
            {
                var tag = element.Groups[1].Value;
                if (!IsRedundant(symbol, tag, element.Groups[2].Value, element.Groups[3].Value))
                    continue;

                var span = new TextSpan(block.Start + element.Index, element.Length);
                context.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(declaration.SyntaxTree, span), tag, name));
            }
        }
    }

    private static bool IsRedundant(ISymbol symbol, string tag, string attributes, string content)
    {
        var prose = Tag.Replace(Reference.Replace(Exterior.Replace(content, " "), " $1 "), " ");
        var known = new HashSet<string>(FillerWords);
        var parameters = symbol switch
        {
            IMethodSymbol method => method.Parameters,
            IPropertySymbol property => property.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty,
        };

        switch (tag)
        {
            case "summary":
                AddWords(known, symbol.Name);
                AddWords(known, symbol.ContainingType?.Name);
                foreach (var parameter in parameters)
                    AddWords(known, parameter.Name);
                break;

            case "param":
            case "typeparam":
                var documented = NameAttribute.Match(attributes).Groups[1].Value;
                AddWords(known, documented);
                AddWords(known, parameters.FirstOrDefault(p => p.Name == documented)?.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
                break;

            default:
                if (TaskBoilerplate.IsMatch(prose))
                    return true;

                AddWords(known, symbol.Name);
                var returned = symbol switch
                {
                    IMethodSymbol method => method.ReturnType,
                    IPropertySymbol property => property.Type,
                    _ => null,
                };
                AddWords(known, returned?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
                break;
        }

        foreach (Match word in Word.Matches(prose))
        {
            if (!known.Contains(Stem(word.Value)))
                return false;
        }

        return true;
    }

    private static void AddWords(HashSet<string> words, string? identifier)
    {
        if (identifier is null)
            return;

        foreach (Match word in Word.Matches(identifier))
            words.Add(Stem(word.Value));
    }

    // Crude on purpose: "Gets"/"get", "handled"/"handle", "representing"/"represents" must compare equal.
    private static string Stem(string word)
    {
        word = word.ToLowerInvariant();
        if (word.Length > 5 && word.EndsWith("ing", System.StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 3);
        else if (word.Length > 4 && word.EndsWith("ed", System.StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 2);
        else if (word.Length > 4 && word.EndsWith("es", System.StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 2);
        else if (word.Length > 3 && word.EndsWith("s", System.StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 1);

        return word.Length > 3 && word.EndsWith("e", System.StringComparison.Ordinal) ? word.Substring(0, word.Length - 1) : word;
    }
}
