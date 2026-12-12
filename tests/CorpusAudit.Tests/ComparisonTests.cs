using System.Text.Json;
using Xunit;

namespace CorpusAudit.Tests;

public sealed class ComparisonTests
{
    [Fact]
    public void EqualCountsCanStillShowSourceLineChangesAndIncompleteReposAreSkipped()
    {
        using var previous = new TemporaryDirectory();
        using var current = new TemporaryDirectory();
        var before = Result("Example", "before");
        before.FindingList.Add(Finding("Example", "Original text", 3));
        before.FindingList.Add(Finding("Example", "Unchanged text", 4));
        before.FindingList.Add(Finding("Example", "Suppressed old text", 5, suppressed: true));
        var incomplete = Result("Incomplete", "before");
        incomplete.FindingList.Add(Finding("Incomplete", "Missing later", 10));
        var legacy = Result("Legacy", "before");
        legacy.Errors.Add("Unreadable SARIF");
        var options = new Options { ChaffRoot = previous.Path, Manifest = "", OutDir = previous.Path };
        Report.Write(options, [new Rule("SLOP0015", OptIn: false, Enabled: true)], [before, incomplete, legacy], "0.5.0", "1234567890123456", "test-sha256");

        var after = Result("Example", "after");
        after.FindingList.Add(Finding("Example", "Replacement text", 3));
        after.FindingList.Add(Finding("Example", "Unchanged text", 4));
        after.FindingList.Add(Finding("Example", "Suppressed new text", 5, suppressed: true));
        var failed = Result("Incomplete", "after");
        failed.Status = "failed";

        Comparison.Read(previous.Path).Write(current.Path, [after, failed, Result("Legacy", "after")]);

        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(current.Path, "comparison.json")));
        var root = report.RootElement;
        var change = Assert.Single(root.GetProperty("changes").EnumerateArray());
        Assert.Equal("Example", change.GetProperty("repo").GetString());
        Assert.Equal("SLOP0015", change.GetProperty("ruleId").GetString());
        Assert.Equal("Replacement text", Source(Assert.Single(change.GetProperty("added").EnumerateArray())));
        Assert.Equal("Original text", Source(Assert.Single(change.GetProperty("removed").EnumerateArray())));
        Assert.Equal(new[] { "Incomplete", "Legacy" }, root.GetProperty("skippedRepositories").EnumerateArray().Select(e => e.GetString()));
        var markdown = File.ReadAllText(Path.Combine(current.Path, "comparison.md"));
        Assert.Contains("Source.cs:3:4", markdown);
        Assert.Contains("Replacement text", markdown);
        Assert.Contains("Original text", markdown);
        Assert.DoesNotContain("Unchanged text", markdown);
    }

    [Fact]
    public void AuditRejectsComparisonThatWouldOverwriteItsInput()
    {
        using var root = new TemporaryDirectory();
        var entry = new CorpusEntry { Name = "Fixture", Repo = "fixture", Commit = "abc", Category = "test", Targets = ["Fixture.csproj"] };
        var options = WriteManifest(root.Path, new Manifest { Repos = [entry] });
        options.CompareDir = options.OutDir + Path.DirectorySeparatorChar;

        var error = Assert.Throws<ArgumentException>(() => new Audit(options).Run());

        Assert.Contains("different directories", error.Message);
    }

    [Fact]
    public void AuditRejectsEmptyManifest()
    {
        using var root = new TemporaryDirectory();
        var options = WriteManifest(root.Path, new Manifest());

        var error = Assert.Throws<ArgumentException>(() => new Audit(options).Run());

        Assert.Contains("No corpus repositories selected", error.Message);
    }

    private static Options WriteManifest(string root, Manifest manifest)
    {
        var path = Path.Combine(root, "manifest.json");
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, Json.Options));
        return new Options { ChaffRoot = root, Manifest = path, OutDir = root, WorkDir = root };
    }

    private static string? Source(JsonElement finding) => Assert.Single(finding.GetProperty("contextLines").EnumerateArray()).GetString();

    private static RepoResult Result(string name, string commit) =>
        new() { Name = name, Repo = "fixture/" + name, Commit = commit, Category = "test", Status = "ok", Compilations = 1 };

    private static Finding Finding(string repo, string source, int line, bool suppressed = false) => new()
    {
        Repo = repo,
        RuleId = "SLOP0015",
        Project = "Fixture",
        Projects = ["Fixture (net10.0)"],
        Level = "warning",
        Message = "Fixture finding",
        FilePath = "Source.cs",
        Line = line,
        Column = 4,
        ContextStartLine = line,
        ContextLines = [source],
        Suppressed = suppressed,
    };
}
