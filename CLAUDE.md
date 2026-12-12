# Chaff

Roslyn analyzers for slop: code and comments that add bulk without adding meaning. Chaff's job is to give inference-based (agentic) development deterministic feedback in the build loop, so every rule must be explainable and every fix trustworthy.

## The autofix rule (overrides everything else)

**If an autofix could possibly introduce a bug, it fails automatically. If a fix can't be made perfect, ship the diagnostic with no autofix.**

- Judge each fixer by its **worst case**, not its average precision. "Right 99% of the time" is a failing fixer.
- Doc and comment edits can affect caller information such as `CallerLineNumber`. Preserve behavior, build warnings, and documentation meaning.
- When a diagnostic shape is only sometimes safe to fix, gate registration on a diagnostic property.
- Every fixer's limits are written down in its rule page under **What the code fix does**, including what it never does.
- If you cannot argue in one paragraph why a fix is always behaviour-preserving, remove the fix.

Past failures that shaped this rule (CBE audit, 547k lines):

- SLOP0011 removed configuration fallbacks and EF navigation guards, and broke the build five times. The remaining interpolation fix was removed after it changed captured argument expressions.
- SLOP0002 replaced a copied summary with `<inheritdoc />`. The edit could change documentation XML or alter a string in another build configuration.
- SLOP0003 changed when exceptions surface. Its fix was removed.
- SLOP0009 broke a friend assembly. The rule treats `InternalsVisibleTo` as making `internal` effectively public. Its fix was removed after a single edit could leave a required parameter after an optional parameter.

## Adding or changing a rule

Every rule needs all of these, in the same change:

1. The analyzer in `src/Chaff.Analyzers`, and the descriptor's `helpLinkUri: HelpLinks.For(id)`.
2. A page at `docs/rules/SLOPxxxx.md`, opening with a one-line `**Intent:**` (what the code should be, so a fix aims at the purpose rather than the letter of the rule), then what it flags, why it is slop, a flagged example, the better version, and what the code fix does (or why there is none). `RuleDocsTests` fails without it.
3. A row in `README.md`'s rule table.
4. An entry in `src/Chaff.Analyzers/AnalyzerReleases.Unshipped.md` for a new ID or a changed category or severity.
5. Tests in `tests/Chaff.Tests`: true positives, the false-positive shapes you know about, and for a fixer, the exact fixed output. Real-world false positives become regression tests.
6. A line in each `ChaffPreset` file under `src/Chaff.CodeFixes/buildTransitive/config/`: `strict` always, `warn` and `error` when the rule is on by default. `PresetTests` fails without it.

New IDs take the next free number. Never reuse or renumber an ID.

## Constraints

- Analyzers target `netstandard2.0` and Roslyn 4.8 (the .NET 8 SDK). Use no newer Roslyn APIs.
- Analyzers do no file or network IO (`EnforceExtendedAnalyzerRules`). They are deterministic: no clocks, no randomness, no models.
- Rules default to `Info` (suggestion). Users opt in to stricter levels. A rule against a habit some teams keep on purpose (SLOP0013 `#region`, SLOP0014 log-and-rethrow) ships disabled, and users opt in.
- Use only standard Roslyn diagnostic suppressions for existing code. Do not add Chaff-specific baselines, allowlists, or suppression mechanisms.
- Watch the cost. Chaff runs in every build: prefilter syntactically before calling `GetSymbolInfo`, and cache per-symbol work.
- `TreatWarningsAsErrors` is on. Keep the build at zero warnings.

## Delivering changes

Open a pull request against `main` for every completed change. Run the relevant checks, commit the changes, push the feature branch, and include the PR link in the handoff. If an external blocker prevents opening the PR, report the blocker and the branch state.

## Build, test, release

```bash
dotnet test
dotnet pack src/Chaff.CodeFixes -c Release -o artifacts
pwsh scripts/verify-package.ps1 -TargetFramework net10.0   # the packed .nupkg in a fresh consumer
```

`IdeFuzzTests` runs every analyzer over truncated and corrupted sources. A crash it finds becomes a regression test next to the rule's other tests.

### Versioning

Use Semantic Versioning for the Chaff package. Set the version in `Directory.Build.props` as part of the PR whenever it changes shipped analyzer or code-fix behavior. Choose the bump relative to the latest published version:

- Patch for bug fixes, diagnostic precision fixes, and safety corrections that preserve the supported contract.
- Minor for backward-compatible features, including new rules. Before 1.0, use a minor bump for breaking changes unless the maintainer specifies the release version.
- Major for breaking changes starting at 1.0.

Documentation, test, and workflow changes alone do not require a package version bump. Include the intended package version in the PR and verify it with `dotnet pack`. Put the version bump in the PR without waiting for a separate reminder.

`publish.yml` publishes to NuGet when main has a version with no matching `v<version>` tag. Push changes through a feature branch. Direct pushes to `main`, release merges, and manual publication require the maintainer's explicit go-ahead.
