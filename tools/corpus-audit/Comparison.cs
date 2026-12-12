using System.Text;
using System.Text.Json;

namespace CorpusAudit;

internal sealed class Comparison(string baselineDir, List<Comparison.Repo> previousRepos, List<Finding> previousFindings)
{
    internal sealed record Repo(string Name, string Url, string Commit, bool Complete);

    private sealed record Change(string Repo, string RuleId, List<Finding> Added, List<Finding> Removed);

    public static Comparison Read(string baselineDir)
    {
        try
        {
            using var summary = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(baselineDir, "summary.json")));
            var root = summary.RootElement;
            var exceptionRepos = root.GetProperty("analyzerExceptions").EnumerateArray()
                .Select(e => String(e, "repo")).ToHashSet(StringComparer.Ordinal);
            var previousRepos = root.GetProperty("repos").EnumerateArray().Select(e =>
            {
                var name = String(e, "name");
                return new Repo(name, String(e, "repo"), String(e, "commit"),
                    String(e, "status") == "ok" && e.GetProperty("compilations").GetInt32() > 0
                    && e.GetProperty("errors").GetArrayLength() == 0 && !exceptionRepos.Contains(name));
            }).ToList();

            // Read only the rules declared by this report. Reused output directories may contain older rule files.
            var previousFindings = new List<Finding>();
            foreach (var rule in root.GetProperty("rules").EnumerateObject())
            {
                if (rule.Name.Length != 8 || !rule.Name.StartsWith("SLOP", StringComparison.Ordinal) || !rule.Name[4..].All(char.IsAsciiDigit))
                    throw new JsonException($"Invalid rule ID {rule.Name}.");
                var file = Path.Combine(baselineDir, "findings-by-rule", rule.Name + ".json");
                var findings = JsonSerializer.Deserialize<List<Finding>>(File.ReadAllText(file), Json.Options)
                    ?? throw new JsonException($"Empty findings report {file}.");
                previousFindings.AddRange(findings);
            }
            return new Comparison(baselineDir, previousRepos, previousFindings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException($"Could not read comparison report {baselineDir}: {e.Message}", e);
        }
    }

    public void Write(string outDir, List<RepoResult> results)
    {
        var currentRepos = results.Select(r => new Repo(r.Name, r.Repo, r.Commit, r.Status == "ok" && r.ChaffExceptions.Count == 0)).ToList();
        var currentFindings = results.SelectMany(r => r.FindingList);
        var compared = new SortedSet<string>(StringComparer.Ordinal);
        var skipped = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in previousRepos.Select(r => r.Name).Union(currentRepos.Select(r => r.Name), StringComparer.Ordinal))
        {
            var previous = previousRepos.SingleOrDefault(r => r.Name == name);
            var current = currentRepos.SingleOrDefault(r => r.Name == name);
            if (previous is { Complete: true } && current is { Complete: true } && previous.Url == current.Url)
                compared.Add(name);
            else
                skipped.Add(name);
        }

        var before = previousFindings.Where(f => compared.Contains(f.Repo) && !f.Suppressed).ToList();
        var after = currentFindings.Where(f => compared.Contains(f.Repo) && !f.Suppressed).ToList();
        var added = after.ExceptBy(before.Select(Identity), Identity).ToLookup(f => (f.Repo, f.RuleId));
        var removed = before.ExceptBy(after.Select(Identity), Identity).ToLookup(f => (f.Repo, f.RuleId));
        var changes = added.Select(g => g.Key).Union(removed.Select(g => g.Key))
            .OrderBy(key => key.Repo, StringComparer.Ordinal).ThenBy(key => key.RuleId, StringComparer.Ordinal)
            .Select(key => new Change(key.Repo, key.RuleId, Sort(added[key]), Sort(removed[key]))).ToList();

        File.WriteAllText(Path.Combine(outDir, "comparison.json"), JsonSerializer.Serialize(new
        {
            baselineDir,
            comparedRepositories = compared.Select(name => new
            {
                name,
                previousCommit = previousRepos.Single(r => r.Name == name).Commit,
                currentCommit = currentRepos.Single(r => r.Name == name).Commit,
            }),
            skippedRepositories = skipped,
            changes,
        }, Json.Options));

        var markdown = new StringBuilder();
        markdown.AppendLine("# Corpus findings comparison").AppendLine();
        markdown.AppendLine($"Previous report directory `{baselineDir}`.").AppendLine();
        markdown.AppendLine($"Repositories compared {compared.Count} · Findings added {changes.Sum(c => c.Added.Count)} · Findings removed {changes.Sum(c => c.Removed.Count)}").AppendLine();
        if (skipped.Count > 0)
            markdown.AppendLine($"The following repositories had incomplete or missing results in at least one report, or changed URL.").AppendLine()
                .AppendLine(string.Join(", ", skipped)).AppendLine();
        foreach (var change in changes)
        {
            markdown.AppendLine($"## {change.Repo} · {change.RuleId}").AppendLine();
            WriteFindings(markdown, "Added", change.Added);
            WriteFindings(markdown, "Removed", change.Removed);
        }
        File.WriteAllText(Path.Combine(outDir, "comparison.md"), markdown.ToString());
    }

    private static List<Finding> Sort(IEnumerable<Finding> findings) => findings.OrderBy(f => f.FilePath, StringComparer.Ordinal)
        .ThenBy(f => f.Line).ThenBy(f => f.Column).ThenBy(f => f.Message, StringComparer.Ordinal).ToList();

    private static (string Repo, string Rule, string File, int Line, int Column, string Message, string? Source) Identity(Finding finding) =>
        (finding.Repo, finding.RuleId, finding.FilePath, finding.Line, finding.Column, finding.Message, SourceLine(finding));

    private static string? SourceLine(Finding finding)
    {
        var index = finding.Line - finding.ContextStartLine;
        return finding.ContextStartLine > 0 && index >= 0 && index < finding.ContextLines.Length ? finding.ContextLines[index] : null;
    }

    private static void WriteFindings(StringBuilder markdown, string heading, List<Finding> findings)
    {
        if (findings.Count == 0)
            return;
        markdown.AppendLine($"### {heading} ({findings.Count})").AppendLine();
        foreach (var finding in findings)
        {
            markdown.AppendLine($"- `{finding.FilePath}:{finding.Line}:{finding.Column}` {finding.Message}");
            if (SourceLine(finding) is { } source)
                markdown.AppendLine().Append("        ").AppendLine(source);
        }
        markdown.AppendLine();
    }

    private static string String(JsonElement element, string property) =>
        element.GetProperty(property).GetString() ?? throw new JsonException($"Missing {property} value.");
}
