# Corpus audit

Builds a pinned corpus of open-source C# repos with the local Chaff analyzers injected, and reports every SLOP finding, every analyzer exception, and per-analyzer cost from `ReportAnalyzer`. Use it to find false positives before a release and to catch analyzer slowdowns.

`dotnet test` runs the harness regression tests with disposable repositories and synthetic logs. The harness is separate from the Chaff package.

## Run

```bash
dotnet run --project tools/corpus-audit -c Release -- --include-opt-in --out-dir artifacts/corpus-baseline
```

| Option | Default | Meaning |
|---|---|---|
| `--repos a,b` | all | Audit only these `corpus.json` entries, by name |
| `--out-dir <dir>` | `%TEMP%/chaff-corpus-results` | Where the reports go |
| `--compare <report-dir>` | off | Write a findings diff against an earlier report |
| `--work-dir <dir>` | `%TEMP%/chaff-corpus-repos` | Clones, plus `_logs/` (console logs, binlogs) and `_sarif/` |
| `--include-opt-in` | off | Also enable the rules that ship disabled (SLOP0013, SLOP0014) |
| `--manifest <path>` | `tools/corpus-audit/corpus.json` | Corpus to audit |
| `--configuration <name>` | `Debug` | Build configuration for the target repos |
| `--timeout-minutes <n>` | `30` | Per-build timeout |

For a quick smoke run, pass `--repos Scrutor` (about 10 s once cloned). Exit code 0 requires every target to build and to produce valid SARIF with evidence that Chaff ran, with no Chaff analyzer exceptions or load failures. A compilation can pass with zero SLOP findings.

To compare two builds, keep the manifest, pinned source commits and opt-in setting the same. Write each report to a separate directory.

```bash
dotnet run --project tools/corpus-audit -c Release -- --include-opt-in --compare artifacts/corpus-baseline --out-dir artifacts/corpus-current
```

## What it does

1. Builds `src/Chaff.Analyzers` in Release and copies the DLL to `<work-dir>/_chaff/<hash>/`.
2. Writes an MSBuild overlay there, imported by every target build through `-p:CustomAfterMicrosoftCommonTargets`. For each C# project it adds the analyzer, a global config that raises every enabled SLOP rule to `warning`, and an `ErrorLog` SARIF file per compilation. It also forces `RunAnalyzers` on.
3. Shallow-fetches each repo at its pinned commit and reuses clean checkouts on later runs. It checks for staged, unstaged, and untracked changes before switching commits and asks Git to preserve ignored files that would be overwritten. An existing untracked `global.json` is allowed when the checkout is already at the requested commit and the entry specifies an SDK pin. For pinned entries the harness restores the original file bytes or absence after the build, including on build failure. An interrupted process can leave its temporary pin behind, so review any local changes before running again.
4. Runs `dotnet restore`, then `dotnet build --no-incremental` with `TreatWarningsAsErrors=false`, `ReportAnalyzer=true`, a binlog and a detailed text log. The harness reads the timing tables and deletes the text log, which can run to gigabytes. The binlog retains the same events.
5. Checks the fresh SARIF directory for each manifest target. Every target must record at least one C# compilation, and every recorded compilation must have a valid compiler SARIF log with timings for Chaff rules. A project shared by multiple targets is checked on every target and counted once per framework in the repository summary. Timing totals include every measured invocation.

Rule IDs and which rules are opt-in come from `src/Chaff.Analyzers/AnalyzerReleases.*.md`, so new rules are picked up without editing the tool.

## Output

- `summary.md`: per-repo build status, SDK, project and compilation counts, LOC, build time; findings per rule and per repo; every Chaff `AD0001` (and analyzer load failure); per-analyzer time ranked slowest first.
- `summary.json`: the same data, plus per-target compilation evidence and SARIF directories. Both summaries include the analyzer DLL's SHA-256 alongside the Chaff commit.
- `findings-by-rule/SLOPxxxx.json`: every finding with `repo`, `project`, `projects` (every compilation that reported it), `ruleId`, `message`, `filePath` (repo-relative), `line`, `column`, and `contextLines` (±6 lines from `contextStartLine`).
- When `--compare` is set, `comparison.md` and `comparison.json` contain added and removed findings grouped by repository and rule, with locations and recorded source lines. Use a separate output directory to preserve the earlier report. The comparison covers repositories with the same name and URL and successful measurements in both reports. It lists skipped repositories. Suppression changes appear as additions or removals of active findings. Moving a finding to another location also produces a removal and an addition.

Findings are deduplicated across target frameworks and linked files. Findings suppressed in source (`#pragma`, `SuppressMessage`) are kept with `suppressed: true` and left out of the counts. LOC is every line of every tracked `.cs` file, so ms/KLOC understates the per-compilation cost of multi-targeted repos.

## Corpus

`corpus.json` pins each repo to a commit:

```json
{ "name": "Scrutor", "repo": "https://github.com/khellang/Scrutor", "commit": "<sha>", "category": "di", "targets": ["Scrutor.sln"] }
```

Optional fields: `sdk` (pin global.json's SDK when the repo asks for one that isn't installed), `buildArgs` (extra MSBuild arguments), `notes`.

Every entry must restore and build on a stock Windows machine with the .NET 10 and 11 SDKs. To add or bump a repo, pin the commit from `git ls-remote <url> HEAD`, run `--repos <name>`, and keep the entry only if it reports `ok`.

### AI-assisted corpus

`corpus-ai.json` is a second manifest, in the same format, of recent (2025–2026) repos written with coding agents: each has a `CLAUDE.md`, `AGENTS.md`, `.claude/` or `.github/copilot-instructions.md`. `corpus.json` measures false positives on mature, mostly hand-written code; `corpus-ai.json` measures recall on the code Chaff targets, and is where to look for slop no rule catches yet.

```bash
dotnet run --project tools/corpus-audit -c Release -- --manifest tools/corpus-audit/corpus-ai.json --include-opt-in --out-dir artifacts/corpus-ai-baseline
```

Compare per-100-KLOC rates with the `corpus.json` run, not totals. PerformanceMonitor is about half the AI corpus's lines, so check the repo × rule table before trusting a pooled rate.
