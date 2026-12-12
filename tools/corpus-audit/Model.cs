using System.Text.Json;
using System.Text.Json.Serialization;

namespace CorpusAudit;

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Findings hold source code: keep <, > and quotes readable. The output is a local file, never HTML.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}

internal sealed class Manifest
{
    public List<CorpusEntry> Repos { get; set; } = [];
}

internal sealed class CorpusEntry
{
    public required string Name { get; set; }
    public required string Repo { get; set; }
    public required string Commit { get; set; }
    public required string Category { get; set; }

    /// <summary>Solutions or projects to build, relative to the repo root, in order.</summary>
    public required List<string> Targets { get; set; }

    /// <summary>When set, global.json's sdk section is pinned to this version (rollForward latestFeature) for the build, then restored.</summary>
    public string? Sdk { get; set; }

    public List<string> BuildArgs { get; set; } = [];
    public string? Notes { get; set; }
}

internal sealed record Rule(string Id, bool OptIn, bool Enabled);

internal sealed class Finding
{
    public required string Repo { get; init; }
    public required string Project { get; init; }
    public required List<string> Projects { get; init; }
    public required string RuleId { get; init; }
    public required string Level { get; init; }
    public required string Message { get; init; }
    public required string FilePath { get; init; }
    public int Line { get; init; }
    public int Column { get; init; }
    public bool Suppressed { get; set; }
    public int ContextStartLine { get; set; }
    public string[] ContextLines { get; set; } = [];
}

internal sealed class AnalyzerException
{
    public required string Repo { get; init; }
    public required string Project { get; init; }
    public required string RuleId { get; init; }
    public required string Message { get; init; }
    public string? FilePath { get; init; }
    public int? Line { get; init; }
}

internal sealed class AnalyzerTime
{
    public required string Analyzer { get; init; }
    public required string Rules { get; init; }
    public double Seconds { get; set; }
}

/// <summary>ReportAnalyzer totals summed over every compilation of one repo.</summary>
internal sealed class TimingTotals
{
    public int Compilations { get; set; }
    public double AllAnalyzersSeconds { get; set; }
    public double ChaffSeconds { get; set; }
    public SortedDictionary<string, AnalyzerTime> Analyzers { get; } = new(StringComparer.Ordinal);
}

internal sealed class RepoResult
{
    public required string Name { get; init; }
    public required string Repo { get; init; }
    public required string Commit { get; init; }
    public required string Category { get; init; }
    public string Status { get; set; } = "failed";
    public string? SdkVersion { get; set; }
    public int Compilations { get; set; }
    public int Projects { get; set; }
    public int CsFiles { get; set; }
    public long Loc { get; set; }
    public double RestoreSeconds { get; set; }
    public double BuildSeconds { get; set; }
    public int Findings { get; set; }
    public int SuppressedFindings { get; set; }
    public SortedDictionary<string, int> RuleCounts { get; } = new(StringComparer.Ordinal);
    public int ThirdPartyAnalyzerExceptions { get; set; }
    public List<string> Errors { get; } = [];
    public List<string> Logs { get; } = [];
    public List<TargetResult> Targets { get; } = [];

    [JsonIgnore] public TimingTotals Timing { get; } = new();
    [JsonIgnore] public List<Finding> FindingList { get; } = [];
    [JsonIgnore] public List<AnalyzerException> ChaffExceptions { get; } = [];
}

internal sealed class TargetResult
{
    public required string Target { get; init; }
    public string? SarifDir { get; set; }
    public int ExpectedCompilations { get; set; }
    public int ValidCompilations { get; set; }
    public int CompilationsWithChaff { get; set; }
}
