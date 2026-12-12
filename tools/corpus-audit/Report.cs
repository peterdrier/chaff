using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CorpusAudit;

internal static class Report
{
    public static void Write(Options options, List<Rule> rules, List<RepoResult> results, string chaffVersion, string chaffCommit, string chaffSha256)
    {
        var built = results.Where(r => r.Compilations > 0).ToList();
        var timedLoc = built.Where(r => r.Timing.Compilations > 0).Sum(r => r.Loc);
        var compilations = built.Sum(r => r.Timing.Compilations);
        var chaffSeconds = built.Sum(r => r.Timing.ChaffSeconds);
        var allSeconds = built.Sum(r => r.Timing.AllAnalyzersSeconds);

        var timing = built.SelectMany(r => r.Timing.Analyzers.Values)
            .GroupBy(a => a.Analyzer, StringComparer.Ordinal)
            .Select(g =>
            {
                var seconds = g.Sum(a => a.Seconds);
                return new
                {
                    analyzer = g.Key,
                    rules = g.First().Rules,
                    seconds = Math.Round(seconds, 3),
                    msPerCompilation = Math.Round(Ratio(seconds * 1000, compilations), 3),
                    msPerKloc = Math.Round(Ratio(seconds * 1000, timedLoc / 1000.0), 3),
                    percentOfChaff = Math.Round(Ratio(seconds * 100, chaffSeconds), 1),
                    percentOfAllAnalyzers = Math.Round(Ratio(seconds * 100, allSeconds), 2),
                };
            })
            .OrderByDescending(a => a.seconds).ThenBy(a => a.analyzer, StringComparer.Ordinal)
            .ToList();

        var ruleTotals = rules.ToDictionary(
            r => r.Id,
            r => new
            {
                enabled = r.Enabled,
                optIn = r.OptIn,
                count = results.Sum(x => x.RuleCounts.GetValueOrDefault(r.Id)),
                byRepo = results.Where(x => x.RuleCounts.ContainsKey(r.Id)).ToDictionary(x => x.Name, x => x.RuleCounts[r.Id]),
            });

        var exceptions = results.SelectMany(r => r.ChaffExceptions).ToList();
        var summary = new
        {
            chaffVersion,
            chaffCommit,
            chaffSha256,
            generatedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            configuration = options.Configuration,
            includeOptIn = options.IncludeOptIn,
            workDir = options.WorkDir,
            totals = new
            {
                repos = results.Count,
                reposBuilt = results.Count(r => r.Status == "ok"),
                reposPartial = results.Count(r => r.Status == "partial"),
                reposFailed = results.Count(r => r.Status == "failed"),
                csFiles = built.Sum(r => r.CsFiles),
                loc = built.Sum(r => r.Loc),
                compilations = built.Sum(r => r.Compilations),
                findings = results.Sum(r => r.Findings),
                suppressedFindings = results.Sum(r => r.SuppressedFindings),
                chaffAnalyzerExceptions = exceptions.Count,
                thirdPartyAnalyzerExceptions = results.Sum(r => r.ThirdPartyAnalyzerExceptions),
                buildSeconds = Math.Round(results.Sum(r => r.BuildSeconds), 1),
                chaffAnalyzerSeconds = Math.Round(chaffSeconds, 3),
                allAnalyzerSeconds = Math.Round(allSeconds, 3),
            },
            rules = ruleTotals,
            analyzerExceptions = exceptions,
            analyzerTiming = timing,
            repos = results,
        };

        File.WriteAllText(Path.Combine(options.OutDir, "summary.json"), JsonSerializer.Serialize(summary, Json.Options));

        var byRule = Path.Combine(options.OutDir, "findings-by-rule");
        Directory.CreateDirectory(byRule);
        foreach (var rule in rules)
        {
            var findings = results.SelectMany(r => r.FindingList).Where(f => f.RuleId == rule.Id).ToList();
            File.WriteAllText(Path.Combine(byRule, rule.Id + ".json"), JsonSerializer.Serialize(findings, Json.Options));
        }

        var md = new StringBuilder();
        md.AppendLine("# Chaff corpus audit").AppendLine();
        md.AppendLine($"Chaff {chaffVersion} (`{chaffCommit[..12]}`), {summary.generatedUtc}, configuration {options.Configuration}, opt-in rules {(options.IncludeOptIn ? "enabled" : "disabled")}.").AppendLine();
        md.AppendLine($"Analyzer DLL SHA-256 `{chaffSha256}`.").AppendLine();
        md.AppendLine($"- **Repos:** {summary.totals.reposBuilt} built, {summary.totals.reposPartial} partial, {summary.totals.reposFailed} failed, of {results.Count}");
        md.AppendLine($"- **Source:** {summary.totals.loc:N0} lines in {summary.totals.csFiles:N0} tracked .cs files; {summary.totals.compilations:N0} compilations");
        md.AppendLine($"- **Findings:** {summary.totals.findings:N0} ({summary.totals.suppressedFindings:N0} suppressed in source, not counted)");
        md.AppendLine($"- **Chaff analyzer exceptions (AD0001 and load failures):** {exceptions.Count}");
        md.AppendLine($"- **Analyzer time:** Chaff {chaffSeconds:F2}s of {allSeconds:F2}s for all analyzers ({Ratio(chaffSeconds * 100, allSeconds):F1}%), {Ratio(chaffSeconds * 1000, timedLoc / 1000.0):F2} ms/KLOC");
        md.AppendLine();

        md.AppendLine("## Repos").AppendLine();
        md.AppendLine("| Repo | Category | Status | SDK | Projects | Compilations | .cs files | LOC | Restore s | Build s | Findings |");
        md.AppendLine("|---|---|---|---|--:|--:|--:|--:|--:|--:|--:|");
        foreach (var r in results)
            md.AppendLine($"| [{r.Name}]({r.Repo}/tree/{r.Commit}) | {r.Category} | {r.Status} | {r.SdkVersion} | {r.Projects} | {r.Compilations} | {r.CsFiles:N0} | {r.Loc:N0} | {r.RestoreSeconds:F0} | {r.BuildSeconds:F0} | {r.Findings:N0} |");
        md.AppendLine();

        md.AppendLine("## Findings per rule").AppendLine();
        md.AppendLine("| Rule | State | Total | Per 100 KLOC | Top repos |");
        md.AppendLine("|---|---|--:|--:|---|");
        foreach (var (id, t) in ruleTotals)
        {
            var state = !t.enabled ? "off (opt-in)" : t.optIn ? "opt-in, on" : "on";
            var top = string.Join(", ", t.byRepo.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(4).Select(p => $"{p.Key} {p.Value}"));
            md.AppendLine($"| {id} | {state} | {t.count:N0} | {Ratio(t.count * 100_000.0, summary.totals.loc):F1} | {top} |");
        }

        md.AppendLine();
        md.AppendLine("### Repo × rule").AppendLine();
        var enabled = rules.Where(r => r.Enabled).Select(r => r.Id).ToList();
        md.AppendLine("| Repo | " + string.Join(" | ", enabled.Select(id => id[4..])) + " |");
        md.AppendLine("|---|" + string.Concat(enabled.Select(_ => "--:|")));
        foreach (var r in results)
            md.AppendLine($"| {r.Name} | " + string.Join(" | ", enabled.Select(id => r.RuleCounts.GetValueOrDefault(id).ToString(CultureInfo.InvariantCulture))) + " |");
        md.AppendLine();

        md.AppendLine("## Analyzer exceptions").AppendLine();
        if (exceptions.Count == 0)
            md.AppendLine($"None from Chaff. ({summary.totals.thirdPartyAnalyzerExceptions} from other analyzers, not listed.)");
        // One line each; the stack traces are in summary.json.
        foreach (var e in exceptions)
        {
            var location = e.FilePath is null ? "" : $" {e.FilePath}:{e.Line}";
            var context = e.Message.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("ISymbol:", StringComparison.Ordinal) || l.StartsWith("SyntaxTree:", StringComparison.Ordinal));
            md.AppendLine($"- **{e.RuleId}** {e.Repo} / {e.Project}{location}: {e.Message.Split('\n')[0].Trim()} {string.Join(" ", context)}");
        }
        md.AppendLine();

        md.AppendLine("## Analyzer time (ReportAnalyzer)").AppendLine();
        md.AppendLine($"Summed over {compilations:N0} compilations and {timedLoc:N0} LOC. Times under 1 ms per compilation are reported by the compiler as `<0.001` and counted as zero.").AppendLine();
        md.AppendLine("| # | Analyzer | Rules | Total s | ms / compilation | ms / KLOC | % of Chaff | % of all analyzers |");
        md.AppendLine("|--:|---|---|--:|--:|--:|--:|--:|");
        var rank = 0;
        foreach (var a in timing)
            md.AppendLine($"| {++rank} | {a.analyzer} | {a.rules} | {a.seconds:F3} | {a.msPerCompilation:F3} | {a.msPerKloc:F3} | {a.percentOfChaff:F1} | {a.percentOfAllAnalyzers:F2} |");
        md.AppendLine();

        var failures = results.Where(r => r.Errors.Count > 0).ToList();
        if (failures.Count > 0)
        {
            md.AppendLine("## Build problems").AppendLine();
            foreach (var r in failures)
            {
                md.AppendLine($"### {r.Name} ({r.Status})").AppendLine();
                foreach (var e in r.Errors.Take(10))
                    md.AppendLine($"- `{e.Replace('`', '\'')}`");
                md.AppendLine();
            }
        }

        md.AppendLine("## Files").AppendLine();
        md.AppendLine("- `summary.json`: everything above, machine-readable");
        md.AppendLine("- `findings-by-rule/SLOPxxxx.json`: every finding with ±6 lines of source context");
        md.AppendLine($"- Logs, binlogs and raw SARIF: `{options.WorkDir}` (`_logs/`, `_sarif/`)");
        File.WriteAllText(Path.Combine(options.OutDir, "summary.md"), md.ToString());
    }

    private static double Ratio(double numerator, double denominator) => denominator > 0 ? numerator / denominator : 0;
}
