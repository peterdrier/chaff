using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
        messageFormat: "The <{0}> of '{1}' only repeats the declaration; delete it, or state what the code cannot show (units, meaning, null case). Rewording is not a fix.",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A <summary>, <param>, <typeparam>, <returns> or <value> whose every word is already in the name or type it documents, or is a filler word or GhostDoc template residue.");

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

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

    // "Returns this builder", "the same instance": a fluent method's contract is that it returns its receiver, not a copy.
    private static readonly Regex SelfReference = new(@"\b(?:this|itself|same\s+instance)\b", Options | RegexOptions.IgnoreCase);

    // "The adjacent sibling combinator +.", "true for <c>/</c> and <c>\</c>": the symbol is the content.
    private static readonly char[] Symbols = { '+', '|', '*', '/', '\\', '<', '>', '=', '~', '^' };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var words = new DocWordCache();
            start.RegisterSymbolAction(
                c => Analyze(c, words),
                SymbolKind.NamedType, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event);
        });
    }

    private static void Analyze(SymbolAnalysisContext context, DocWordCache words)
    {
        var symbol = context.Symbol;
        var name = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: { } type } ? type.Name : symbol.Name;

        // A C# 14 extension block has no name; it displays as "extension(IEnumerable<T>)".
        if (name.Length == 0)
            name = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        // Word sets are built once per symbol and element kind, not once per element (SLOP0001 was the costliest rule).
        Dictionary<string, KnownWords>? cache = null;

        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            if (DocComments.Find(declaration, context.CancellationToken) is not { } block)
                continue;

            cache ??= new Dictionary<string, KnownWords>(StringComparer.Ordinal);

            var redundantElements = DocComments.Parse(block, declaration)
                .SelectMany(comment => comment.Doc.Content.OfType<XmlElementSyntax>()
                    .Select(element => (Element: element, comment.Offset)))
                // Without Diagnose mode an unclosed element carries no diagnostics, only a missing end tag.
                .Where(item => !item.Element.ContainsDiagnostics && !item.Element.EndTag.IsMissing && item.Element.StartTag.Name.Prefix is null)
                .Where(item =>
                {
                    var (element, offset) = item;
                    var tag = element.StartTag.Name.LocalName.ValueText;
                    if (!IsJudgedTag(tag))
                        return false;

                    var documentedName = element.StartTag.Attributes.OfType<XmlNameAttributeSyntax>()
                        .FirstOrDefault()?.Identifier.Identifier.ValueText;
                    var bodyStart = element.StartTag.Span.End;
                    var body = block.Text.Substring(bodyStart + offset - block.Start, element.EndTag.SpanStart - bodyStart);
                    return IsRedundant(symbol, tag, documentedName, body, cache, words);
                }).ToList();
            if (redundantElements.Count == 0)
                continue;

            // A block that only paraphrases its documented base already has a more specific diagnostic.
            if (InheritedDocs.Reports(symbol, block.Text, words, context.CancellationToken))
                continue;

            foreach (var (element, offset) in redundantElements)
            {
                var span = new TextSpan(offset + element.SpanStart, element.Span.Length);
                context.ReportDiagnostic(Diagnostic.Create(
                    Rule,
                    Location.Create(declaration.SyntaxTree, span),
                    element.StartTag.Name.LocalName.ValueText,
                    name));
            }
        }
    }

    /// <summary>The words a summary of <paramref name="symbol"/> may use without saying anything: its name, its type's, its parameters', and filler.</summary>
    internal static KnownWords DeclarationWords(ISymbol symbol, DocWordCache cache) =>
        BuildKnownWords(symbol, "summary", null, null, GetParameters(symbol), cache);

    /// <summary>Removes template phrases ("Gets or sets", GhostDoc's "[bracketed words]") from normalized prose.</summary>
    internal static string StripBoilerplate(string normalizedProse) =>
        BoilerplatePhrases.Replace(normalizedProse.IndexOf('[') >= 0 ? GhostDocPhrase.Replace(normalizedProse, " ") : normalizedProse, " ");

    internal static bool IsJudgedTag(string tag) => tag is "summary" or "param" or "typeparam" or "returns" or "value";

    internal sealed class KnownWords
    {
        private readonly DocWordCache _cache;

        // Types whose display strings are identifiers too, and with IsSource a source of known words. A display string
        // is built only when a word or compound is not found elsewhere.
        private readonly List<(ITypeSymbol Type, bool IsSource)> _types = new();
        private readonly List<string?> _displays = new();

        public KnownWords(DocWordCache cache) => _cache = cache;

        /// <summary>Filler stems for the symbol's kind and type ("method", "true"), on top of <see cref="WordTokenizer.IsFiller"/>.</summary>
        public HashSet<string> Fillers { get; } = new(StringComparer.Ordinal);

        /// <summary>The identifiers whose word stems and numbers the declaration supplies.</summary>
        public List<string> Sources { get; } = new();

        /// <summary>Identifiers a compound word in the prose may come from.</summary>
        public List<string> RawIdentifiers { get; } = new();

        public void AddType(ITypeSymbol type, bool isSource)
        {
            _types.Add((type, isSource));
            _displays.Add(null);
        }

        private string Display(int index) =>
            _displays[index] ??= _types[index].Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        public bool MatchesIdentifier(string compound)
        {
            if (MatchesAnyIdentifier(RawIdentifiers, compound))
                return true;

            for (var i = 0; i < _types.Count; i++)
            {
                if (Display(i).IndexOf(compound, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

        // A stem is a prefix of its lower-cased word, so a source holding the stem contains it, ignoring case (words
        // are ASCII). The substring test skips splitting the sources that cannot match.
        public bool Knows(string stem)
        {
            if (WordTokenizer.IsFiller(stem) || Fillers.Contains(stem))
                return true;

            foreach (var source in Sources)
            {
                if (HasStem(source, stem))
                    return true;
            }

            for (var i = 0; i < _types.Count; i++)
            {
                if (_types[i].IsSource && HasStem(Display(i), stem))
                    return true;
            }

            return false;
        }

        private bool HasStem(string source, string stem) =>
            source.IndexOf(stem, StringComparison.OrdinalIgnoreCase) >= 0 && Array.IndexOf(_cache.Words(source).Stems, stem) >= 0;

        private bool HasNumber(string source, string number) =>
            source.IndexOf(number, StringComparison.Ordinal) >= 0 && Array.IndexOf(_cache.Words(source).Numbers, number) >= 0;

        public bool KnowsNumber(string number)
        {
            foreach (var source in Sources)
            {
                if (HasNumber(source, number))
                    return true;
            }

            for (var i = 0; i < _types.Count; i++)
            {
                if (_types[i].IsSource && HasNumber(Display(i), number))
                    return true;
            }

            return false;
        }
    }

    private static bool IsRedundant(
        ISymbol symbol, string tag, string? documentedParamName, string content, Dictionary<string, KnownWords> cache, DocWordCache wordCache)
    {
        // <param name="x"><inheritdoc cref="..."/></param> and <include file="..."/> bring their text from elsewhere.
        if (content.IndexOf("<inheritdoc", StringComparison.Ordinal) >= 0 || content.IndexOf("<include", StringComparison.Ordinal) >= 0)
            return false;

        // Each regex runs only when the text holds the literal it needs ("///", "<", "/>").
        var strippedExterior = content.IndexOf("///", StringComparison.Ordinal) >= 0 ? Exterior.Replace(content, " ") : content;
        var hasTags = strippedExterior.IndexOf('<') >= 0;

        var proseWithoutRefs = (hasTags ? Tag.Replace(strippedExterior, " ") : strippedExterior).Replace("&lt;", "<").Replace("&gt;", ">");
        if (proseWithoutRefs.IndexOfAny(Symbols) >= 0)
            return false;

        var proseWithRefs = !hasTags
            ? strippedExterior
            : Tag.Replace(strippedExterior.IndexOf("/>", StringComparison.Ordinal) >= 0 ? Reference.Replace(strippedExterior, " $1 ") : strippedExterior, " ");

        if (tag is "returns" or "value" && TaskBoilerplate.IsMatch(proseWithRefs))
            return true;

        var parameters = GetParameters(symbol);
        var documentedParam = tag == "param"
            ? parameters.FirstOrDefault(p => p.Name == documentedParamName)
            : null;

        // A <see cref="..."/> targeting a distinct symbol is cross-reference documentation, not restatement.
        if (HasDistinctSeeReference(symbol, tag, documentedParam, strippedExterior))
            return false;

        var prose = WordTokenizer.NormalizeText(proseWithRefs);

        if (tag == "returns" && SelfReference.IsMatch(prose) && ReturnsReceiver(symbol))
            return false;

        // Route paths, fragments, and URLs carry concrete information that punctuation-stripping would lose.
        if (WordTokenizer.ContainsRouteOrUrl(prose))
            return false;

        var proseNoBoilerplate = StripBoilerplate(prose);

        var key = tag is "param" or "typeparam" ? tag + ":" + documentedParamName : tag;
        if (!cache.TryGetValue(key, out var words))
        {
            words = BuildKnownWords(symbol, tag, documentedParamName, documentedParam, parameters, wordCache);
            cache[key] = words;
        }

        // A concrete PascalCase/camelCase compound identifier not present in the declaration is novel info.
        foreach (var compound in WordTokenizer.CompoundIdentifiers(proseNoBoilerplate))
        {
            if (!words.MatchesIdentifier(compound))
                return false;
        }

        // Numeric literals in prose that do not appear in the declaration convey concrete constraints.
        foreach (var number in WordTokenizer.Numbers(proseNoBoilerplate))
        {
            if (!words.KnowsNumber(number))
                return false;
        }

        foreach (var word in WordTokenizer.Words(proseNoBoilerplate))
        {
            if (!words.Knows(WordTokenizer.Stem(word)))
                return false;
        }

        return true;
    }

    private static KnownWords BuildKnownWords(
        ISymbol symbol,
        string tag,
        string? documentedParamName,
        IParameterSymbol? documentedParam,
        ImmutableArray<IParameterSymbol> parameters,
        DocWordCache cache)
    {
        var words = new KnownWords(cache);
        var sources = words.Sources;
        var rawIdentifiers = words.RawIdentifiers;

        AddSymbolKindFiller(words.Fillers, symbol, tag);

        ITypeSymbol? effectiveType = null;
        switch (tag)
        {
            case "summary":
                AddRaw(rawIdentifiers, sources, symbol.Name);
                AddContainingType(rawIdentifiers, sources, symbol.ContainingType);
                foreach (var parameter in parameters)
                {
                    AddRaw(rawIdentifiers, sources, parameter.Name);
                    AddTypeName(words, parameter.Type, isSource: false);
                }

                effectiveType = GetMemberValueType(symbol);
                AddTypeName(words, effectiveType, isSource: false);
                break;

            case "param":
            case "typeparam":
                AddRaw(rawIdentifiers, sources, documentedParamName);
                effectiveType = documentedParam?.Type;
                AddTypeName(words, effectiveType, isSource: true);
                break;

            default:
                AddRaw(rawIdentifiers, sources, symbol.Name);
                effectiveType = GetMemberValueType(symbol);
                AddTypeName(words, effectiveType, isSource: true);
                break;
        }

        if (IsBoolLike(effectiveType))
            words.Fillers.UnionWith(WordTokenizer.BoolFillerWords);

        return words;
    }

    private static bool HasDistinctSeeReference(ISymbol symbol, string tag, IParameterSymbol? documentedParam, string content)
    {
        if (content.IndexOf("<see", StringComparison.Ordinal) < 0)
            return false;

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

    // A primary constructor (record, or C# 12 class and struct) is declared by the type declaration itself.
    private static ImmutableArray<IParameterSymbol> GetParameters(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method => method.Parameters,
        IPropertySymbol property => property.Parameters,
        INamedTypeSymbol type => type.InstanceConstructors
            .FirstOrDefault(c => !c.IsImplicitlyDeclared && c.Parameters.Length > 0
                && c.DeclaringSyntaxReferences.Any(r => type.DeclaringSyntaxReferences.Any(rr => rr.SyntaxTree == r.SyntaxTree && rr.Span == r.Span)))
            ?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty,
        _ => ImmutableArray<IParameterSymbol>.Empty,
    };

    /// <summary>
    /// A fluent method: it returns a type parameter, or a type its receiver (the containing type, or an extension
    /// method's <c>this</c> parameter) converts to.
    /// </summary>
    private static bool ReturnsReceiver(ISymbol symbol)
    {
        if (symbol is not IMethodSymbol { ReturnsVoid: false } method || IsBoolLike(method.ReturnType))
            return false;

        var returned = method.ReturnType;
        if (returned is ITypeParameterSymbol)
            return true;

        // A member of a C# 14 extension block, `extension(RestRequest request)`: Roslyn 4.8 shows the block only as an
        // unnamed type, so read the receiver's type name from the block's parameter.
        if (method.ContainingType is { Name.Length: 0 } block)
        {
            return block.DeclaringSyntaxReferences.Any(r =>
                r.GetSyntax() is TypeDeclarationSyntax { ParameterList.Parameters: { Count: 1 } parameters }
                && parameters[0].Type is { } receiverType
                && TypeName(receiverType) == returned.Name);
        }

        var receiver = method.IsExtensionMethod ? method.Parameters[0].Type : method.ContainingType;
        if (receiver is null)
            return false;

        bool Same(ITypeSymbol? type) =>
            type is not null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, returned.OriginalDefinition);

        for (var current = receiver; current is not null; current = current.BaseType)
        {
            if (Same(current))
                return true;
        }

        return receiver.AllInterfaces.Any(Same);
    }

    private static string? TypeName(TypeSyntax type) => type switch
    {
        NullableTypeSyntax nullable => TypeName(nullable.ElementType),
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => null,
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

        // The name test skips building a display string for every other generic type.
        if (type is INamedTypeSymbol named && named.TypeArguments.Length == 1
            && named.OriginalDefinition.Name is "Nullable" or "Task" or "ValueTask")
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

    private static void AddContainingType(List<string> rawIdentifiers, List<string> sources, INamedTypeSymbol? containing)
    {
        if (containing is null)
            return;

        AddRaw(rawIdentifiers, sources, containing.Name);
        if (containing.TypeKind == TypeKind.Interface && containing.Name.Length > 1 && containing.Name[0] == 'I' && char.IsUpper(containing.Name[1]))
            rawIdentifiers.Add(containing.Name.Substring(1));
    }

    /// <summary>Adds the type's name and display string as identifiers, and with <paramref name="isSource"/> its words as known words.</summary>
    private static void AddTypeName(KnownWords words, ITypeSymbol? type, bool isSource)
    {
        if (type is null)
            return;

        words.RawIdentifiers.Add(type.Name);
        words.AddType(type, isSource);
    }

    private static void AddRaw(List<string> rawIdentifiers, List<string> sources, string? identifier)
    {
        if (string.IsNullOrEmpty(identifier))
            return;

        rawIdentifiers.Add(identifier!);
        sources.Add(identifier!);
    }

    private static bool MatchesAnyIdentifier(List<string> rawIdentifiers, string compound)
    {
        foreach (var raw in rawIdentifiers)
        {
            if (raw.IndexOf(compound, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }

        return false;
    }
}
