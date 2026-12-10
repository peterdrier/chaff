using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Chaff.Tests;

public class DogfoodTests
{
    [Fact]
    public async Task PositiveExamplesCoverEveryRuleAndOtherFilesStayQuiet()
    {
        var directory = Path.Combine(RuleDocsTests.RepoRoot(), "tests", "Chaff.Dogfood");
        var trees = Directory.GetFiles(directory, "*.cs").Select(path =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path));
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

        var diagnostics = await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync();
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
}
