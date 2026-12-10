using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;

namespace Chaff;

internal static class WordTokenizer
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex Possessive = new(@"(?<=[A-Za-z])'s\b", Options);
    private static readonly Regex WordPattern = new("[A-Z]+(?![a-z])|[A-Z]?[a-z]+", Options);
    private static readonly Regex NumberPattern = new(@"\b\d+\b", Options);
    private static readonly Regex CompoundIdentifierPattern = new(@"\b(?:[A-Za-z][a-z0-9]*[A-Z][A-Za-z0-9]*|[A-Z]{2,}[a-z][A-Za-z0-9]*)\b", Options);
    private static readonly Regex RouteOrUrlPattern = new(@"https?://\S+|(?:^|[\s(`""'\[])/[A-Za-z0-9_{}~-]+|(?:^|[^&])#[A-Za-z0-9_-]+", Options | RegexOptions.IgnoreCase);

    private static readonly char[] RouteOrUrlChars = { '/', '#' };

    private static readonly HashSet<string> BaseFillerWords = new(new[]
    {
        "a", "an", "the", "this", "that", "of", "for", "to", "in", "on", "by", "with", "from", "as", "at",
        "and", "is", "are", "be", "was", "it", "its", "which", "whether", "indicating",
        "get", "set", "return", "represent", "initialize", "create",
        "used", "given", "specified",
    }.Select(Stem), StringComparer.Ordinal);

    public static readonly ImmutableHashSet<string> BoolFillerWords = ImmutableHashSet.CreateRange(new[]
    {
        "true", "false", "if", "else", "otherwise",
    }.Select(Stem));

    /// <summary>True for the stem of a word every doc or comment may use without saying anything.</summary>
    public static bool IsFiller(string stem) => BaseFillerWords.Contains(stem);

    public static string NormalizeText(string text)
    {
        var normalized = text.Replace('\u2019', '\'').Replace('\u2018', '\'');
        return normalized.IndexOf("'s", StringComparison.Ordinal) >= 0 ? Possessive.Replace(normalized, "") : normalized;
    }

    // Every alternative of the pattern holds a '/' or a '#'.
    public static bool ContainsRouteOrUrl(string text) => text.IndexOfAny(RouteOrUrlChars) >= 0 && RouteOrUrlPattern.IsMatch(text);

    public static IEnumerable<string> Words(string text)
    {
        foreach (Match match in WordPattern.Matches(text))
            yield return match.Value;
    }

    public static IEnumerable<string> Numbers(string text)
    {
        foreach (Match match in NumberPattern.Matches(text))
            yield return match.Value;
    }

    public static IEnumerable<string> CompoundIdentifiers(string text)
    {
        foreach (Match match in CompoundIdentifierPattern.Matches(text))
            yield return match.Value;
    }

    public static void AddStemmedWords(HashSet<string> target, string? identifier)
    {
        if (string.IsNullOrEmpty(identifier))
            return;

        foreach (var word in Words(identifier!))
            target.Add(Stem(word));
    }

    public static void AddNumbers(HashSet<string> target, string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        foreach (var number in Numbers(text!))
            target.Add(number);
    }

    // Crude on purpose: "Gets"/"get", "handled"/"handle", "representing"/"represents" must compare equal.
    public static string Stem(string word)
    {
        word = word.ToLowerInvariant();
        if (word.Length > 5 && word.EndsWith("ing", StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 3);
        else if (word.Length > 4 && word.EndsWith("ed", StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 2);
        else if (word.Length > 4 && word.EndsWith("es", StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 2);
        else if (word.Length > 3 && word.EndsWith("s", StringComparison.Ordinal))
            word = word.Substring(0, word.Length - 1);

        return word.Length > 3 && word.EndsWith("e", StringComparison.Ordinal) ? word.Substring(0, word.Length - 1) : word;
    }
}
