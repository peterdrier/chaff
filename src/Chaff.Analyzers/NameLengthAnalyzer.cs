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

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Method or test name is too long or joins actions with 'And'",
        messageFormat: "{0} name '{1}' {2}; name one behaviour, and split it if it does two. Rewording or abbreviating is not a fix.",
        category: "Chaff.Naming",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "Ordinary methods should have at most 6 words (excluding Async) and no 'And' followed by a verb (LogAndVeto, not GetDateAndTime); " +
            "test methods should have at most 10 words, not counting the method under test in a Method_Scenario_Expected name, and no 'And' followed by a verb.");

    // Closed list: 'And' joins two actions only when an action verb follows it.
    private static readonly ImmutableHashSet<string> Verbs = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Get", "Set", "Create", "Add", "Save", "Update", "Delete", "Send", "Log", "Validate", "Map", "Mark", "Store",
        "Filter", "Load", "Build", "Write", "Apply", "Remove", "Check", "Veto", "Publish", "Process", "Calculate",
        "Read", "Insert", "Fetch", "Find", "Notify", "Flush", "Clear", "Reset", "Return", "Throw", "Run", "Execute",
        "Start", "Stop", "Close", "Open", "Parse", "Convert", "Format", "Register", "Commit", "Wait", "Merge",
        "Sort", "Persist", "Dispatch", "Emit", "Raise", "Handle", "Assign", "Attach", "Detach", "Initialize", "Refresh",
        "Reload", "Sync", "Upload", "Download", "Import", "Export", "Generate", "Render", "Verify", "Ensure", "Cancel",
        "Approve", "Reject", "Submit", "Enqueue", "Dequeue", "Invoke", "Compute", "Configure", "Dispose", "Release",
        "Acquire", "Replace", "Append", "Collect", "Schedule", "Queue", "Wrap", "Unwrap", "Encrypt", "Decrypt",
        "Serialize", "Deserialize", "Compress", "Decompress", "Hash", "Sign", "Resolve", "Refund", "Charge", "Pay");

    private static readonly ImmutableHashSet<string> ThirdPersonVerbs = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "Returns", "Throws", "Saves", "Calls", "Updates", "Creates", "Sets", "Sends", "Logs", "Clears", "Adds",
        "Removes", "Deletes", "Writes", "Reads", "Checks", "Fails", "Skips", "Ignores", "Uses", "Applies", "Handles",
        "Parses", "Converts", "Formats", "Publishes", "Emits", "Raises", "Validates", "Verifies", "Ensures", "Cancels");

    // Test names read as sentences (Load_Valid_ReturnsAndLogs, saves_and_returns_id): any case, and third-person forms.
    private static readonly ImmutableHashSet<string> TestVerbs =
        Verbs.Concat(ThirdPersonVerbs).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);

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
        if (!IsDeclaredInSource(method))
            return;

        var location = method.Locations[0];
        var options = location.SourceTree is { } tree
            ? context.Options.AnalyzerConfigOptionsProvider.GetOptions(tree)
            : null;

        var isTest = IsTest(method);
        var problem = isTest
            ? TestProblem(method.Name, ReadLimit(options, "chaff_max_test_words", DefaultMaxTestWords))
            : MethodProblem(method.Name, ReadLimit(options, "chaff_max_method_words", DefaultMaxMethodWords));

        // Most names pass: judge the name before the base type and interface map scans.
        if (problem is null || !IsOwnDeclaration(method))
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

    private static bool IsDeclaredInSource(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Ordinary && !method.IsImplicitlyDeclared && !method.IsOverride
        && method.Locations.Length > 0 && method.Locations[0].IsInSource;

    /// <summary>Not a controller action or an interface implementation: names the method's own author chose.</summary>
    private static bool IsOwnDeclaration(IMethodSymbol method)
    {
        if (method.ContainingType is not { } type)
            return false;

        if (method.DeclaredAccessibility == Accessibility.Public && InheritsFrom(type, "ControllerBase"))
            return false;

        foreach (var iface in type.AllInterfaces)
        {
            foreach (var member in iface.GetMembers(method.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), method))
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
        // In Method_Scenario_Expected the first segment names the method under test: not the test's own wording.
        // Any other shape (snake_case, a lowercase sentence, four or more parts) is one sequence of words.
        var parts = name.Split('_');
        var skipsMethodUnderTest = parts.Length is 2 or 3 && parts.All(p => p.Length > 0 && char.IsUpper(p[0]));
        var words = Words(skipsMethodUnderTest ? name.Substring(parts[0].Length + 1) : name);

        // 'And' is judged after the first segment, which names the method or the subject under test. A name without
        // underscores is all one sentence, but nouns double as verbs there ("PortAndHash"): the word after 'And' must be
        // third-person ("AndSends"), or the name must itself open with a verb (LoadAndSave).
        var sentence = parts.Length > 1 ? Words(name.Substring(parts[0].Length + 1)) : words;
        var baseVerbCounts = parts.Length > 1 || (words.Count > 0 && TestVerbs.Contains(words[0]));
        for (var i = 0; i + 1 < sentence.Count; i++)
        {
            if (string.Equals(sentence[i], "And", StringComparison.OrdinalIgnoreCase)
                && (baseVerbCounts ? TestVerbs : ThirdPersonVerbs).Contains(sentence[i + 1]))
                return $"joins two actions with '{sentence[i]}{(char.IsUpper(sentence[i][0]) ? "" : "_")}{sentence[i + 1]}'";
        }

        var count = words.Count(w => !string.Equals(w, "Async", StringComparison.Ordinal)
            && !string.Equals(w, "And", StringComparison.OrdinalIgnoreCase));
        if (count <= maxWords)
            return null;

        return skipsMethodUnderTest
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
