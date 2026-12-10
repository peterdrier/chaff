using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

/// <summary>What an override or interface implementation could inherit with <c>&lt;inheritdoc /&gt;</c>.</summary>
internal static class InheritedDocs
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex Exterior = new(@"^\s*///", Options | RegexOptions.Multiline);
    private static readonly Regex AttributeValue = new(@"\w+\s*=\s*""([^""]*)""", Options);
    private static readonly Regex Tag = new("<[^>]*>", Options);
    private static readonly Regex Cref = new(@"\bcref\s*=\s*""([^""]*)""", Options);

    private static readonly string[] BoolWords = { WordTokenizer.Stem("true"), WordTokenizer.Stem("false") };

    /// <summary>The members <paramref name="symbol"/> overrides or implements; empty when it does neither.</summary>
    private static IReadOnlyList<ISymbol> Bases(ISymbol symbol)
    {
        var result = new List<ISymbol>();
        var overridden = symbol switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            IEventSymbol @event => @event.OverriddenEvent,
            _ => (ISymbol?)null,
        };
        if (overridden is not null)
            result.Add(overridden);

        var explicitImplementations = symbol switch
        {
            IMethodSymbol method => method.ExplicitInterfaceImplementations.Cast<ISymbol>(),
            IPropertySymbol property => property.ExplicitInterfaceImplementations.Cast<ISymbol>(),
            IEventSymbol @event => @event.ExplicitInterfaceImplementations.Cast<ISymbol>(),
            _ => Enumerable.Empty<ISymbol>(),
        };
        result.AddRange(explicitImplementations);

        if (symbol.ContainingType is { } type && symbol.Kind is SymbolKind.Method or SymbolKind.Property or SymbolKind.Event)
        {
            foreach (var member in type.AllInterfaces.SelectMany(i => i.GetMembers(symbol.Name)))
            {
                if (SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), symbol)
                    && !result.Contains(member, SymbolEqualityComparer.Default))
                    result.Add(member);
            }
        }

        return result;
    }

    /// <summary>The doc comment text of a member declared in source; empty when it has none.</summary>
    private static string Text(ISymbol symbol, CancellationToken ct)
    {
        var parts = new List<string>();
        foreach (var declaration in DocComments.Declarations(symbol.OriginalDefinition, ct))
        {
            if (DocComments.Find(declaration, ct) is { } block)
                parts.Add(block.Text);
        }

        return string.Join("\n", parts);
    }

    /// <summary>
    /// SLOP0002's full report condition for one doc block: no <c>&lt;inheritdoc</c>, a documented source base, and a
    /// block that only paraphrases it.
    /// </summary>
    public static bool Reports(ISymbol symbol, string block, DocWordCache cache, CancellationToken ct, out IReadOnlyList<string> baseTexts)
    {
        baseTexts = Array.Empty<string>();
        if (symbol.Kind is not (SymbolKind.Method or SymbolKind.Property or SymbolKind.Event)
            || block.Contains("<inheritdoc"))
            return false;

        var bases = Bases(symbol);
        if (bases.Count == 0 || bases.Any(b => !b.OriginalDefinition.Locations.Any(l => l.IsInSource)))
            return false;

        baseTexts = bases.Select(b => cache.DocText(b.OriginalDefinition, definition => Text(definition, ct))).ToList();
        if (baseTexts.All(string.IsNullOrWhiteSpace))
            return false;

        var elements = Elements(block).ToList();
        if (elements.Count == 0)
            return false;

        // Built once per call, not once per element and base element pair.
        var declaration = RedundantDocAnalyzer.DeclarationWords(symbol, cache);
        var baseWords = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> BaseWords(string baseRaw)
        {
            if (!baseWords.TryGetValue(baseRaw, out var words))
            {
                words = new HashSet<string>(StringComparer.Ordinal);
                AddWords(words, baseRaw);
                baseWords[baseRaw] = words;
            }

            return words;
        }

        return baseTexts.Any(text =>
        {
            var baseElements = cache.DocElements(text, t => Elements(t).ToLookup(element => element.Key, element => element.Text));
            return elements.All(element => baseElements[element.Key].Any(baseElement =>
                IsParaphraseOfBase(symbol, declaration, element.Text, Prose(element.Text), baseElement, BaseWords(baseElement))));
        });
    }

    private static IEnumerable<(string Key, string Text)> Elements(string block)
    {
        foreach (var doc in DocComments.Parse(block))
        {
            foreach (var element in doc.Content.OfType<XmlElementSyntax>())
            {
                if (element.ContainsDiagnostics || element.StartTag.Name.Prefix is not null)
                    continue;

                var tag = element.StartTag.Name.LocalName.ValueText;
                var name = element.StartTag.Attributes.OfType<XmlNameAttributeSyntax>()
                    .FirstOrDefault()?.Identifier.Identifier.ValueText;
                yield return (tag + ":" + name, Exterior.Replace(element.ToString(), " "));
            }
        }
    }

    /// <summary>
    /// True when the block says nothing its base does not: every word is filler, a word of the declaration (member,
    /// type and parameter names), or a word of the base docs; every number and every compound identifier appears in
    /// the base docs or the declaration; and every <c>cref</c> names the member itself or something the base docs name.
    /// An implementation doc that adds a fact ("Deletes only temporary entries", "resets on Clear") is documentation, not slop.
    /// </summary>
    private static bool IsParaphraseOfBase(
        ISymbol symbol, RedundantDocAnalyzer.KnownWords declaration, string content, string prose, string baseRaw, HashSet<string> baseWords)
    {
        foreach (Match cref in Cref.Matches(content))
        {
            var target = LastName(cref.Groups[1].Value);
            if (target.Length > 0
                && target != symbol.Name
                && target != symbol.ContainingType?.Name
                && baseRaw.IndexOf(target, StringComparison.Ordinal) < 0)
                return false;
        }

        foreach (var compound in WordTokenizer.CompoundIdentifiers(prose))
        {
            if (baseRaw.IndexOf(compound, StringComparison.OrdinalIgnoreCase) < 0
                && !RedundantDocAnalyzer.MatchesAnyIdentifier(declaration.RawIdentifiers, compound))
                return false;
        }

        foreach (var number in WordTokenizer.Numbers(prose))
        {
            if (!baseWords.Contains(number) && !declaration.KnowsNumber(number))
                return false;
        }

        foreach (var word in WordTokenizer.Words(prose))
        {
            var stem = WordTokenizer.Stem(word);
            if (baseWords.Contains(stem))
                continue;

            // "true for YAML" on a bool override narrows the base's contract: true/false are free only on a fresh doc.
            if (!declaration.Knows(stem) || BoolWords.Contains(stem))
                return false;
        }

        var baseProse = Prose(baseRaw);
        return PreservesOrder(WordTokenizer.Words(prose).Select(WordTokenizer.Stem),
                WordTokenizer.Words(baseProse).Select(WordTokenizer.Stem))
            && PreservesOrder(WordTokenizer.Numbers(prose), WordTokenizer.Numbers(baseProse));
    }

    private static string Prose(string content) =>
        RedundantDocAnalyzer.StripBoilerplate(WordTokenizer.NormalizeText(Tag.Replace(content, " ")));

    private static bool PreservesOrder(IEnumerable<string> words, IEnumerable<string> baseWords)
    {
        var sequence = baseWords.Where(word => word is not ("a" or "an" or "the")).ToList();
        var shared = new HashSet<string>(sequence, StringComparer.Ordinal);
        var index = 0;
        foreach (var word in words)
        {
            if (!shared.Contains(word))
                continue;

            while (index < sequence.Count && sequence[index] != word)
                index++;
            if (index == sequence.Count)
                return false;
            index++;
        }

        return true;
    }

    /// <summary>Replacing an identical summary from the sole source base preserves its text and the line count.</summary>
    public static bool IsCoveredByBase(string block, IReadOnlyList<string> baseTexts)
    {
        if (baseTexts.Count != 1
            || !string.Equals(block, baseTexts[0], StringComparison.Ordinal)
            || SourceText.From(block).Lines.Count != 1)
            return false;

        var doc = DocComments.Parse(block).FirstOrDefault();
        if (doc is null || doc.ContainsDiagnostics)
            return false;

        var elements = doc.Content.Where(node => node is not XmlTextSyntax text || !string.IsNullOrWhiteSpace(text.ToString())).ToList();
        return elements.Count == 1
            && elements[0] is XmlElementSyntax summary
            && summary.StartTag.Name.Prefix is null
            && summary.StartTag.Name.LocalName.ValueText == "summary"
            && summary.StartTag.Attributes.Count == 0
            && summary.Content.All(node => node is XmlTextSyntax)
            && !string.IsNullOrWhiteSpace(summary.Content.ToString());
    }

    /// <summary><c>M:Ns.Type.Method(System.Int32)</c> and <c>Type.Method{T}</c> both become <c>Method</c>.</summary>
    private static string LastName(string reference)
    {
        var value = reference.Trim();
        if (value.Length > 2 && value[1] == ':')
            value = value.Substring(2);
        var cut = value.IndexOfAny(new[] { '(', '{', '<', '`' });
        if (cut >= 0)
            value = value.Substring(0, cut);
        var dot = value.LastIndexOf('.');
        return dot >= 0 ? value.Substring(dot + 1) : value;
    }

    private static void AddWords(HashSet<string> target, string text)
    {
        // Keep attribute values (cref targets, param names) as words; drop the markup.
        var prose = Tag.Replace(AttributeValue.Replace(text, m => " " + m.Groups[1].Value + " "), " ");
        foreach (var word in WordTokenizer.Words(WordTokenizer.NormalizeText(prose)))
        {
            var stem = WordTokenizer.Stem(word);
            if (!WordTokenizer.IsFiller(stem))
                target.Add(stem);
        }

        foreach (var number in WordTokenizer.Numbers(prose))
            target.Add(number);
    }
}
