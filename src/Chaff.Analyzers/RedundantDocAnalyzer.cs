using System;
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
    /// <summary>Report, but offer no fix: removing this element alone would leave the block worse (CS1573, or no summary).</summary>
    internal const string NoFixProperty = "NoFix";
    internal const string SiblingGroupSpansProperty = "SiblingGroupSpans";

    /// <summary>Every element of the block is redundant and nothing else is in it: the fix removes the whole block.</summary>
    internal const string WholeBlockSpanProperty = "WholeBlockSpan";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "XML doc element only restates the declaration",
        messageFormat: "The <{0}> of '{1}' says nothing the declaration does not",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A <summary>, <param>, <typeparam>, <returns> or <value> whose every word is already in the name or type it documents, or is a filler word or GhostDoc template residue. " +
            "The fix removes the whole block when every element is redundant; otherwise it removes redundant <param>/<returns>/<value> elements but always keeps the <summary>, so no block is left without one.");

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex Element = new(@"<(summary|param|typeparam|returns|value)\b([^>]*)>(.*?)</\1>", Options | RegexOptions.Singleline);
    private static readonly Regex NameAttribute = new(@"name\s*=\s*""([^""]*)""", Options);
    private static readonly Regex Exterior = new(@"^\s*///", Options | RegexOptions.Multiline);
    private static readonly Regex SeeCref = new(@"<see(?:also)?\s+cref\s*=\s*""([^""]*)""\s*(?:/>|>.*?</see(?:also)?>)", Options | RegexOptions.Singleline);
    private static readonly Regex Reference = new(@"<\w+\s+\w+\s*=\s*""([^""]*)""\s*/>", Options);
    private static readonly Regex Tag = new("<[^>]*>", Options);

    // The sentence StyleCop's code fix writes for every async method.
    private static readonly Regex TaskBoilerplate = new(@"^\s*an?\s+[\w{}.]+\s+(that\s+)?represent(s|ing)\s+the\s+asynchronous\s+operation\.?\s*$", Options | RegexOptions.IgnoreCase);

    private static readonly Regex BoilerplatePhrases = new(
        @"^\s*gets\s+or\s+sets\s+(?:a|the)\s+value\s+(?:indicating\s+whether\b)?|" +
        @"^\s*gets\s+(?:a|the)\s+value\s+(?:indicating\s+whether\b)?|" +
        @"^\s*gets\s+or\s+sets\b|" +
        @"^\s*initializes\s+a\s+new\s+instance\s+of(?:\s+the)?\b|" +
        @"^\s*determines\s+whether\b|" +
        @"^\s*called\s+when\b|" +
        @"\btrue\s+or\s+false\b",
        Options | RegexOptions.IgnoreCase);

    // GhostDoc's template residue: the identifier split into lower-case words and wrapped in brackets,
    // "whether [is carnet sale computed]". Two or more words, so "[optional]" or "[deprecated]" still count as prose.
    private static readonly Regex GhostDocPhrase = new(@"\[[a-z]+(?:\s+[a-z]+)+\]", Options);

    private static readonly Regex DocExterior = new(@"/{3,}", Options);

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

        // Word sets are built once per symbol and element kind, not once per element (SLOP0001 was the costliest rule).
        var cache = new Dictionary<string, KnownWords>(StringComparer.Ordinal);

        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            if (DocComments.Find(declaration, context.CancellationToken) is not { } block)
                continue;

            var matches = Element.Matches(block.Text);
            if (matches.Count == 0)
                continue;

            var evaluated = new List<(Match Match, string Tag, bool Redundant)>(matches.Count);
            int totalParams = 0, redundantParams = 0;
            int totalTypeParams = 0, redundantTypeParams = 0;

            foreach (Match element in matches)
            {
                var tag = element.Groups[1].Value;
                var redundant = IsRedundant(symbol, tag, element.Groups[2].Value, element.Groups[3].Value, cache);
                evaluated.Add((element, tag, redundant));

                if (tag == "param")
                {
                    totalParams++;
                    if (redundant)
                        redundantParams++;
                }
                else if (tag == "typeparam")
                {
                    totalTypeParams++;
                    if (redundant)
                        redundantTypeParams++;
                }
            }

            if (!evaluated.Any(e => e.Redundant))
                continue;

            // A block that only paraphrases its documented base is SLOP0002's: its fix replaces the whole block,
            // and two conflicting fixes on one block help nobody.
            if (InheritedDocs.Reports(symbol, block.Text, context.CancellationToken, out _))
                continue;

            var hasSummary = evaluated.Any(e => e.Tag == "summary");
            var wholeBlock = evaluated.All(e => e.Redundant)
                && DocExterior.Replace(Element.Replace(block.Text, " "), " ").Trim().Length == 0
                ? $"{block.Start}:{block.Text.Length}"
                : null;

            string? allParamSpans = redundantParams > 1 && redundantParams == totalParams
                ? string.Join(";", evaluated.Where(e => e.Tag == "param" && e.Redundant)
                    .Select(e => $"{block.Start + e.Match.Index}:{e.Match.Length}"))
                : null;

            string? allTypeParamSpans = redundantTypeParams > 1 && redundantTypeParams == totalTypeParams
                ? string.Join(";", evaluated.Where(e => e.Tag == "typeparam" && e.Redundant)
                    .Select(e => $"{block.Start + e.Match.Index}:{e.Match.Length}"))
                : null;

            foreach (var (element, tag, redundant) in evaluated)
            {
                if (!redundant)
                    continue;

                var properties = ImmutableDictionary<string, string?>.Empty;
                if (wholeBlock is not null)
                {
                    properties = properties.Add(WholeBlockSpanProperty, wholeBlock);
                }
                else if (tag == "summary" || !hasSummary)
                {
                    // Other elements stay, so the summary stays too: a block of <param>/<returns> with no <summary> is worse.
                    properties = properties.Add(NoFixProperty, "true");
                }
                else if (tag == "param")
                {
                    if (redundantParams < totalParams)
                        properties = properties.Add(NoFixProperty, "true");
                    else if (allParamSpans is not null)
                        properties = properties.Add(SiblingGroupSpansProperty, allParamSpans);
                }
                else if (tag == "typeparam")
                {
                    if (redundantTypeParams < totalTypeParams)
                        properties = properties.Add(NoFixProperty, "true");
                    else if (allTypeParamSpans is not null)
                        properties = properties.Add(SiblingGroupSpansProperty, allTypeParamSpans);
                }

                var span = new TextSpan(block.Start + element.Index, element.Length);
                context.ReportDiagnostic(Diagnostic.Create(
                    Rule,
                    Location.Create(declaration.SyntaxTree, span),
                    properties,
                    tag,
                    name));
            }
        }
    }

    /// <summary>The words a summary of <paramref name="symbol"/> may use without saying anything: its name, its type's, its parameters', and filler.</summary>
    internal static KnownWords DeclarationWords(ISymbol symbol) =>
        BuildKnownWords(symbol, "summary", null, null, GetParameters(symbol));

    /// <summary>Removes template phrases ("Gets or sets", GhostDoc's "[bracketed words]") from normalized prose.</summary>
    internal static string StripBoilerplate(string normalizedProse) =>
        BoilerplatePhrases.Replace(GhostDocPhrase.Replace(normalizedProse, " "), " ");

    internal static bool IsJudgedTag(string tag) => tag is "summary" or "param" or "typeparam" or "returns" or "value";

    internal sealed class KnownWords
    {
        public HashSet<string> Known { get; } = new(WordTokenizer.BaseFillerWords, StringComparer.Ordinal);

        public HashSet<string> Numbers { get; } = new(StringComparer.Ordinal);

        public List<string> RawIdentifiers { get; } = new();
    }

    internal static bool IsRedundant(ISymbol symbol, string tag, string attributes, string content, Dictionary<string, KnownWords>? cache = null)
    {
        var strippedExterior = Exterior.Replace(content, " ");
        var proseWithRefs = Tag.Replace(Reference.Replace(strippedExterior, " $1 "), " ");

        if (tag is "returns" or "value" && TaskBoilerplate.IsMatch(proseWithRefs))
            return true;

        var parameters = GetParameters(symbol);
        var documentedParamName = tag is "param" or "typeparam"
            ? NameAttribute.Match(attributes).Groups[1].Value
            : null;
        var documentedParam = tag == "param"
            ? parameters.FirstOrDefault(p => p.Name == documentedParamName)
            : null;

        // A <see cref="..."/> targeting a distinct symbol is cross-reference documentation, not restatement.
        if (HasDistinctSeeReference(symbol, tag, documentedParam, strippedExterior))
            return false;

        var prose = WordTokenizer.NormalizeText(proseWithRefs);

        // Route paths, fragments, and URLs carry concrete information that punctuation-stripping would lose.
        if (WordTokenizer.ContainsRouteOrUrl(prose))
            return false;

        var proseNoBoilerplate = BoilerplatePhrases.Replace(GhostDocPhrase.Replace(prose, " "), " ");

        var key = tag is "param" or "typeparam" ? tag + ":" + documentedParamName : tag;
        KnownWords? words = null;
        if (cache?.TryGetValue(key, out words) != true || words is null)
        {
            words = BuildKnownWords(symbol, tag, documentedParamName, documentedParam, parameters);
            if (cache is not null)
                cache[key] = words;
        }

        var known = words.Known;
        var knownNumbers = words.Numbers;
        var rawIdentifiers = words.RawIdentifiers;

        // A concrete PascalCase/camelCase compound identifier not present in the declaration is novel info.
        foreach (var compound in WordTokenizer.CompoundIdentifiers(proseNoBoilerplate))
        {
            if (!MatchesAnyIdentifier(rawIdentifiers, compound))
                return false;
        }

        // Numeric literals in prose that do not appear in the declaration convey concrete constraints.
        foreach (var number in WordTokenizer.Numbers(proseNoBoilerplate))
        {
            if (!knownNumbers.Contains(number))
                return false;
        }

        foreach (var word in WordTokenizer.Words(proseNoBoilerplate))
        {
            if (!known.Contains(WordTokenizer.Stem(word)))
                return false;
        }

        return true;
    }

    private static KnownWords BuildKnownWords(
        ISymbol symbol,
        string tag,
        string? documentedParamName,
        IParameterSymbol? documentedParam,
        ImmutableArray<IParameterSymbol> parameters)
    {
        var words = new KnownWords();
        var known = words.Known;
        var knownNumbers = words.Numbers;
        var rawIdentifiers = words.RawIdentifiers;

        AddSymbolKindFiller(known, symbol, tag);

        ITypeSymbol? effectiveType = null;
        switch (tag)
        {
            case "summary":
                AddRaw(rawIdentifiers, known, knownNumbers, symbol.Name);
                AddContainingType(rawIdentifiers, known, knownNumbers, symbol.ContainingType);
                foreach (var parameter in parameters)
                {
                    AddRaw(rawIdentifiers, known, knownNumbers, parameter.Name);
                    AddTypeName(rawIdentifiers, null, null, parameter.Type);
                }

                effectiveType = GetMemberValueType(symbol);
                AddTypeName(rawIdentifiers, null, null, effectiveType);
                break;

            case "param":
            case "typeparam":
                AddRaw(rawIdentifiers, known, knownNumbers, documentedParamName);
                effectiveType = documentedParam?.Type;
                AddTypeName(rawIdentifiers, known, knownNumbers, effectiveType);
                break;

            default:
                AddRaw(rawIdentifiers, known, knownNumbers, symbol.Name);
                effectiveType = GetMemberValueType(symbol);
                AddTypeName(rawIdentifiers, known, knownNumbers, effectiveType);
                break;
        }

        if (IsBoolLike(effectiveType))
            known.UnionWith(WordTokenizer.BoolFillerWords);

        return words;
    }

    private static bool HasDistinctSeeReference(ISymbol symbol, string tag, IParameterSymbol? documentedParam, string content)
    {
        var matches = SeeCref.Matches(content);
        if (matches.Count == 0)
            return false;

        var selfNames = new HashSet<string>(StringComparer.Ordinal);
        var allowedQualifiers = new HashSet<string>(StringComparer.Ordinal);

        if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: { } ctorType })
        {
            selfNames.Add(ctorType.Name);
            AddNamespaceQualifiers(allowedQualifiers, ctorType.ContainingNamespace);
        }
        else
        {
            selfNames.Add(symbol.Name);
            if (symbol.ContainingType is { } containing)
                allowedQualifiers.Add(containing.Name);
            AddNamespaceQualifiers(allowedQualifiers, symbol.ContainingNamespace);
        }

        if (tag == "param" && documentedParam is not null)
        {
            AddTypeSelfNames(selfNames, allowedQualifiers, documentedParam.Type);
        }
        else if (tag != "typeparam")
        {
            AddTypeSelfNames(selfNames, allowedQualifiers, GetMemberValueType(symbol));
        }

        foreach (Match match in matches)
        {
            var raw = match.Groups[1].Value.Trim();
            if (raw.Length == 0)
                continue;

            var (last, qualifier) = ParseCref(raw);
            if (last.Length == 0)
                continue;

            if (!selfNames.Contains(last))
                return true;

            if (qualifier is not null && !allowedQualifiers.Contains(qualifier))
                return true;
        }

        return false;
    }

    private static (string Last, string? Qualifier) ParseCref(string raw)
    {
        // Strip doc-id prefix like "T:" or "M:".
        if (raw.Length > 2 && raw[1] == ':' && char.IsLetter(raw[0]))
            raw = raw.Substring(2);

        // Strip method parameter list "(...)".
        var paren = raw.IndexOf('(');
        if (paren >= 0)
            raw = raw.Substring(0, paren);

        // Strip generic arguments "{...}", "<...>", "&lt;...&gt;".
        var generic = raw.IndexOfAny(new[] { '{', '<' });
        if (generic >= 0)
            raw = raw.Substring(0, generic);

        var ampLt = raw.IndexOf("&lt;", StringComparison.Ordinal);
        if (ampLt >= 0)
            raw = raw.Substring(0, ampLt);

        var segments = raw.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return ("", null);

        var last = StripArity(segments[segments.Length - 1].Trim());
        var qualifier = segments.Length >= 2 ? StripArity(segments[segments.Length - 2].Trim()) : null;
        return (last, qualifier);
    }

    private static string StripArity(string name)
    {
        var tick = name.IndexOf('`');
        return tick >= 0 ? name.Substring(0, tick) : name;
    }

    private static void AddTypeSelfNames(HashSet<string> selfNames, HashSet<string> qualifiers, ITypeSymbol? type)
    {
        if (type is null)
            return;

        if (type is IArrayTypeSymbol array)
        {
            AddTypeSelfNames(selfNames, qualifiers, array.ElementType);
            return;
        }

        selfNames.Add(type.Name);
        var minimal = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat).TrimEnd('?');
        var genericIdx = minimal.IndexOf('<');
        if (genericIdx > 0)
            minimal = minimal.Substring(0, genericIdx);
        selfNames.Add(minimal);
        AddNamespaceQualifiers(qualifiers, type.ContainingNamespace);

        if (type is INamedTypeSymbol named && named.TypeArguments.Length > 0)
        {
            foreach (var arg in named.TypeArguments)
            {
                selfNames.Add(arg.Name);
                AddNamespaceQualifiers(qualifiers, arg.ContainingNamespace);
            }
        }
    }

    private static void AddNamespaceQualifiers(HashSet<string> qualifiers, INamespaceSymbol? ns)
    {
        while (ns is not null && !ns.IsGlobalNamespace)
        {
            qualifiers.Add(ns.Name);
            ns = ns.ContainingNamespace;
        }
    }

    private static ImmutableArray<IParameterSymbol> GetParameters(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method => method.Parameters,
        IPropertySymbol property => property.Parameters,
        INamedTypeSymbol { IsRecord: true } record => record.InstanceConstructors
            .FirstOrDefault(c => !c.IsImplicitlyDeclared && c.Parameters.Length > 0
                && c.DeclaringSyntaxReferences.Any(r => record.DeclaringSyntaxReferences.Any(rr => rr.Span == r.Span)))
            ?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty,
        _ => ImmutableArray<IParameterSymbol>.Empty,
    };

    private static ITypeSymbol? GetMemberValueType(ISymbol symbol) => symbol switch
    {
        IMethodSymbol { MethodKind: not MethodKind.Constructor } method => method.ReturnType,
        IPropertySymbol property => property.Type,
        IFieldSymbol field => field.Type,
        IEventSymbol @event => @event.Type,
        _ => null,
    };

    private static bool IsBoolLike(ITypeSymbol? type)
    {
        if (type is null)
            return false;

        if (type.SpecialType == SpecialType.System_Boolean)
            return true;

        if (type is INamedTypeSymbol named && named.TypeArguments.Length == 1)
        {
            var outer = named.OriginalDefinition.ToDisplayString();
            if (outer is "System.Nullable<T>" or "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>")
                return IsBoolLike(named.TypeArguments[0]);
        }

        return false;
    }

    private static void AddSymbolKindFiller(HashSet<string> known, ISymbol symbol, string tag)
    {
        if (tag == "value")
            known.Add(WordTokenizer.Stem("value"));
        else if (tag == "param")
            known.Add(WordTokenizer.Stem("parameter"));
        else if (tag == "typeparam")
        {
            known.Add(WordTokenizer.Stem("type"));
            known.Add(WordTokenizer.Stem("parameter"));
        }

        switch (symbol)
        {
            case IEventSymbol:
                known.Add(WordTokenizer.Stem("event"));
                break;
            case IFieldSymbol:
                known.Add(WordTokenizer.Stem("field"));
                break;
            case IPropertySymbol:
                known.Add(WordTokenizer.Stem("property"));
                break;
            case IMethodSymbol { MethodKind: MethodKind.Constructor } ctor:
                known.Add(WordTokenizer.Stem("constructor"));
                AddTypeKindFiller(known, ctor.ContainingType);
                break;
            case IMethodSymbol:
                known.Add(WordTokenizer.Stem("method"));
                break;
            case INamedTypeSymbol namedType:
                known.Add(WordTokenizer.Stem("type"));
                AddTypeKindFiller(known, namedType);
                break;
        }
    }

    private static void AddTypeKindFiller(HashSet<string> known, INamedTypeSymbol? type)
    {
        if (type is null)
            return;

        switch (type.TypeKind)
        {
            case TypeKind.Class:
                known.Add(WordTokenizer.Stem("class"));
                break;
            case TypeKind.Struct:
                known.Add(WordTokenizer.Stem("struct"));
                break;
            case TypeKind.Interface:
                known.Add(WordTokenizer.Stem("interface"));
                break;
            case TypeKind.Enum:
                known.Add(WordTokenizer.Stem("enum"));
                break;
            case TypeKind.Delegate:
                known.Add(WordTokenizer.Stem("delegate"));
                break;
        }

        if (type.IsRecord)
            known.Add(WordTokenizer.Stem("record"));
    }

    private static void AddContainingType(List<string> rawIdentifiers, HashSet<string> known, HashSet<string> knownNumbers, INamedTypeSymbol? containing)
    {
        if (containing is null)
            return;

        AddRaw(rawIdentifiers, known, knownNumbers, containing.Name);
        if (containing.TypeKind == TypeKind.Interface && containing.Name.Length > 1 && containing.Name[0] == 'I' && char.IsUpper(containing.Name[1]))
            rawIdentifiers.Add(containing.Name.Substring(1));
    }

    private static void AddTypeName(List<string> rawIdentifiers, HashSet<string>? known, HashSet<string>? knownNumbers, ITypeSymbol? type)
    {
        if (type is null)
            return;

        var display = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        rawIdentifiers.Add(display);
        rawIdentifiers.Add(type.Name);
        if (known is not null)
            WordTokenizer.AddStemmedWords(known, display);
        if (knownNumbers is not null)
            WordTokenizer.AddNumbers(knownNumbers, display);
    }

    private static void AddRaw(List<string> rawIdentifiers, HashSet<string> known, HashSet<string> knownNumbers, string? identifier)
    {
        if (string.IsNullOrEmpty(identifier))
            return;

        rawIdentifiers.Add(identifier!);
        WordTokenizer.AddStemmedWords(known, identifier);
        WordTokenizer.AddNumbers(knownNumbers, identifier);
    }

    internal static bool MatchesAnyIdentifier(List<string> rawIdentifiers, string compound)
    {
        foreach (var raw in rawIdentifiers)
        {
            if (raw.IndexOf(compound, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }

        return false;
    }
}
