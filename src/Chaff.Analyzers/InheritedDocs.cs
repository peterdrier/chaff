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
    private static readonly Regex Cref = new(@"\bcref\s*=\s*""([^""]*)""", Options);
    private static readonly Regex NeverReplaced = new(@"<(remarks|exception|example)\b", Options);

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

    /// <summary>The doc comment text of a member declared in source; empty when it has none.</summary>
    public static string Text(ISymbol symbol, CancellationToken ct)
    {
        var parts = new List<string>();
        foreach (var declaration in DocComments.Declarations(symbol.OriginalDefinition, ct))
        {
            if (DocComments.Find(declaration, ct) is { } block)
                parts.Add(Exterior.Replace(block.Text, " "));
        }

        return string.Join(" ", parts);
    }

    /// <summary>
    /// The per-symbol half of SLOP0002's report condition: <paramref name="symbol"/> overrides or implements members
    /// that are all declared in source, and at least one of them is documented. A base in a referenced assembly is
    /// skipped: a command-line build cannot read its docs, and framework text (TagHelper.Order) rarely says what the
    /// implementation's own doc does.
    /// </summary>
    public static bool ShouldInherit(ISymbol symbol, CancellationToken ct, out IReadOnlyList<string> baseTexts)
    {
        baseTexts = Array.Empty<string>();
        var bases = Bases(symbol);
        if (bases.Count == 0 || bases.Any(b => !b.OriginalDefinition.Locations.Any(l => l.IsInSource)))
            return false;

        baseTexts = bases.Select(b => Text(b, ct)).ToList();
        return baseTexts.Any(t => t.Trim().Length > 0);
    }

    /// <summary>
    /// SLOP0002's full report condition for one doc block: no <c>&lt;inheritdoc</c>, a documented source base, and a
    /// block that only paraphrases it.
    /// </summary>
    public static bool Reports(ISymbol symbol, string block, CancellationToken ct, out IReadOnlyList<string> baseTexts)
    {
        baseTexts = Array.Empty<string>();
        return !block.Contains("<inheritdoc")
            && ShouldInherit(symbol, ct, out baseTexts)
            && IsParaphraseOfBase(symbol, block, baseTexts);
    }

    /// <summary>
    /// True when the block says nothing its base does not: every word is filler, a word of the declaration (member,
    /// type and parameter names), or a word of the base docs; every number and every compound identifier appears in
    /// the base docs or the declaration; and every <c>cref</c> names the member itself or something the base docs name.
    /// An implementation doc that adds a fact ("Deletes only temporary entries", "resets on Clear") is documentation, not slop.
    /// </summary>
    public static bool IsParaphraseOfBase(ISymbol symbol, string block, IReadOnlyList<string> baseTexts)
    {
        var baseRaw = string.Join(" ", baseTexts);
        var baseWords = new HashSet<string>(StringComparer.Ordinal);
        AddWords(baseWords, baseRaw);

        var declaration = RedundantDocAnalyzer.DeclarationWords(symbol);
        var content = Exterior.Replace(block, " ");

        foreach (Match cref in Cref.Matches(content))
        {
            var target = LastName(cref.Groups[1].Value);
            if (target.Length > 0
                && target != symbol.Name
                && target != symbol.ContainingType?.Name
                && baseRaw.IndexOf(target, StringComparison.Ordinal) < 0)
                return false;
        }

        var prose = RedundantDocAnalyzer.StripBoilerplate(WordTokenizer.NormalizeText(Tag.Replace(content, " ")));

        foreach (var compound in WordTokenizer.CompoundIdentifiers(prose))
        {
            if (baseRaw.IndexOf(compound, StringComparison.OrdinalIgnoreCase) < 0
                && !RedundantDocAnalyzer.MatchesAnyIdentifier(declaration.RawIdentifiers, compound))
                return false;
        }

        foreach (var number in WordTokenizer.Numbers(prose))
        {
            if (!baseWords.Contains(number) && !declaration.Numbers.Contains(number))
                return false;
        }

        foreach (var word in WordTokenizer.Words(prose))
        {
            var stem = WordTokenizer.Stem(word);
            if (!baseWords.Contains(stem) && !declaration.Known.Contains(stem))
                return false;
        }

        return true;
    }

    /// <summary>
    /// True when replacing <paramref name="block"/> with <c>&lt;inheritdoc /&gt;</c> loses nothing. Each element either
    /// restates the declaration (SLOP0001), or uses only words the base's matching element has (same tag, same
    /// name or cref). Nothing else (a plain comment, a directive, stray text) may sit in the block.
    /// </summary>
    public static bool IsCoveredByBase(ISymbol symbol, string block, IReadOnlyList<string> baseTexts)
    {
        // A remarks, exception or example block is never replaced, even when its words are all in the base.
        if (baseTexts.Count == 0 || NeverReplaced.IsMatch(block))
            return false;

        var baseElements = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var text in baseTexts)
        {
            foreach (var (key, body) in Elements(text))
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
        return name.Success ? tag + ":" + LastName(name.Groups[2].Value) : tag;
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
            if (!WordTokenizer.BaseFillerWords.Contains(stem))
                target.Add(stem);
        }

        foreach (var number in WordTokenizer.Numbers(prose))
            target.Add(number);
    }
}
