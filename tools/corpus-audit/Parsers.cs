using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CorpusAudit;

internal static class SarifReader
{
    // Compiler diagnostics that mean an analyzer crashed or failed to load.
    private static readonly HashSet<string> ExceptionIds = ["AD0001", "AD0002", "CS8032", "CS8033", "CS8784", "CS8785"];

    /// <summary>Reads every SARIF file the overlay wrote for one repo. Files are named Project__TargetFramework__hash.sarif.</summary>
    public static void Read(string sarifDir, string repoDir, RepoResult result)
    {
        var findings = new Dictionary<string, Finding>(StringComparer.Ordinal);
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(sarifDir, "*.sarif").Order(StringComparer.Ordinal))
        {
            var parts = Path.GetFileNameWithoutExtension(file).Split("__");
            var project = parts[0];
            var compilation = parts.Length > 1 && parts[1].Length > 0 ? $"{project} ({parts[1]})" : project;
            projects.Add(project);
            result.Compilations++;

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(File.ReadAllBytes(file));
            }
            catch (JsonException e)
            {
                result.Errors.Add($"Unreadable SARIF {Path.GetFileName(file)}: {e.Message}");
                continue;
            }

            using (document)
            {
                foreach (var run in document.RootElement.GetProperty("runs").EnumerateArray())
                {
                    if (!run.TryGetProperty("results", out var results))
                        continue;
                    foreach (var item in results.EnumerateArray())
                        AddResult(item, repoDir, project, compilation, result, findings);
                }
            }
        }

        result.Projects = projects.Count;
        foreach (var finding in findings.Values.OrderBy(f => f.FilePath, StringComparer.Ordinal).ThenBy(f => f.Line).ThenBy(f => f.Column).ThenBy(f => f.RuleId, StringComparer.Ordinal))
        {
            result.FindingList.Add(finding);
            if (finding.Suppressed)
            {
                result.SuppressedFindings++;
                continue;
            }

            result.Findings++;
            result.RuleCounts[finding.RuleId] = result.RuleCounts.GetValueOrDefault(finding.RuleId) + 1;
        }
    }

    private static void AddResult(JsonElement item, string repoDir, string project, string compilation, RepoResult result, Dictionary<string, Finding> findings)
    {
        var ruleId = item.TryGetProperty("ruleId", out var id) ? id.GetString() ?? "" : "";
        var message = item.TryGetProperty("message", out var m) && m.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "";
        var (filePath, line, column) = ReadLocation(item, repoDir);

        if (ExceptionIds.Contains(ruleId))
        {
            if (message.Contains("Chaff", StringComparison.Ordinal))
                result.ChaffExceptions.Add(new AnalyzerException { Repo = result.Name, Project = compilation, RuleId = ruleId, Message = message, FilePath = filePath, Line = filePath is null ? null : line });
            else
                result.ThirdPartyAnalyzerExceptions++;
            return;
        }

        if (!ruleId.StartsWith("SLOP", StringComparison.Ordinal))
            return;

        var suppressed = item.TryGetProperty("suppressions", out var suppressions) && suppressions.GetArrayLength() > 0;

        // Multi-targeted projects and linked files compile the same line more than once: keep one finding, list every compilation.
        // Merge suppression state order-independently: if any compilation reports it unsuppressed, count it as unsuppressed.
        var key = string.Join('|', ruleId, filePath, line, column, message);
        if (findings.TryGetValue(key, out var existing))
        {
            if (!existing.Projects.Contains(compilation))
                existing.Projects.Add(compilation);
            if (!suppressed)
                existing.Suppressed = false;
            return;
        }

        findings[key] = new Finding
        {
            Repo = result.Name,
            Project = project,
            Projects = [compilation],
            RuleId = ruleId,
            Level = item.TryGetProperty("level", out var level) ? level.GetString() ?? "" : "",
            Message = message,
            FilePath = filePath ?? "",
            Line = line,
            Column = column,
            Suppressed = suppressed,
        };
    }

    private static (string? FilePath, int Line, int Column) ReadLocation(JsonElement item, string repoDir)
    {
        if (!item.TryGetProperty("locations", out var locations) || locations.GetArrayLength() == 0
            || !locations[0].TryGetProperty("physicalLocation", out var physical))
            return (null, 0, 0);

        string? path = null;
        if (physical.TryGetProperty("artifactLocation", out var artifact) && artifact.TryGetProperty("uri", out var uri))
        {
            var raw = uri.GetString() ?? "";
            path = Uri.TryCreate(raw, UriKind.Absolute, out var parsed) && parsed.IsFile ? parsed.LocalPath : raw;
            var relative = Path.GetRelativePath(repoDir, path);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                path = relative;
            path = path.Replace('\\', '/');
        }

        var line = 0;
        var column = 0;
        if (physical.TryGetProperty("region", out var region))
        {
            line = region.TryGetProperty("startLine", out var l) ? l.GetInt32() : 0;
            column = region.TryGetProperty("startColumn", out var c) ? c.GetInt32() : 0;
        }

        return (path, line, column);
    }
}

/// <summary>
/// Parses the per-compilation tables `-p:ReportAnalyzer=true` writes into a detailed MSBuild text log.
/// With -m, lines from different nodes interleave; the logger prefixes "N>" whenever the node changes,
/// so the parser keeps one table state per node.
/// </summary>
internal static partial class AnalyzerReportParser
{
    private const string ChaffAssembly = "Chaff.Analyzers";

    [GeneratedRegex(@"^\s*(\d+)(?::\d+)?>(.*)$")]
    private static partial Regex NodePrefix();

    [GeneratedRegex(@"Total analyzer execution time:\s*([\d.]+) seconds")]
    private static partial Regex TotalLine();

    [GeneratedRegex(@"^\s*(<?[\d.]+)\s+(<?\d+)\s+(\S.*?)\s*$")]
    private static partial Regex Row();

    private sealed class NodeState
    {
        public bool InTable;
        public string? Assembly;
    }

    public static void Parse(string logPath, TimingTotals totals)
    {
        var states = new Dictionary<string, NodeState>(StringComparer.Ordinal);
        var node = "";
        foreach (var raw in File.ReadLines(logPath))
        {
            var line = raw;
            var prefix = NodePrefix().Match(line);
            if (prefix.Success)
            {
                node = prefix.Groups[1].Value;
                line = prefix.Groups[2].Value;
            }

            if (!states.TryGetValue(node, out var state))
                states[node] = state = new NodeState();

            var total = TotalLine().Match(line);
            if (total.Success)
            {
                totals.Compilations++;
                totals.AllAnalyzersSeconds += Seconds(total.Groups[1].Value);
                state.InTable = true;
                state.Assembly = null;
                continue;
            }

            if (!state.InTable)
                continue;

            var trimmed = line.Trim();
            if (trimmed.StartsWith("Time (s)", StringComparison.Ordinal))
                continue;

            var row = Row().Match(line);
            if (!row.Success)
            {
                state.InTable = false;
                continue;
            }

            var seconds = Seconds(row.Groups[1].Value);
            var name = row.Groups[3].Value;
            var comma = name.IndexOf(", Version=", StringComparison.Ordinal);
            if (comma >= 0)
            {
                state.Assembly = name[..comma];
                if (state.Assembly == ChaffAssembly)
                    totals.ChaffSeconds += seconds;
                continue;
            }

            if (state.Assembly != ChaffAssembly)
                continue;

            var paren = name.IndexOf(" (", StringComparison.Ordinal);
            var analyzer = paren >= 0 ? name[..paren] : name;
            var rules = paren >= 0 ? name[(paren + 2)..].TrimEnd(')') : "";
            if (!totals.Analyzers.TryGetValue(analyzer, out var entry))
                totals.Analyzers[analyzer] = entry = new AnalyzerTime { Analyzer = analyzer, Rules = rules };
            entry.Seconds += seconds;
        }
    }

    // "<0.001" means below the table's resolution: count it as zero rather than invent a value.
    private static double Seconds(string value) =>
        value.StartsWith('<') ? 0 : double.Parse(value, CultureInfo.InvariantCulture);
}
