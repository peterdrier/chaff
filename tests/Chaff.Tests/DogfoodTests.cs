using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Chaff.Tests;

public class DogfoodTests
{
    private static async Task<ImmutableArray<Diagnostic>> Analyze(IEnumerable<SyntaxTree> trees)
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetDirectoryName(path) == runtimeDirectory)
            .Select(path => MetadataReference.CreateFromFile(path));
        var analyzers = typeof(RedundantDocAnalyzer).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
            .Select(type => (DiagnosticAnalyzer)Activator.CreateInstance(type)!)
            .ToImmutableArray();
        var optIns = analyzers.SelectMany(analyzer => analyzer.SupportedDiagnostics)
            .Where(rule => !rule.IsEnabledByDefault)
            .ToImmutableDictionary(rule => rule.Id, _ => ReportDiagnostic.Info);
        var compilation = CSharpCompilation.Create("Dogfood", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                specificDiagnosticOptions: optIns));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        return await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync();
    }

    [Fact]
    public async Task PositiveExamplesCoverEveryRuleAndOtherFilesStayQuiet()
    {
        var directory = Path.Combine(RuleDocsTests.RepoRoot(), "tests", "Chaff.Dogfood");
        var diagnostics = await Analyze(Directory.GetFiles(directory, "*.cs").Select(path =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path)));
        var fixable = Assert.Single(diagnostics.Where(d => d.Properties.ContainsKey(RewrittenInheritedDocAnalyzer.CoveredByBaseProperty)));
        Assert.Equal("SLOP0002", fixable.Id);
        Assert.Equal("/// <summary>Writes progress to the audit stream.</summary>", Source(fixable));
        var actual = diagnostics.Select(diagnostic =>
                (diagnostic.Id, Path.GetFileName(diagnostic.Location.SourceTree?.FilePath)))
            .OrderBy(item => item.Id, StringComparer.Ordinal);
        var expected = new (string, string?)[]
        {
            ("SLOP0001", "PositiveExamples.cs"),
            ("SLOP0002", "PositiveExamples.cs"),
            ("SLOP0003", "PositiveExamples.cs"),
            ("SLOP0004", "PositiveExamples.cs"),
            ("SLOP0005", "PositiveExamples.cs"),
            ("SLOP0006", "PositiveExamples.cs"),
            ("SLOP0007", "PositiveExamples.cs"),
            ("SLOP0008", "Partial.Other.cs"),
            ("SLOP0009", "PositiveExamples.cs"),
            ("SLOP0010", "PositiveExamples.cs"),
            ("SLOP0011", "PositiveExamples.cs"),
            ("SLOP0012", "PositiveExamples.cs"),
            ("SLOP0013", "PositiveExamples.cs"),
            ("SLOP0013", "PositiveExamples.cs"),
            ("SLOP0014", "PositiveExamples.cs"),
            ("SLOP0015", "PositiveExamples.cs"),
            ("SLOP0016", "PositiveExamples.cs"),
            ("SLOP0017", "PositiveExamples.cs"),
        };
        Assert.Equal(expected, actual);
    }

    private static string Source(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan);

    [Fact]
    public async Task ReviewedCorpusCasesKeepTheirExpectedSpansAndHaveNoFix()
    {
        // Reduced from corpus.json. Polly's phase label adds no information, but
        // FluentValidation's single-token heading distinguishes two serializers.
        var oss = CSharpSyntaxTree.ParseText("""
            class Serializers
            {
                void Check()
                {
                    // arrange
                    var value = new object();

                    // Newtonsoft.Json
                    var json = Newtonsoft.Json.Serialize(value);
                }
            }
            namespace Newtonsoft { static class Json { public static string Serialize(object value) => ""; } }
            """, path: "Oss.cs");
        // Reduced from corpus-ai.json. DotCraft's failure joins causes. Memorizer's
        // snake_case test name stays within the test budget despite its underscores.
        var ai = CSharpSyntaxTree.ParseText("""
            using System;
            class FactAttribute : Attribute { }
            class Checks
            {
                [Fact]
                public void Disabled_endpoints_return_404_before_validation_or_storage() { }
                FormatException Invalid(string field) => new($"Channel '{field}' has an invalid or missing value.");
            }
            """, path: "Ai.cs");
        var overlap = CSharpSyntaxTree.ParseText("""
            class Cache
            {
                void FlushCache() { }
                void Close()
                {
                    // --- Flush cache ---
                    FlushCache();
                }
            }
            """, path: "Overlap.cs");
        var diagnostics = await Analyze([oss, ai, overlap]);
        Assert.All(diagnostics, d => Assert.False(d.Properties.ContainsKey(RewrittenInheritedDocAnalyzer.CoveredByBaseProperty)));
        Assert.Equal(new[]
        {
            ("SLOP0010", "Ai.cs", "$\"Channel '{field}' has an invalid or missing value.\""),
            ("SLOP0012", "Oss.cs", "// arrange"),
            ("SLOP0016", "Overlap.cs", "// --- Flush cache ---"),
        }, diagnostics.OrderBy(d => d.Id, StringComparer.Ordinal).Select(d => (d.Id, d.Location.SourceTree!.FilePath, Source(d))));
    }
}
