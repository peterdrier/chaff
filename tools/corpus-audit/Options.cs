namespace CorpusAudit;

internal sealed class Options
{
    public const string Usage = """
        Usage: dotnet run --project tools/corpus-audit -c Release -- [options]

          --repos <a,b,...>        Audit only these corpus entries (by name). Default: all.
          --out-dir <dir>          Where summary.md, summary.json and findings-by-rule/ go.
                                   Default: %TEMP%/chaff-corpus-results
          --compare <report-dir>   Write a findings diff against a previous audit report.
          --work-dir <dir>         Where repos are cloned, and where logs, binlogs and SARIF go.
                                   Default: %TEMP%/chaff-corpus-repos
          --include-opt-in         Also enable the rules that ship disabled (SLOP0013, SLOP0014).
          --manifest <path>        Corpus manifest. Default: tools/corpus-audit/corpus.json
          --configuration <name>   Build configuration for the target repos. Default: Debug
          --timeout-minutes <n>    Per-build timeout. Default: 30
        """;

    public required string ChaffRoot { get; init; }
    public required string Manifest { get; set; }
    public string OutDir { get; set; } = Path.Combine(Path.GetTempPath(), "chaff-corpus-results");
    public string WorkDir { get; set; } = Path.Combine(Path.GetTempPath(), "chaff-corpus-repos");
    public string? CompareDir { get; set; }
    public HashSet<string>? Repos { get; set; }
    public bool IncludeOptIn { get; set; }
    public string Configuration { get; set; } = "Debug";
    public int TimeoutMinutes { get; set; } = 30;
    public bool Help { get; set; }

    public static Options Parse(string[] args)
    {
        var root = FindChaffRoot();
        var options = new Options { ChaffRoot = root, Manifest = Path.Combine(root, "tools", "corpus-audit", "corpus.json") };
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--repos": options.Repos = new(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase); break;
                case "--out-dir": options.OutDir = Path.GetFullPath(Value()); break;
                case "--work-dir": options.WorkDir = Path.GetFullPath(Value()); break;
                case "--compare": options.CompareDir = Path.GetFullPath(Value()); break;
                case "--include-opt-in": options.IncludeOptIn = true; break;
                case "--manifest": options.Manifest = Path.GetFullPath(Value()); break;
                case "--configuration": options.Configuration = Value(); break;
                case "--timeout-minutes": options.TimeoutMinutes = int.Parse(Value(), System.Globalization.CultureInfo.InvariantCulture); break;
                case "-h" or "--help": options.Help = true; break;
                default: throw new ArgumentException($"Unknown option '{args[i]}'.");
            }
        }

        return options;
    }

    private static string FindChaffRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Chaff.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("Run the harness from inside the Chaff repository (no Chaff.slnx above " + AppContext.BaseDirectory + ").");
    }
}
