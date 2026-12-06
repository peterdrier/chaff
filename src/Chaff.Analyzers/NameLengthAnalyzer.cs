using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NameLengthAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0007";

    public const int DefaultMaxMethodWords = 6;
    public const int DefaultMaxTestWords = 10;
    public const int MaxTestParts = 3;

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Method or test name is too long or joins actions with 'And'",
        messageFormat: "{0} name '{1}' {2}; keep names concise and focused on a single action or rule",
        category: "Chaff.Naming",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Ordinary methods should have at most 6 words (excluding Async) and no 'And'; test methods should have at most 10 words, at most 3 underscore-separated PascalCase parts, and no 'And' after the first part.");

    private static readonly ImmutableHashSet<string> TestAttributes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "FactAttribute",
        "TheoryAttribute",
        "TestAttribute",
        "TestCaseAttribute",
        "TestCaseSourceAttribute",
        "TestMethodAttribute");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (!IsOwnDeclaration(method))
            return;

        var location = method.Locations[0];
        var options = location.SourceTree is { } tree
            ? context.Options.AnalyzerConfigOptionsProvider.GetOptions(tree)
            : null;

        var isTest = IsTest(method);
        var problem = isTest
            ? TestProblem(method.Name, ReadLimit(options, "chaff_max_test_words", DefaultMaxTestWords))
            : MethodProblem(method.Name, ReadLimit(options, "chaff_max_method_words", DefaultMaxMethodWords));

        if (problem is null)
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            location,
            isTest ? "Test" : "Method",
            method.Name,
            problem));
    }

    private static int ReadLimit(AnalyzerConfigOptions? options, string key, int fallback)
    {
        if (options is not null
            && options.TryGetValue(key, out var raw)
            && int.TryParse(raw, out var value)
            && value > 0)
        {
            return value;
        }

        return fallback;
    }

    private static bool IsOwnDeclaration(IMethodSymbol method)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.IsImplicitlyDeclared || method.IsOverride
            || method.ContainingType is null || method.Locations.Length == 0 || !method.Locations[0].IsInSource)
            return false;

        if (method.DeclaredAccessibility == Accessibility.Public && InheritsFrom(method.ContainingType, "ControllerBase"))
            return false;

        foreach (var iface in method.ContainingType.AllInterfaces)
        {
            foreach (var member in iface.GetMembers(method.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(
                        method.ContainingType.FindImplementationForInterfaceMember(member), method))
                    return false;
            }
        }

        return true;
    }

    private static bool IsTest(IMethodSymbol method)
    {
        foreach (var attr in method.GetAttributes())
        {
            for (var current = attr.AttributeClass; current is not null; current = current.BaseType)
            {
                if (TestAttributes.Contains(current.Name))
                    return true;
            }
        }

        return false;
    }

    private static bool InheritsFrom(INamedTypeSymbol type, string baseName)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (string.Equals(current.Name, baseName, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string? MethodProblem(string name, int maxWords)
    {
        var words = Words(name);
        if (words.Count > 0 && string.Equals(words[words.Count - 1], "Async", StringComparison.Ordinal))
            words.RemoveAt(words.Count - 1);

        if (words.Count > maxWords)
            return $"has {words.Count} words (max {maxWords})";

        return words.Contains("And", StringComparer.Ordinal) ? "contains 'And'" : null;
    }

    private static string? TestProblem(string name, int maxWords)
    {
        var parts = name.Split('_');
        if (parts.Any(p => p.Length > 0 && char.IsLower(p[0])))
            return "has a lowercase sentence segment";

        if (parts.Length > MaxTestParts)
            return $"has {parts.Length} underscore parts (max {MaxTestParts})";

        var count = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var words = Words(parts[i]);
            if (i > 0 && words.Contains("And", StringComparer.Ordinal))
                return "contains 'And'";

            count += words.Count(w => !string.Equals(w, "Async", StringComparison.Ordinal));
        }

        return count > maxWords ? $"has {count} words (max {maxWords})" : null;
    }

    internal static List<string> Words(string name)
    {
        var words = new List<string>();
        var start = 0;
        for (var i = 0; i <= name.Length; i++)
        {
            if (i < name.Length && !(i > start && StartsWord(name, i)) && name[i] != '_')
                continue;

            if (i > start)
                words.Add(name.Substring(start, i - start));

            start = i < name.Length && name[i] == '_' ? i + 1 : i;
        }

        return words;
    }

    private static bool StartsWord(string name, int i)
    {
        char previous = name[i - 1], current = name[i];
        if (char.IsDigit(current))
            return !char.IsDigit(previous);
        if (char.IsDigit(previous))
            return true;
        if (!char.IsUpper(current))
            return false;

        return !char.IsUpper(previous) || (i + 1 < name.Length && char.IsLower(name[i + 1]));
    }
}
