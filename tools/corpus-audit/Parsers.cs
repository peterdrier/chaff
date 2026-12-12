using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CorpusAudit;

internal sealed class SarifReader(string repoDir, RepoResult result)
{
    // Compiler diagnostics that mean an analyzer crashed or failed to load.
    private static readonly HashSet<string> ExceptionIds = ["AD0001", "AD0002", "CS8032", "CS8033", "CS8784", "CS8785", "CS9057"];
    private readonly Dictionary<(string Rule, string? Path, int Line, int Column, string Message), Finding> findings = new();
    private readonly HashSet<(string Name, string Hash)> projects = new();
    private readonly HashSet<string> compilations = new(StringComparer.Ordinal);
    private readonly HashSet<(string Compilation, string Rule, string Message, string? Path, int Line)> analyzerExceptions = new();

    private sealed record Diagnostic(string RuleId, string Message, string? FilePath, int Line, int Column, string Level, bool Suppressed);

    /// <summary>Checks each target independently even when two targets build the same referenced project.</summary>
    public bool ReadTarget(TargetResult target)
    {
        var dir = target.SarifDir ?? throw new InvalidOperationException("Target SARIF directory was not set.");
        var expected = Directory.EnumerateFiles(dir, "*.expected").Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.Ordinal);
        target.ExpectedCompilations = expected.Count;
        var errorsBefore = result.Errors.Count;
        if (expected.Count == 0)
            result.Errors.Add($"build {target.Target}: no expected C# compilations recorded.");

        foreach (var file in Directory.EnumerateFiles(dir, "*.sarif").Order(StringComparer.Ordinal))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            expected.Remove(stem);
            try
            {
                var separator = stem.LastIndexOf("__", StringComparison.Ordinal);
                var frameworkSeparator = separator > 0 ? stem[..separator].LastIndexOf("__", StringComparison.Ordinal) : -1;
                if (frameworkSeparator < 1 || separator + 2 == stem.Length)
                    throw new JsonException("Unexpected compilation log filename.");
                var project = stem[..frameworkSeparator];
                var framework = stem[(frameworkSeparator + 2)..separator];
                var compilation = framework.Length > 0 ? $"{project} ({framework})" : project;

                var (diagnostics, chaffRan) = ReadLog(file);
                target.ValidCompilations++;
                compilations.Add(stem);
                projects.Add((project, stem[(separator + 2)..]));
                if (chaffRan)
                    target.CompilationsWithChaff++;
                else
                    result.Errors.Add($"build {target.Target}: missing Chaff analyzer evidence for {stem}.");

                foreach (var diagnostic in diagnostics)
                    AddResult(diagnostic, project, compilation, stem);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
            {
                result.Errors.Add($"build {target.Target}: malformed SARIF {Path.GetFileName(file)}: {e.Message}");
            }
        }

        foreach (var missing in expected.Order(StringComparer.Ordinal))
            result.Errors.Add($"build {target.Target}: missing SARIF for {missing}.");
        return result.Errors.Count == errorsBefore;
    }

    private (List<Diagnostic> Diagnostics, bool ChaffRan) ReadLog(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(file));
        var root = document.RootElement;
        var runs = root.GetProperty("runs");
        if (root.GetProperty("version").GetString() != "2.1.0" || runs.GetArrayLength() != 1)
            throw new JsonException("Expected a SARIF 2.1.0 log with one compiler run.");

        var run = runs[0];
        var driver = run.GetProperty("tool").GetProperty("driver");
        if (string.IsNullOrWhiteSpace(driver.GetProperty("name").GetString()))
            throw new JsonException("Missing compiler driver name.");

        var chaffRan = false;
        if (driver.TryGetProperty("rules", out var rules))
        {
            foreach (var rule in rules.EnumerateArray())
            {
                var id = RequiredString(rule, "id");
                if (id.StartsWith("SLOP", StringComparison.Ordinal)
                    && rule.TryGetProperty("properties", out var properties)
                    && properties.TryGetProperty("executionTimeInSeconds", out var time)
                    && double.TryParse(time.GetString()?.TrimStart('<'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
                    && double.IsFinite(seconds))
                    chaffRan = true;
            }
        }

        var diagnostics = new List<Diagnostic>();
        if (run.TryGetProperty("results", out var results))
        {
            foreach (var item in results.EnumerateArray())
            {
                var id = RequiredString(item, "ruleId");
                var message = RequiredString(item.GetProperty("message"), "text");
                var (filePath, line, column) = ReadLocation(item, repoDir);
                var level = item.TryGetProperty("level", out var value) ? value.GetString() ?? "" : "";
                var suppressed = item.TryGetProperty("suppressions", out var suppressions) && suppressions.GetArrayLength() > 0;
                diagnostics.Add(new Diagnostic(id, message, filePath, line, column, level, suppressed));
            }
        }
        return (diagnostics, chaffRan);
    }

    private static string RequiredString(JsonElement element, string property) =>
        element.GetProperty(property).GetString() ?? throw new JsonException($"Missing {property} value.");

    public void Complete()
    {
        result.Compilations = compilations.Count;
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

    private void AddResult(Diagnostic diagnostic, string project, string compilation, string stem)
    {
        var (ruleId, message, filePath, line, column, level, suppressed) = diagnostic;

        if (ExceptionIds.Contains(ruleId))
        {
            if (!analyzerExceptions.Add((stem, ruleId, message, filePath, line)))
                return;
            if (message.Contains("Chaff.", StringComparison.OrdinalIgnoreCase))
                result.ChaffExceptions.Add(new AnalyzerException { Repo = result.Name, Project = compilation, RuleId = ruleId, Message = message, FilePath = filePath, Line = filePath is null ? null : line });
            else
                result.ThirdPartyAnalyzerExceptions++;
            return;
        }

        if (!ruleId.StartsWith("SLOP", StringComparison.Ordinal))
            return;

        // Multi-targeted projects and linked files compile the same line more than once: keep one finding, list every compilation.
        // Merge suppression state order-independently: if any compilation reports it unsuppressed, count it as unsuppressed.
        var key = (ruleId, filePath, line, column, message);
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
            Level = level,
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
            var relative = Path.GetRelativePath(repoDir, Path.GetFullPath(path, repoDir));
            if (relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative))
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
