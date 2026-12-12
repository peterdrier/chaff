using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Chaff.Tests;

// An IDE runs analyzers on every keystroke, so they see truncated, half-typed and unresolved code far more
// often than code that compiles. This feeds every analyzer, and the SLOP0002 fix, a fixed grid of such inputs.
public class IdeFuzzTests
{
    private const int CutsPerSource = 12;
    private const int MutationsPerSource = 12;

    private static readonly string[] Corruptions =
    {
        "{", "}", "(", ")", "<", ">", "\"", "$\"{", "/// <summary>", "[Obsolete(", "catch (", "=>",
        "?.", "?? ", ";", "#nullable disable\n", "#region\n", "/*", "@\"", "default",
    };

    private static readonly string[] WordLimits = { "", "abc", "-1", "0", "99999999999", "1" };

    private static readonly (string Path, string Text)[] Snippets =
    {
        ("Empty.cs", ""),
        ("OrphanDoc.cs", "/// <summary>Orphan"),
        ("UnclosedDocComment.cs", """
            public interface IRunner
            {
                /// <summary>Runs the job.</summary>
                void Run();
            }

            public class Runner : IRunner
            {
                /// <summary>Runs the job.
                /// <param name="job
                public void Run() { }

                /// <summary>Gets the <see cref="Missing.Member(
                public string Name { get; }
            }
            """),
        ("UnclosedAttributeAndGeneric.cs", """
            using System.Collections.Generic;

            public class Tests : IComparer<List<int
            {
                [Xunit.Theory(
                public void Theory(int value)
                {
                    switch (value) { case 1: break; default: break; }
                }

                public Dictionary<string, List<int>> Map(Dictionary<string, List< input) => input;
            }
            """),
        ("UnresolvedSymbols.cs", """
            public sealed class Consumer : MissingBase, IMissing<Unknown>
            {
                /// <summary>Runs the job.</summary>
                public override void Run() => Undefined.Call(value ?? "", missing?.Member);

                public async Task<Missing> Forward() => await Service.LoadAsync();

                public string Render(Unknown value) => $"{value ?? string.Empty} {value?.Name ?? ""}";

                [UnknownTest]
                public void Throws() => Xunit.Assert.Throws<Exception>(() => Undefined());

                private void Optional(Unknown value = default) { }
                public void Call() => Optional(new Unknown());
            }
            """),
        ("MidLambda.cs", """
            using System;
            using System.Linq;

            public class Lambdas
            {
                public Func<string?, string> Format = value => { return $"{value ?? ""
                public int Count(int[] items) => items.Where(item => item > ).Select(x => x?.
            }
            """),
        ("MidCatch.cs", """
            using System;
            using Microsoft.Extensions.Logging;

            public class Catches
            {
                public void Run(ILogger logger)
                {
                    try { Run(logger); }
                    catch (Exception ex) when (ex is
                    {
                        logger.LogError(ex, "The operation failed.");
                        thr
                    }
                    catch (
                }
            }
            """),
        ("MidSwitch.cs", """
            public class Switches
            {
                [Xunit.Theory]
                public void Theory(int value)
                {
                    switch (value)
                    {
                        case 1:
                            System.Console.WriteLine(
                        case 2 when value >
                        default
                    }
                    var result = value switch { 1 => "one", 2 => , _ =>
                }
            }
            """),
        ("MidInterpolation.cs", """
            public class Interpolations
            {
                public string A(string? value) => $"{value ?? ""
                public string B(string? value) => $"{value ?? string.Empty}{
                public string C(string? value) => $@"{value ?? "}"}
                public string D(string? value) => $"{value?.Length ?? 0:N0}{value ?? "" , -5}";
            }
            """),
        ("NullableContexts.cs", """
            #nullable disable
            public class Legacy
            {
                /// <summary>Gets the name.</summary>
                public string Name { get; set; }
                public string Render(string value) => $"{value ?? ""}";
            #nullable annotations
                public string Annotated(string? value) => value ?? "";
            #nullable warnings
                public int Length(string value) => value?.Length ?? 0;
            #nullable restore
                public string Restored(string value) => value ?? "";
            #nullable enable
                public string Enabled(string value) => value ?? "";
            }
            """),
        ("TopLevel.cs", """
            using System;
            using System.Threading.Tasks;

            // Arrange
            var value = args.Length > 0 ? args[0] : null;
            Console.WriteLine($"{value ?? ""}");
            // Writes the value.
            Console.WriteLine(value);
            #region Local
            static async Task<int> PassThrough() => await Task.FromResult(1);
            #endregion
            await PassThrough(
            """),
        ("AutoGeneratedHeader.cs", """
            // <auto-generated />
            #region Generated
            public partial class Generated
            {
                /// <summary>Gets the name.</summary>
                public string Name { get; set; } = "";
                public string Render(string? value) => $"{value ?? ""}";
                private void Optional(string value = "unused") { }
                public void Call() => Optional("explicit");
            #endregion
            """),
        ("Designer.g.cs", """
            public partial class Generated
            {
                // Arrange
                public void ValidateAndSave() => throw new System.InvalidOperationException("Invalid or expired.");
            }
            """),
        ("Directives.cs", """
            #if DEBUG
            public class A {
            #else
            public class B {
            #endif
            #region Unbalanced
                // ------------------------
                public void ValidateAndSaveAndLoadAndDeleteEverythingForTheCurrentUserNow() { }
            #endregion
            #endregion
            #pragma warning disable SLOP0001
                /// <summary>Gets the name.</summary>
                public string Name { get; set; }
            #pragma warning restore
            #line 1 "other.cs"
            }
            """),
        ("ShadowedConfigureAwaitOptions.cs", """
            using System.Threading.Tasks;

            namespace System.Threading.Tasks
            {
                public enum ConfigureAwaitOptions : ulong
                {
                    ForceYielding = ulong.MaxValue,
                }
            }

            public class Consumer
            {
                public async Task RunAsync() => await Task.CompletedTask.ConfigureAwait(false);
            }
            """),
        ("ModernShapes.cs", """
            using Microsoft.Extensions.Logging;

            public record Person(string Name, int Age)
            {
                /// <summary>Gets the display.</summary>
                public string Display => $"{Name ?? ""}";
            }

            public class Service(ILogger logger, string? name = null)
            {
                public string Name => name?.Trim() ?? "";
            }

            public interface IDefault
            {
                /// <summary>Runs.</summary>
                void Run() { }
            }

            public class Implementation : IDefault
            {
                /// <summary>Runs.</summary>
                public void Run() { }
            }
            """),
    };

    [Fact]
    public async Task MalformedSourcesNeverCrashAnalyzersOrTheFix()
    {
        var analyzers = typeof(RedundantDocAnalyzer).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .Select(type => (DiagnosticAnalyzer)Activator.CreateInstance(type)!)
            .ToImmutableArray();
        var optIns = analyzers.SelectMany(analyzer => analyzer.SupportedDiagnostics)
            .Where(rule => !rule.IsEnabledByDefault)
            .ToImmutableDictionary(rule => rule.Id, _ => ReportDiagnostic.Info);
        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            specificDiagnosticOptions: optIns);

        var cases = Cases().ToList();
        var failures = new ConcurrentBag<string>();
        // Rule IDs that reported, plus "fix" once the SLOP0002 fix ran, so a silently skipped path fails the test.
        var reported = new ConcurrentDictionary<string, byte>();
        await Parallel.ForEachAsync(cases, async (fuzzCase, _) =>
        {
            try
            {
                await Analyze(fuzzCase, analyzers, compilationOptions, failures, reported);
            }
            catch (Exception exception)
            {
                failures.Add($"{fuzzCase.Label}: {exception}");
            }
        });

        Assert.True(cases.Count > 500, $"Only {cases.Count} fuzz cases ran.");
        Assert.True(failures.IsEmpty, string.Join("\n\n", failures.OrderBy(failure => failure, StringComparer.Ordinal).Take(20)));
        var silent = analyzers.SelectMany(analyzer => analyzer.SupportedDiagnostics)
            .Select(rule => rule.Id)
            .Append("fix")
            .Where(id => !reported.ContainsKey(id));
        Assert.Empty(silent);
    }

    private static async Task Analyze(
        FuzzCase fuzzCase,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        CSharpCompilationOptions compilationOptions,
        ConcurrentBag<string> failures,
        ConcurrentDictionary<string, byte> reported)
    {
        var tree = CSharpSyntaxTree.ParseText(fuzzCase.Text, fuzzCase.ParseOptions, fuzzCase.Path);
        var compilation = CSharpCompilation.Create("Fuzz", fuzzCase.Siblings.Add(tree), References.Value, compilationOptions);
        var options = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new WordLimitOptions(fuzzCase.WordLimit)),
            onAnalyzerException: (exception, analyzer, _) =>
                failures.Add($"{fuzzCase.Label}: {analyzer.GetType().Name} threw {exception}"),
            concurrentAnalysis: false,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: false,
            analyzerExceptionFilter: null);
        var withAnalyzers = compilation.WithAnalyzers(analyzers, options);

        // The IDE asks for one document's syntax diagnostics and one edited member's semantic diagnostics.
        var model = compilation.GetSemanticModel(tree);
        var middle = TextSpan.FromBounds(fuzzCase.Text.Length / 3, fuzzCase.Text.Length * 2 / 3);
        var partial = (await withAnalyzers.GetAnalyzerSyntaxDiagnosticsAsync(tree, CancellationToken.None))
            .AddRange(await withAnalyzers.GetAnalyzerSemanticDiagnosticsAsync(model, middle, CancellationToken.None));
        var all = await withAnalyzers.GetAllDiagnosticsAsync(CancellationToken.None);

        foreach (var diagnostic in partial.Concat(all))
        {
            if (diagnostic.Id == "AD0001")
                failures.Add($"{fuzzCase.Label}: {diagnostic}");
            else if (diagnostic.Id.StartsWith("SLOP", StringComparison.Ordinal))
                reported.TryAdd(diagnostic.Id, 0);
        }

        foreach (var diagnostic in all.Where(diagnostic =>
                     diagnostic.Id == RewrittenInheritedDocAnalyzer.DiagnosticId && diagnostic.Location.SourceTree == tree))
        {
            if (await ApplyFix(fuzzCase, compilation.Options, diagnostic, failures))
                reported.TryAdd("fix", 0);
        }
    }

    // Applies every registered fix and checks it neither throws nor adds compiler errors to the broken input.
    private static async Task<bool> ApplyFix(FuzzCase fuzzCase, CompilationOptions compilationOptions, Diagnostic diagnostic, ConcurrentBag<string> failures)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject(ProjectInfo.Create(
            ProjectId.CreateNewId(), VersionStamp.Default, "Fuzz", "Fuzz", LanguageNames.CSharp,
            compilationOptions: compilationOptions, parseOptions: fuzzCase.ParseOptions, metadataReferences: References.Value));
        foreach (var sibling in fuzzCase.Siblings)
            project = project.AddDocument(sibling.FilePath, sibling.GetText(), filePath: sibling.FilePath).Project;
        var document = project.AddDocument(fuzzCase.Path, SourceText.From(fuzzCase.Text), filePath: fuzzCase.Path);

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None);
        await new RewrittenInheritedDocCodeFix().RegisterCodeFixesAsync(context);

        var errorsBefore = CountErrors((await document.Project.GetCompilationAsync())!);
        foreach (var action in actions)
        {
            var operations = await action.GetOperationsAsync(CancellationToken.None);
            var changed = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
            var fixedCompilation = await changed.GetProject(project.Id)!.GetCompilationAsync();
            var errorsAfter = CountErrors(fixedCompilation!);
            if (errorsAfter > errorsBefore)
                failures.Add($"{fuzzCase.Label}: fix raised errors from {errorsBefore} to {errorsAfter}");
        }

        return actions.Count > 0;
    }

    private static int CountErrors(Compilation compilation) =>
        compilation.GetDiagnostics().Count(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    private static IEnumerable<FuzzCase> Cases()
    {
        var root = RuleDocsTests.RepoRoot();
        var dogfood = SourceFiles(Path.Combine(root, "tests", "Chaff.Dogfood"));
        var stubs = dogfood.Single(file => file.Path.EndsWith("FrameworkStubs.cs", StringComparison.Ordinal));
        var stubTree = ImmutableArray.Create(CSharpSyntaxTree.ParseText(stubs.Text, path: stubs.Path));
        var sources = new List<(string Path, string Text, ImmutableArray<SyntaxTree> Siblings)>();

        // Dogfood files keep their siblings, so cross-file rules (SLOP0002, SLOP0008) see a broken file next to whole ones.
        foreach (var file in dogfood)
        {
            var siblings = dogfood.Where(other => other.Path != file.Path)
                .Select(other => CSharpSyntaxTree.ParseText(other.Text, path: other.Path))
                .ToImmutableArray();
            sources.Add((file.Path, file.Text, siblings));
        }

        // The analyzers' own sources reference Roslyn, which is not referenced here: every Roslyn symbol is an error type.
        foreach (var file in SourceFiles(Path.Combine(root, "src", "Chaff.Analyzers")).Concat(SourceFiles(Path.Combine(root, "src", "Chaff.CodeFixes"))))
            sources.Add((file.Path, file.Text, ImmutableArray<SyntaxTree>.Empty));

        foreach (var (path, text) in Snippets)
            sources.Add((path, text.Replace("\r\n", "\n"), stubTree));

        var caseIndex = 0;
        foreach (var (path, text, siblings) in sources)
        {
            foreach (var (name, variant) in Variants(text, sources.Count + caseIndex))
            {
                var documentationMode = (DocumentationMode)(caseIndex % 3);
                yield return new FuzzCase(
                    $"{Path.GetFileName(path)} {name} docs={documentationMode}",
                    path,
                    variant,
                    siblings,
                    CSharpParseOptions.Default.WithDocumentationMode(documentationMode),
                    WordLimits[caseIndex % WordLimits.Length]);
                caseIndex++;
            }
        }
    }

    private static IEnumerable<(string Name, string Text)> Variants(string text, int seed)
    {
        yield return ("original", text);

        for (var i = 1; i <= CutsPerSource; i++)
        {
            var cut = (int)((long)text.Length * i / (CutsPerSource + 1));
            yield return ($"cut@{cut}", text.Substring(0, cut));
        }

        var tokens = CSharpSyntaxTree.ParseText(text).GetRoot()
            .DescendantTokens(descendIntoTrivia: true)
            .Where(token => token.Span.Length > 0)
            .ToArray();
        if (tokens.Length == 0)
            yield break;

        for (var i = 0; i < MutationsPerSource; i++)
        {
            var token = tokens[(int)((long)tokens.Length * (2 * i + 1) / (2 * MutationsPerSource))];
            var span = token.Span;
            var corruption = Corruptions[(seed + i) % Corruptions.Length];
            yield return (i % 4) switch
            {
                0 => ($"insert@{span.Start}", text.Insert(span.Start, corruption)),
                1 => ($"delete@{span.Start}", text.Remove(span.Start, span.Length)),
                2 => ($"duplicate@{span.Start}", text.Insert(span.End, " " + token.Text)),
                _ => ($"replace@{span.Start}", text.Remove(span.Start, span.Length).Insert(span.Start, corruption)),
            };
        }
    }

    private static List<(string Path, string Text)> SourceFiles(string directory) =>
        Directory.GetFiles(directory, "*.cs")
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => (path, File.ReadAllText(path).Replace("\r\n", "\n")))
            .ToList();

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        return ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetDirectoryName(path) == runtimeDirectory)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToImmutableArray();
    });

    private sealed record FuzzCase(
        string Label,
        string Path,
        string Text,
        ImmutableArray<SyntaxTree> Siblings,
        CSharpParseOptions ParseOptions,
        string WordLimit);

    // Mid-edit .editorconfig values: missing, non-numeric, negative, zero, overflowing, and tiny.
    private sealed class WordLimitOptions(string limit) : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions options = new Values(limit);

        public override AnalyzerConfigOptions GlobalOptions => options;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => options;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => options;

        private sealed class Values(string limit) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
            {
                value = limit;
                return limit.Length > 0 && key.StartsWith("chaff_", StringComparison.Ordinal);
            }
        }
    }
}
