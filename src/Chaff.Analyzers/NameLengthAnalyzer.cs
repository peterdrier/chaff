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
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "Ordinary methods should have at most 6 words (excluding Async) and no 'And' followed by a verb (LogAndVeto, not GetDateAndTime); " +
            "test methods should have at most 10 words after the first underscore segment (the method under test), at most 3 underscore-separated PascalCase parts, and no 'And' after the first part.");

    // Closed list: 'And' joins two actions only when an action verb follows it.
    private static readonly ImmutableHashSet<string> Verbs = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Get", "Set", "Create", "Add", "Save", "Update", "Delete", "Send", "Log", "Validate", "Map", "Mark", "Store",
        "Filter", "Load", "Build", "Write", "Apply", "Remove", "Check", "Veto", "Publish", "Process", "Calculate",
        "Read", "Insert", "Fetch", "Find", "Notify", "Flush", "Clear", "Reset", "Return", "Throw", "Run", "Execute",
        "Start", "Stop", "Close", "Open", "Parse", "Convert", "Format", "Register", "Commit", "Retry", "Wait", "Merge",
        "Sort", "Persist", "Dispatch", "Emit", "Raise", "Handle", "Assign", "Attach", "Detach", "Initialize", "Refresh",
        "Reload", "Sync", "Upload", "Download", "Import", "Export", "Generate", "Render", "Verify", "Ensure", "Cancel",
        "Approve", "Reject", "Submit", "Enqueue", "Dequeue", "Invoke", "Compute", "Configure", "Dispose", "Release",
        "Acquire", "Replace", "Append", "Collect", "Schedule", "Notify", "Queue", "Wrap", "Unwrap", "Encrypt", "Decrypt",
        "Serialize", "Deserialize", "Compress", "Decompress", "Hash", "Sign", "Resolve", "Refund", "Charge", "Pay");

    private static readonly ImmutableHashSet<string> BaselineFileNames = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "ChaffNameBaseline.txt",
        "NameBaseline.txt");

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
        context.RegisterCompilationStartAction(start =>
        {
            var baseline = ReadBaseline(start.Options.AdditionalFiles, start.CancellationToken);
            start.RegisterSymbolAction(c => AnalyzeMethod(c, baseline), SymbolKind.Method);
        });
    }

    /// <summary>
    /// Names already accepted as debt, one fully qualified <c>Namespace.Type.Method</c> per line, <c>#</c> for comments.
    /// Read from an AdditionalFile named <c>ChaffNameBaseline.txt</c>, or <c>NameBaseline.txt</c> (the same format Humans' HUM0042/43 use).
    /// </summary>
    private static HashSet<string> ReadBaseline(ImmutableArray<AdditionalText> files, System.Threading.CancellationToken ct)
    {
        var entries = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var fileName = System.IO.Path.GetFileName(file.Path);
            if (!BaselineFileNames.Contains(fileName) || file.GetText(ct) is not { } text)
                continue;

            foreach (var line in text.Lines)
            {
                var value = line.ToString().Trim();
                if (value.Length > 0 && value[0] != '#')
                    entries.Add(value);
            }
        }

        return entries;
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context, HashSet<string> baseline)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (!IsOwnDeclaration(method))
            return;

        if (baseline.Count > 0 && baseline.Contains(method.ContainingType.ToDisplayString() + "." + method.Name))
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

        for (var i = 0; i + 1 < words.Count; i++)
        {
            if (string.Equals(words[i], "And", StringComparison.Ordinal) && Verbs.Contains(words[i + 1]))
                return $"joins two actions with 'And{words[i + 1]}'";
        }

        // An 'And' joining two nouns (GetRetailChannelAndSalesPointId) is a connector, like 'Async': not a word of budget.
        var count = words.Count(w => !string.Equals(w, "And", StringComparison.Ordinal));
        return count > maxWords ? $"has {count} words (max {maxWords})" : null;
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

            // By the Method_Scenario_Expected convention the first segment names the method under test.
            if (i > 0 || parts.Length == 1)
                count += words.Count(w => !string.Equals(w, "Async", StringComparison.Ordinal));
        }

        if (count <= maxWords)
            return null;

        return parts.Length > 1
            ? $"has {count} words after the method-under-test segment (max {maxWords})"
            : $"has {count} words (max {maxWords})";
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
