using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CorpusAudit;

internal sealed class Audit(Options options)
{
    private const int ContextRadius = 6;

    public int Run()
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(options.Manifest), Json.Options)
            ?? throw new InvalidOperationException("Empty manifest " + options.Manifest);
        var entries = manifest.Repos;
        if (options.Repos is not null)
        {
            var unknown = options.Repos.Where(r => !entries.Any(e => e.Name.Equals(r, StringComparison.OrdinalIgnoreCase))).ToList();
            if (unknown.Count > 0)
                throw new ArgumentException("Not in the manifest: " + string.Join(", ", unknown));
            entries = entries.Where(e => options.Repos.Contains(e.Name)).ToList();
        }
        if (entries.Count == 0)
            throw new ArgumentException("No corpus repositories selected.");
        foreach (var entry in entries)
        {
            if (!Regex.IsMatch(entry.Name, @"^[a-zA-Z0-9][a-zA-Z0-9._-]*$") || Path.GetFileName(entry.Name) != entry.Name
                || entry.Name.EndsWith('.'))
                throw new ArgumentException($"Invalid corpus repository name '{entry.Name}'.");
            if (entry.Targets.Count == 0)
                throw new ArgumentException($"{entry.Name} needs at least one build target.");
        }
        if (entries.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
            throw new ArgumentException("Corpus repository names must be unique.");
        if (options.CompareDir is not null && SameDirectory(options.CompareDir, options.OutDir))
            throw new ArgumentException("The comparison report and output must use different directories.");
        var comparison = options.CompareDir is null ? null : Comparison.Read(options.CompareDir);

        Directory.CreateDirectory(options.WorkDir);
        Directory.CreateDirectory(options.OutDir);
        var rules = LoadRules();
        var (overlay, chaffSha256) = PrepareOverlay(rules);

        var results = new List<RepoResult>();
        foreach (var entry in entries)
        {
            Console.WriteLine($"[{results.Count + 1}/{entries.Count}] {entry.Name}");
            var result = new RepoResult { Name = entry.Name, Repo = entry.Repo, Commit = entry.Commit, Category = entry.Category };
            try
            {
                AuditRepo(entry, overlay, result);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or JsonException or UnauthorizedAccessException or FormatException)
            {
                result.Status = "failed";
                result.Errors.Add(e.Message);
            }

            Console.WriteLine($"    {result.Status}: {result.Compilations} compilations, {result.Findings} findings, {result.ChaffExceptions.Count} Chaff exceptions, build {result.BuildSeconds:F0}s");
            results.Add(result);
        }

        var chaffVersion = Regex.Match(File.ReadAllText(Path.Combine(options.ChaffRoot, "Directory.Build.props")), "<Version>(.*?)</Version>").Groups[1].Value;
        var chaffCommit = Shell.Git(options.ChaffRoot, "rev-parse", "HEAD");
        Report.Write(options, rules, results, chaffVersion, chaffCommit, chaffSha256);
        comparison?.Write(options.OutDir, results);
        Console.WriteLine("Summary: " + Path.Combine(options.OutDir, "summary.md"));

        return results.All(r => r.Status == "ok") && results.All(r => r.ChaffExceptions.Count == 0) ? 0 : 1;
    }

    private static bool SameDirectory(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Rule IDs and default states come from the release-tracking files, so the harness never drifts from the analyzers.</summary>
    private List<Rule> LoadRules()
    {
        var severities = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { "AnalyzerReleases.Shipped.md", "AnalyzerReleases.Unshipped.md" })
        {
            var removed = false;
            foreach (var line in File.ReadLines(Path.Combine(options.ChaffRoot, "src", "Chaff.Analyzers", name)))
            {
                if (line.StartsWith("###", StringComparison.Ordinal))
                    removed = line.Contains("Removed", StringComparison.Ordinal);
                var cells = line.Split('|').Select(c => c.Trim()).ToArray();
                if (cells.Length < 3 || !Regex.IsMatch(cells[0], @"^SLOP\d{4}$"))
                    continue;
                if (removed)
                    severities.Remove(cells[0]);
                else
                    severities[cells[0]] = cells[2];
            }
        }

        return severities.Select(s =>
        {
            var optIn = s.Value == "Disabled";
            return new Rule(s.Key, optIn, Enabled: !optIn || options.IncludeOptIn);
        }).ToList();
    }

    /// <summary>
    /// Builds Chaff.Analyzers and writes the MSBuild overlay that every target build imports through
    /// CustomAfterMicrosoftCommonTargets: the analyzer, a global config raising the rules to warning, and a per-compilation SARIF log.
    /// The analyzer is copied to a folder named by its hash, so a long-lived compiler server never runs a stale copy.
    /// </summary>
    private (string Path, string ChaffSha256) PrepareOverlay(List<Rule> rules)
    {
        Console.WriteLine("Building Chaff.Analyzers (Release)");
        var project = Path.Combine(options.ChaffRoot, "src", "Chaff.Analyzers", "Chaff.Analyzers.csproj");
        var build = Shell.Run("dotnet", ["build", project, "-c", "Release", "-nologo", "-v:q"], options.ChaffRoot);
        if (build.ExitCode != 0)
            throw new InvalidOperationException("Chaff.Analyzers build failed:\n" + build.Output);

        var dll = Path.Combine(options.ChaffRoot, "src", "Chaff.Analyzers", "bin", "Release", "netstandard2.0", "Chaff.Analyzers.dll");
        var analyzerBytes = File.ReadAllBytes(dll);
        var hash = Convert.ToHexString(SHA256.HashData(analyzerBytes)).ToLowerInvariant();
        var dir = Path.Combine(options.WorkDir, "_chaff", hash);
        Directory.CreateDirectory(dir);
        var analyzer = Path.Combine(dir, "Chaff.Analyzers.dll");
        File.WriteAllBytes(analyzer, analyzerBytes);

        var config = Path.Combine(dir, options.IncludeOptIn ? "chaff-all.globalconfig" : "chaff-default.globalconfig");
        File.WriteAllLines(config, new[] { "is_global = true", "global_level = 1000" }
            .Concat(rules.Where(r => r.Enabled).Select(r => $"dotnet_diagnostic.{r.Id}.severity = warning")));

        var overlay = Path.Combine(dir, Path.GetFileNameWithoutExtension(config) + ".targets");
        File.WriteAllText(overlay, $"""
            <Project>
              <!-- Written by tools/corpus-audit. ChaffSarifDir is passed on the command line. -->
              <PropertyGroup Condition="'$(Language)' == 'C#'">
                <RunAnalyzers>true</RunAnalyzers>
                <RunAnalyzersDuringBuild>true</RunAnalyzersDuringBuild>
                <ChaffCompilation>$(ChaffSarifDir)/$(MSBuildProjectName)__$(TargetFramework)__$([MSBuild]::StableStringHash($(MSBuildProjectFullPath)))</ChaffCompilation>
                <ErrorLog>$(ChaffCompilation).sarif,version=2.1</ErrorLog>
              </PropertyGroup>
              <ItemGroup Condition="'$(Language)' == 'C#'">
                <Analyzer Include="{System.Security.SecurityElement.Escape(analyzer)}" />
                <!-- EditorConfigFiles, not GlobalAnalyzerConfigFiles: the SDK folds the latter in at evaluation time, before this file loads. -->
                <EditorConfigFiles Include="{System.Security.SecurityElement.Escape(config)}" />
              </ItemGroup>
              <Target Name="ChaffRecordExpectedCompilation" BeforeTargets="CoreCompile"
                      Condition="'$(Language)' == 'C#' And '$(DesignTimeBuild)' != 'true'">
                <Touch Files="$(ChaffCompilation).expected" AlwaysCreate="true" />
              </Target>
            </Project>
            """);
        return (overlay, hash);
    }

    private void AuditRepo(CorpusEntry entry, string overlay, RepoResult result)
    {
        var repoDir = Path.Combine(options.WorkDir, entry.Name);
        Checkout(entry, repoDir);
        CountSource(repoDir, result);

        var sarifRoot = Path.Combine(options.WorkDir, "_sarif", entry.Name, Guid.NewGuid().ToString("N"));
        var logDir = Path.Combine(options.WorkDir, "_logs");
        Directory.CreateDirectory(logDir);

        string[] common =
        [
            "-nologo", "-p:TreatWarningsAsErrors=false", "-p:CodeAnalysisTreatWarningsAsErrors=false",
            "-p:MSBuildTreatWarningsAsErrors=false", "-p:NuGetAudit=false", "-p:DisableGitVersionTask=true",
            .. entry.BuildArgs,
        ];
        var timeout = TimeSpan.FromMinutes(options.TimeoutMinutes);
        var ok = true;
        var sarif = new SarifReader(repoDir, result);
        using (SdkPin.Apply(repoDir, entry.Sdk))
        {
            result.SdkVersion = Shell.Run("dotnet", ["--version"], repoDir).Output.Trim();
            for (var i = 0; i < entry.Targets.Count; i++)
            {
                var target = entry.Targets[i];
                var targetResult = new TargetResult { Target = target };
                result.Targets.Add(targetResult);
                var stem = Path.Combine(logDir, entry.Targets.Count == 1 ? entry.Name : $"{entry.Name}-{i + 1}");

                var restore = Shell.Run("dotnet", ["restore", target, "-v:m", .. common], repoDir, stem + ".restore.log", timeout);
                result.RestoreSeconds += restore.Elapsed.TotalSeconds;
                result.Logs.Add(stem + ".restore.log");
                if (restore.ExitCode != 0)
                {
                    ok = false;
                    result.Errors.AddRange(ErrorLines(restore, $"restore {target}"));
                    continue;
                }

                var sarifDir = Path.Combine(sarifRoot, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                Directory.CreateDirectory(sarifDir);
                targetResult.SarifDir = sarifDir;
                File.Delete(stem + ".build.log");
                var build = Shell.Run("dotnet",
                [
                    "build", target, "--no-restore", "--no-incremental", "-c", options.Configuration, "-m", "-nodeReuse:false",
                    "-v:m", "-clp:ErrorsOnly", "-p:ReportAnalyzer=true", $"-p:CustomAfterMicrosoftCommonTargets={overlay}",
                    $"-p:ChaffSarifDir={sarifDir}", $"-bl:{stem}.binlog", $"-flp:verbosity=detailed;logfile={stem}.build.log;encoding=utf-8",
                    .. common,
                ], repoDir, stem + ".console.log", timeout);
                result.BuildSeconds += build.Elapsed.TotalSeconds;
                result.Logs.AddRange([stem + ".console.log", stem + ".binlog"]);
                if (build.ExitCode != 0)
                {
                    ok = false;
                    result.Errors.AddRange(ErrorLines(build, $"build {target}"));
                }
                ok &= sarif.ReadTarget(targetResult);

                // The detailed text log runs to gigabytes on large repos; the binlog holds the same events.
                if (File.Exists(stem + ".build.log"))
                {
                    AnalyzerReportParser.Parse(stem + ".build.log", result.Timing);
                    File.Delete(stem + ".build.log");
                }
            }
        }

        sarif.Complete();
        AddContext(repoDir, result.FindingList);
        ok &= result.ChaffExceptions.Count == 0;
        result.Status = ok ? "ok" : result.Compilations > 0 ? "partial" : "failed";
    }

    private static IEnumerable<string> ErrorLines(ProcessResult run, string step)
    {
        if (run.TimedOut)
            return [$"{step}: timed out after {run.Elapsed.TotalMinutes:F0} min"];
        var errors = run.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Distinct().Take(15).ToList();
        return errors.Count > 0 ? errors.Select(e => $"{step}: {e}") : [$"{step}: exit code {run.ExitCode}"];
    }

    internal static void Checkout(CorpusEntry entry, string repoDir)
    {
        if (!Directory.Exists(Path.Combine(repoDir, ".git")))
        {
            if (Directory.Exists(repoDir) && Directory.EnumerateFileSystemEntries(repoDir).Any())
                throw new InvalidOperationException($"{repoDir} exists but is not a git checkout.");
            Directory.CreateDirectory(repoDir);
            Shell.Git(repoDir, "init", "-q");
            Shell.Git(repoDir, "remote", "add", "origin", entry.Repo);
        }

        var head = Shell.Run("git", ["rev-parse", "--verify", "HEAD"], repoDir).Output.Trim();
        var status = Shell.Git(repoDir, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none");
        if (status.Length > 0 && !(head == entry.Commit && entry.Sdk is not null && status == "?? global.json\0"))
            throw new InvalidOperationException($"{repoDir} has local changes. Use a clean checkout or another work directory.");

        if (head != entry.Commit)
        {
            Console.WriteLine($"    fetching {entry.Repo} @ {entry.Commit[..Math.Min(12, entry.Commit.Length)]}");
            Shell.Git(repoDir, "fetch", "-q", "--depth", "1", "origin", entry.Commit);
            Shell.Git(repoDir, "checkout", "-q", "--no-overwrite-ignore", "--detach", "FETCH_HEAD");
        }

        if (File.Exists(Path.Combine(repoDir, ".gitmodules")))
        {
            // Existing submodules can contain ignored local files, so only initialize missing checkouts here.
            var submodules = Shell.Run("git", ["submodule", "status", "--recursive"], repoDir);
            if (submodules.ExitCode != 0 || submodules.Output.Split('\n').Any(line => line.StartsWith('+') || line.StartsWith('U')))
                throw new InvalidOperationException($"{repoDir} has submodules that need attention. Use another work directory.");
            Shell.Git(repoDir, "submodule", "update", "-q", "--init", "--recursive", "--checkout", "--depth", "1");
        }

        head = Shell.Git(repoDir, "rev-parse", "HEAD");
        if (head != entry.Commit)
            throw new InvalidOperationException($"{entry.Name} is at {head}, expected {entry.Commit}.");
    }

    private static void CountSource(string repoDir, RepoResult result)
    {
        foreach (var file in Shell.Git(repoDir, "ls-files", "-z", "--", "*.cs").Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.Combine(repoDir, file.Trim());
            if (!File.Exists(path))
                continue;
            result.CsFiles++;
            result.Loc += File.ReadLines(path).LongCount();
        }
    }

    private static void AddContext(string repoDir, List<Finding> findings)
    {
        var cache = new Dictionary<string, string[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var finding in findings)
        {
            if (finding.Line <= 0 || finding.FilePath.Length == 0)
                continue;
            var path = Path.IsPathRooted(finding.FilePath) ? finding.FilePath : Path.Combine(repoDir, finding.FilePath);
            if (!cache.TryGetValue(path, out var lines))
                cache[path] = lines = File.Exists(path) ? File.ReadAllLines(path) : null;
            if (lines is null || finding.Line > lines.Length)
                continue;

            var start = Math.Max(1, finding.Line - ContextRadius);
            var end = Math.Min(lines.Length, finding.Line + ContextRadius);
            finding.ContextStartLine = start;
            finding.ContextLines = lines[(start - 1)..end];
        }
    }
}
