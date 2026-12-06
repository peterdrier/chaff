using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InlineStyleAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0015";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Inline style attribute in Razor markup",
        messageFormat: "Inline style sets {0}; move it to a stylesheet class, or pass a dynamic value through a custom property",
        category: "Chaff.Markup",
        defaultSeverity: DiagnosticSeverity.Info,
        // Off by default: some views (HTML email, generated reports) need inline styles.
        isEnabledByDefault: false,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A style=\"...\" attribute in a .cshtml file that sets a real CSS property. Custom properties (--name) and " +
            "values Razor builds at runtime are not flagged. Disabled by default; there is no fix.");

    // Stands in for a Razor expression, so its text cannot be read as CSS.
    private const char Masked = '\u0001';

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterAdditionalFileAction(AnalyzeFile);
    }

    private static void AnalyzeFile(AdditionalFileAnalysisContext context)
    {
        var path = context.AdditionalFile.Path;
        if (!path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
            return;

        var text = context.AdditionalFile.GetText(context.CancellationToken);
        if (text is null)
            return;

        var source = text.ToString();
        if (source.IndexOf("style", StringComparison.OrdinalIgnoreCase) < 0)
            return;

        foreach (var (span, properties) in FindInlineStyles(source))
        {
            var location = Location.Create(path, span, text.Lines.GetLinePositionSpan(span));
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, properties));
        }
    }

    /// <summary>Each <c>style</c> attribute that sets a real CSS property, with those property names quoted for the message.</summary>
    private static List<(TextSpan Span, string Properties)> FindInlineStyles(string source)
    {
        var findings = new List<(TextSpan, string)>();
        var i = 0;
        while (i < source.Length)
        {
            if (StartsWith(source, i, "@*"))
            {
                i = SkipPast(source, i + 2, "*@");
                continue;
            }

            if (StartsWith(source, i, "<!--"))
            {
                i = SkipPast(source, i + 4, "-->");
                continue;
            }

            if (source[i] == '<' && i + 1 < source.Length && IsAsciiLetter(source[i + 1]))
            {
                var found = findings.Count;
                var (name, end, selfClosing) = ParseStartTag(source, i, findings);
                if (end < 0)
                {
                    findings.RemoveRange(found, findings.Count - found);
                    i++;
                    continue;
                }

                i = end;
                if (!selfClosing && (name.Equals("script", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("style", StringComparison.OrdinalIgnoreCase)))
                    i = SkipPastIgnoreCase(source, i, "</" + name);

                continue;
            }

            i++;
        }

        return findings;
    }

    private static readonly (string, int, bool) NotATag = (string.Empty, -1, false);

    /// <summary>
    /// Reads the start tag at <paramref name="start"/>, adding its inline styles to <paramref name="findings"/>. End is the
    /// index just past the closing <c>&gt;</c>, or -1 when this is not a tag Chaff can read.
    /// </summary>
    private static (string Name, int End, bool SelfClosing) ParseStartTag(string source, int start, List<(TextSpan, string)> findings)
    {
        var i = start + 1;
        while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] is ':' or '.' or '_' or '-'))
            i++;

        var name = source.Substring(start + 1, i - start - 1);
        if (i >= source.Length || !(char.IsWhiteSpace(source[i]) || source[i] is '>' or '/'))
            return NotATag;

        while (i < source.Length)
        {
            var c = source[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '>')
                return (name, i + 1, false);

            if (c == '/')
            {
                if (i + 1 < source.Length && source[i + 1] == '>')
                    return (name, i + 2, true);
                i++;
                continue;
            }

            if (c == '@')
            {
                i = SkipRazor(source, i);
                if (i < 0)
                    return NotATag;
                continue;
            }

            if (c is '"' or '\'' or '=' or '<')
                return NotATag;

            var nameStart = i;
            while (i < source.Length && !char.IsWhiteSpace(source[i]) && source[i] is not ('=' or '>' or '/' or '"' or '\'' or '<'))
                i++;

            var attributeName = source.Substring(nameStart, i - nameStart);
            var afterName = SkipWhitespace(source, i);
            if (afterName >= source.Length || source[afterName] != '=')
                continue;

            var valueStart = SkipWhitespace(source, afterName + 1);
            if (valueStart >= source.Length)
                return NotATag;

            int valueEnd;
            string? masked;
            if (source[valueStart] is '"' or '\'')
            {
                (valueEnd, masked) = ReadQuotedValue(source, valueStart);
                if (valueEnd < 0)
                    return NotATag;
            }
            else
            {
                valueEnd = valueStart;
                while (valueEnd < source.Length && !char.IsWhiteSpace(source[valueEnd]) && source[valueEnd] != '>')
                    valueEnd++;
                masked = source.IndexOf('@', valueStart, valueEnd - valueStart) >= 0
                    ? null
                    : source.Substring(valueStart, valueEnd - valueStart);
            }

            if (masked is not null && attributeName.Equals("style", StringComparison.OrdinalIgnoreCase))
            {
                var properties = RealProperties(masked);
                if (properties.Count > 0)
                    findings.Add((TextSpan.FromBounds(nameStart, valueEnd), "'" + string.Join("', '", properties) + "'"));
            }

            i = valueEnd;
        }

        return NotATag;
    }

    /// <summary>
    /// Reads a quoted attribute value. Returns the index just past the closing quote and the value with each Razor
    /// expression replaced by <see cref="Masked"/>, or -1 when the value does not close.
    /// </summary>
    private static (int End, string? Masked) ReadQuotedValue(string source, int openQuote)
    {
        var quote = source[openQuote];
        var value = new StringBuilder();
        var i = openQuote + 1;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == quote)
                return (i + 1, value.ToString());

            if (c == '@')
            {
                if (i + 1 < source.Length && source[i + 1] == '@')
                {
                    value.Append('@');
                    i += 2;
                    continue;
                }

                var end = SkipRazor(source, i);
                if (end < 0)
                    return (-1, null);
                value.Append(Masked);
                i = end;
                continue;
            }

            value.Append(c);
            i++;
        }

        return (-1, null);
    }

    /// <summary>
    /// Skips a Razor transition at <paramref name="at"/> (<c>@*comment*@</c>, <c>@(expr)</c>, <c>@{ code }</c> or an
    /// implicit expression such as <c>@Model.Items[0].Name</c>). Returns the index after it, or -1 when it does not close.
    /// </summary>
    private static int SkipRazor(string source, int at)
    {
        var i = at + 1;
        if (i >= source.Length)
            return i;

        if (source[i] == '*')
        {
            var end = source.IndexOf("*@", i + 1, StringComparison.Ordinal);
            return end < 0 ? -1 : end + 2;
        }

        if (source[i] is '(' or '{')
            return SkipBalanced(source, i);

        if (!IsIdentifierStart(source[i]))
            return i;

        while (true)
        {
            while (i < source.Length && IsIdentifierPart(source[i]))
                i++;

            if (i >= source.Length)
                return i;

            if (source[i] is '(' or '[')
            {
                i = SkipBalanced(source, i);
                if (i < 0)
                    return -1;
                continue;
            }

            if (source[i] == '.' && i + 1 < source.Length && IsIdentifierStart(source[i + 1]))
            {
                i++;
                continue;
            }

            if (StartsWith(source, i, "?.") && i + 2 < source.Length && IsIdentifierStart(source[i + 2]))
            {
                i += 2;
                continue;
            }

            return i;
        }
    }

    /// <summary>Skips a bracketed C# expression starting at an opening bracket, stepping over string and char literals.</summary>
    private static int SkipBalanced(string source, int open)
    {
        var depth = 0;
        var i = open;
        while (i < source.Length)
        {
            var c = source[i];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
                if (depth == 0)
                    return i + 1;
            }
            else if (c is '"' or '\'')
            {
                var verbatim = c == '"' && i > 0 && source[i - 1] == '@';
                i++;
                while (i < source.Length && source[i] != c)
                {
                    if (source[i] == '\\' && !verbatim)
                        i++;
                    i++;
                }

                if (i >= source.Length)
                    return -1;
            }

            i++;
        }

        return -1;
    }

    /// <summary>The non-custom properties a style value declares, read only where Razor does not build the name.</summary>
    private static List<string> RealProperties(string value)
    {
        var properties = new List<string>();
        foreach (var declaration in StripCssComments(value).Split(';'))
        {
            var colon = declaration.IndexOf(':');
            if (colon < 0)
                continue;

            var property = declaration.Substring(0, colon).Trim();
            if (IsCssPropertyName(property) && !properties.Contains(property))
                properties.Add(property);
        }

        return properties;
    }

    /// <summary>A plain CSS property name such as <c>font-size</c> or <c>-webkit-box-shadow</c>; custom properties (<c>--x</c>) excluded.</summary>
    private static bool IsCssPropertyName(string name)
    {
        var i = name.Length > 0 && name[0] == '-' ? 1 : 0;
        if (i >= name.Length || !IsAsciiLetter(name[i]))
            return false;

        for (; i < name.Length; i++)
        {
            if (!IsAsciiLetter(name[i]) && !(name[i] >= '0' && name[i] <= '9') && name[i] != '-')
                return false;
        }

        return true;
    }

    private static string StripCssComments(string value)
    {
        var start = value.IndexOf("/*", StringComparison.Ordinal);
        if (start < 0)
            return value;

        var result = new StringBuilder();
        var i = 0;
        while (start >= 0)
        {
            result.Append(value, i, start - i);
            var end = value.IndexOf("*/", start + 2, StringComparison.Ordinal);
            i = end < 0 ? value.Length : end + 2;
            start = i < value.Length ? value.IndexOf("/*", i, StringComparison.Ordinal) : -1;
        }

        return result.Append(value, i, value.Length - i).ToString();
    }

    private static int SkipWhitespace(string source, int i)
    {
        while (i < source.Length && char.IsWhiteSpace(source[i]))
            i++;
        return i;
    }

    private static int SkipPast(string source, int from, string marker)
    {
        var end = source.IndexOf(marker, from, StringComparison.Ordinal);
        return end < 0 ? source.Length : end + marker.Length;
    }

    private static int SkipPastIgnoreCase(string source, int from, string marker)
    {
        var end = source.IndexOf(marker, from, StringComparison.OrdinalIgnoreCase);
        return end < 0 ? source.Length : end + marker.Length;
    }

    private static bool StartsWith(string source, int at, string value) =>
        string.CompareOrdinal(source, at, value, 0, value.Length) == 0;

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
