using System;
using System.Collections.Concurrent;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Chaff;

/// <summary>
/// One compilation's memo of the pure work SLOP0001 and SLOP0002 repeat for every documented member: the word stems
/// of an identifier, and the doc text and elements of a base member.
/// </summary>
internal sealed class DocWordCache
{
    private readonly ConcurrentDictionary<string, IdentifierWords> _identifiers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<ISymbol, string> _docTexts = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<string, ILookup<string, string>> _docElements = new(StringComparer.Ordinal);

    public IdentifierWords Words(string identifier) => _identifiers.GetOrAdd(identifier, static id => new IdentifierWords(id));

    public string DocText(ISymbol definition, Func<ISymbol, string> compute) => _docTexts.GetOrAdd(definition, compute);

    public ILookup<string, string> DocElements(string text, Func<string, ILookup<string, string>> compute) =>
        _docElements.GetOrAdd(text, compute);

    /// <summary>The stems and numbers <see cref="WordTokenizer.AddStemmedWords"/> and <see cref="WordTokenizer.AddNumbers"/> add.</summary>
    internal sealed class IdentifierWords
    {
        public IdentifierWords(string identifier)
        {
            Stems = WordTokenizer.Words(identifier).Select(WordTokenizer.Stem).ToArray();
            Numbers = WordTokenizer.Numbers(identifier).ToArray();
        }

        public string[] Stems { get; }

        public string[] Numbers { get; }
    }
}
