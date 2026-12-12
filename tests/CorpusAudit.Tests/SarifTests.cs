using Xunit;

namespace CorpusAudit.Tests;

public sealed class SarifTests
{
    private const string Compilation = "Shared__Library__net10.0__123";
    private const string ChaffRule = """[{"id":"SLOP0015","properties":{"executionTimeInSeconds":"<0.001"}}]""";

    [Fact]
    public void ZeroFindingsIsSuccessfulWhenRoslynReportsChaffTiming()
    {
        using var repo = new TemporaryDirectory();
        var target = Target(repo.Path, "App.csproj", Log(ChaffRule));
        var result = Result();
        var reader = new SarifReader(repo.Path, result);

        Assert.True(reader.ReadTarget(target));
        reader.Complete();

        Assert.Equal(1, target.ExpectedCompilations);
        Assert.Equal(1, target.ValidCompilations);
        Assert.Equal(1, target.CompilationsWithChaff);
        Assert.Equal(1, result.Compilations);
        Assert.Equal(0, result.Findings);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData(null, "missing SARIF", 0)]
    [InlineData("", "malformed SARIF", 0)]
    [InlineData("{", "malformed SARIF", 0)]
    [InlineData("{\"version\":\"2.1.0\",\"runs\":[]}", "malformed SARIF", 0)]
    [InlineData("{\"version\":\"2.1.0\",\"runs\":[{}]}", "malformed SARIF", 0)]
    [InlineData("{\"version\":\"2.1.0\",\"runs\":[{\"tool\":{\"driver\":{\"name\":\"Compiler\"}},\"results\":42}]}", "malformed SARIF", 0)]
    [InlineData("{\"version\":\"2.1.0\",\"runs\":[{\"tool\":{\"driver\":{\"name\":\"Compiler\"}},\"results\":[]}]}", "missing Chaff analyzer evidence", 1)]
    public void MissingMalformedOrUninstrumentedOutputFails(string? log, string expectedError, int valid)
    {
        using var repo = new TemporaryDirectory();
        var target = Target(repo.Path, "App.csproj", log);
        var result = Result();
        var reader = new SarifReader(repo.Path, result);

        Assert.False(reader.ReadTarget(target));
        reader.Complete();

        Assert.Contains(expectedError, Assert.Single(result.Errors));
        Assert.Equal(valid, target.ValidCompilations);
        Assert.Equal(0, target.CompilationsWithChaff);
        Assert.Equal(valid, result.Compilations);
    }

    [Fact]
    public void SharedCompilationIsVerifiedForEachTargetAndCountedOncePerRepo()
    {
        using var repo = new TemporaryDirectory();
        const string findings = """[{"ruleId":"SLOP0015","message":{"text":"Empty catch"},"locations":[{"physicalLocation":{"artifactLocation":{"uri":"source.cs"},"region":{"startLine":2,"startColumn":4}}}]}]""";
        var result = Result();
        var reader = new SarifReader(repo.Path, result);

        Assert.True(reader.ReadTarget(Target(repo.Path, "App.csproj", Log(ChaffRule, findings))));
        Assert.True(reader.ReadTarget(Target(repo.Path, "Library.csproj", Log(ChaffRule, findings))));
        Assert.False(reader.ReadTarget(Target(repo.Path, "Broken.csproj", null)));
        reader.Complete();

        Assert.Equal(1, result.Compilations);
        Assert.Equal(1, result.Projects);
        var finding = Assert.Single(result.FindingList);
        Assert.Equal("Shared__Library (net10.0)", Assert.Single(finding.Projects));
        Assert.Equal("source.cs", finding.FilePath);
        Assert.Contains("Broken.csproj: missing SARIF", Assert.Single(result.Errors));
    }

    [Fact]
    public void OneGoodCompilationDoesNotHideAnotherMissingFromTheSameTarget()
    {
        using var repo = new TemporaryDirectory();
        var target = Target(repo.Path, "App.csproj", Log(ChaffRule));
        File.WriteAllText(Path.Combine(target.SarifDir!, "Other__net10.0__456.expected"), "");
        var result = Result();

        Assert.False(new SarifReader(repo.Path, result).ReadTarget(target));

        Assert.Equal(2, target.ExpectedCompilations);
        Assert.Equal(1, target.CompilationsWithChaff);
        Assert.Contains("Other__net10.0__456", Assert.Single(result.Errors));
    }

    [Fact]
    public void NoExpectedCompilationsFailsIndependentlyOfFindings()
    {
        using var repo = new TemporaryDirectory();
        var target = new TargetResult { Target = "Empty.sln", SarifDir = repo.Path };
        var result = Result();

        Assert.False(new SarifReader(repo.Path, result).ReadTarget(target));

        Assert.Contains("no expected C# compilations", Assert.Single(result.Errors));
    }

    [Fact]
    public void NewerChaffCompilerVersionIsAnAnalyzerLoadFailure()
    {
        using var repo = new TemporaryDirectory();
        const string failures = """
            [
              {"ruleId":"CS9057","message":{"text":"The analyzer assembly '/path/Other.dll' references a newer compiler"}},
              {"ruleId":"CS9057","message":{"text":"The analyzer assembly '/path/Chaff.Analyzers.dll' references a newer compiler"}}
            ]
            """;
        var target = Target(repo.Path, "App.csproj", Log("[]", failures));
        var result = Result();

        Assert.False(new SarifReader(repo.Path, result).ReadTarget(target));

        Assert.Equal("CS9057", Assert.Single(result.ChaffExceptions).RuleId);
        Assert.Equal(1, result.ThirdPartyAnalyzerExceptions);
        Assert.Contains("missing Chaff analyzer evidence", Assert.Single(result.Errors));
    }

    [Fact]
    public void AnalyzerCrashNamesTheChaffNamespace()
    {
        using var repo = new TemporaryDirectory();
        const string failures = """[{"ruleId":"AD0001","message":{"text":"Analyzer 'Chaff.FakeAsyncAnalyzer' threw an exception"}}]""";
        var target = Target(repo.Path, "App.csproj", Log(ChaffRule, failures));
        var result = Result();
        new SarifReader(repo.Path, result).ReadTarget(target);

        Assert.Equal("AD0001", Assert.Single(result.ChaffExceptions).RuleId);
    }

    private static RepoResult Result() => new() { Name = "Fixture", Repo = "fixture", Commit = "abc", Category = "test" };

    private static TargetResult Target(string repo, string name, string? log)
    {
        var dir = Directory.CreateDirectory(Path.Combine(repo, name)).FullName;
        File.WriteAllText(Path.Combine(dir, Compilation + ".expected"), "");
        if (log is not null)
            File.WriteAllText(Path.Combine(dir, Compilation + ".sarif"), log);
        return new TargetResult { Target = name, SarifDir = dir };
    }

    private static string Log(string rules, string results = "[]") =>
        $$"""
        {
          "version": "2.1.0",
          "runs": [{
            "tool": { "driver": { "name": "Microsoft (R) Visual C# Compiler", "rules": {{rules}} } },
            "results": {{results}}
          }]
        }
        """;
}
