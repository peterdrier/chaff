using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Chaff;

/// <summary>What an override or interface implementation could inherit with <c>&lt;inheritdoc /&gt;</c>.</summary>
internal static class InheritedDocs
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex PairedElement = new(@"<(\w+)\b([^>]*?)>(.*?)</\1>", Options | RegexOptions.Singleline);
    private static readonly Regex EmptyElement = new(@"<(\w+)\b([^>]*?)/>", Options);
    private static readonly Regex Exterior = new(@"^\s*///", Options | RegexOptions.Multiline);
    private static readonly Regex AttributeValue = new(@"\w+\s*=\s*""([^""]*)""", Options);
    private static readonly Regex Tag = new("<[^>]*>", Options);
    private static readonly Regex NameOrCref = new(@"\b(name|cref)\s*=\s*""([^""]*)""", Options);
    private static readonly Regex MemberWrapper = new(@"^\s*<member\b[^>]*>|</member>\s*$", Options);

    /// <summary>The members <paramref name="symbol"/> overrides or implements; empty when it does neither.</summary>
    public static IReadOnlyList<ISymbol> Bases(ISymbol symbol)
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

    /// <summary>
    /// The documentation text of <paramref name="symbol"/>, from source or from metadata. Empty when it has none,
    /// and null when that cannot be known: the host did not load XML docs for referenced assemblies.
    /// A command-line build (csc) never loads them; the IDE and <c>dotnet format</c> do.
    /// </summary>
    public static string? Text(ISymbol symbol, Compilation compilation, CancellationToken ct)
    {
        var symbolForDocs = symbol.OriginalDefinition;
        if (symbolForDocs.Locations.Any(l => l.IsInSource))
        {
            var parts = new List<string>();
            foreach (var declaration in DocComments.Declarations(symbolForDocs, ct))
            {
                if (DocComments.Find(declaration, ct) is { } block)
                    parts.Add(Exterior.Replace(block.Text, " "));
            }

            return string.Join("\n", parts);
        }

        var xml = symbolForDocs.GetDocumentationCommentXml(cancellationToken: ct) ?? "";
        if (xml.Trim().Length > 0)
            return MemberWrapper.Replace(xml.Trim(), "");

        return MetadataDocsAvailable(compilation, ct) ? "" : null;
    }

    /// <summary>Probe: are XML docs loaded for metadata at all? <see cref="object.ToString"/> is documented in every reference pack.</summary>
    private static bool MetadataDocsAvailable(Compilation compilation, CancellationToken ct)
    {
        var toString = compilation.GetSpecialType(SpecialType.System_Object).GetMembers(nameof(ToString)).FirstOrDefault();
        return toString is not null && (toString.GetDocumentationCommentXml(cancellationToken: ct) ?? "").Trim().Length > 0;
    }

    /// <summary>
    /// SLOP0002's report condition: an override or implementation whose own doc block has no <c>&lt;inheritdoc</c>,
    /// and whose base is documented (or its docs cannot be loaded here). Inheriting from an undocumented base,
    /// such as a package that ships no XML docs, would replace real text with nothing.
    /// </summary>
    public static bool ShouldInherit(ISymbol symbol, Compilation compilation, CancellationToken ct, out IReadOnlyList<string?> baseTexts)
    {
        baseTexts = Array.Empty<string?>();
        var bases = Bases(symbol);
        if (bases.Count == 0)
            return false;

        baseTexts = bases.Select(b => Text(b, compilation, ct)).ToList();
        return baseTexts.Any(t => t is null || t.Trim().Length > 0);
    }

    /// <summary>
    /// True when replacing <paramref name="block"/> with <c>&lt;inheritdoc /&gt;</c> loses nothing. Each element either
    /// restates the declaration (SLOP0001), or uses only words the base's matching element has (same tag, same
    /// name or cref). Nothing else (a plain comment, a directive, stray text) may sit in the block.
    /// </summary>
    public static bool IsCoveredByBase(ISymbol symbol, string block, IReadOnlyList<string?> baseTexts)
    {
        if (baseTexts.Count == 0 || baseTexts.Any(t => t is null))
            return false;

        var baseElements = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var text in baseTexts)
        {
            foreach (var (key, body) in Elements(text!))
            {
                if (!baseElements.TryGetValue(key, out var words))
                    baseElements[key] = words = new HashSet<string>(StringComparer.Ordinal);
                AddWords(words, body);
            }
        }

        var content = Exterior.Replace(block, " ");
        foreach (Match element in PairedElement.Matches(content))
        {
            var tag = element.Groups[1].Value;
            if (RedundantDocAnalyzer.IsJudgedTag(tag)
                && RedundantDocAnalyzer.IsRedundant(symbol, tag, element.Groups[2].Value, element.Groups[3].Value))
                continue;

            if (!baseElements.TryGetValue(Key(tag, element.Groups[2].Value), out var baseWords))
                return false;

            var words = new HashSet<string>(StringComparer.Ordinal);
            AddWords(words, element.Groups[3].Value);
            if (!words.All(baseWords.Contains))
                return false;
        }

        foreach (Match element in EmptyElement.Matches(PairedElement.Replace(content, " ")))
        {
            if (!baseElements.ContainsKey(Key(element.Groups[1].Value, element.Groups[2].Value)))
                return false;
        }

        var rest = EmptyElement.Replace(PairedElement.Replace(content, " "), " ");
        return rest.Trim().Length == 0;
    }

    private static IEnumerable<(string Key, string Body)> Elements(string text)
    {
        var content = Exterior.Replace(text, " ");
        foreach (Match element in PairedElement.Matches(content))
            yield return (Key(element.Groups[1].Value, element.Groups[2].Value), element.Groups[3].Value);
        foreach (Match element in EmptyElement.Matches(PairedElement.Replace(content, " ")))
            yield return (Key(element.Groups[1].Value, element.Groups[2].Value), "");
    }

    /// <summary>`param:id`, `exception:InvalidOperationException`, `summary`: crefs reduced to their last name, so source and metadata agree.</summary>
    private static string Key(string tag, string attributes)
    {
        var name = NameOrCref.Match(attributes);
        if (!name.Success)
            return tag;

        var value = name.Groups[2].Value.Trim();
        if (value.Length > 2 && value[1] == ':')
            value = value.Substring(2);
        var cut = value.IndexOfAny(new[] { '(', '{', '<', '`' });
        if (cut >= 0)
            value = value.Substring(0, cut);
        var dot = value.LastIndexOf('.');
        return tag + ":" + (dot >= 0 ? value.Substring(dot + 1) : value);
    }

    private static void AddWords(HashSet<string> target, string text)
    {
        // Keep attribute values (cref targets, param names) as words; drop the markup.
        var prose = Tag.Replace(AttributeValue.Replace(text, m => " " + m.Groups[1].Value + " "), " ");
        foreach (var word in WordTokenizer.Words(WordTokenizer.NormalizeText(prose)))
        {
            var stem = WordTokenizer.Stem(word);
            if (!WordTokenizer.BaseFillerWords.Contains(stem))
                target.Add(stem);
        }

        foreach (var number in WordTokenizer.Numbers(prose))
            target.Add(number);
    }
}
