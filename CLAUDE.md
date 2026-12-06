# Chaff

Roslyn analyzers and code fixes for slop: code and comments that add bulk without adding meaning. Chaff's job is to give inference-based (agentic) development deterministic feedback in the build loop, so every rule must be explainable and every fix trustworthy.

## The autofix rule (overrides everything else)

**If an autofix could possibly introduce a bug, it fails automatically. If a fix can't be made perfect, ship the diagnostic with no autofix.**

- Judge each fixer by its **worst case**, not its average precision. "Right 99% of the time" is a failing fixer.
- Doc-only and comment-only fixes cannot cause runtime bugs, but they still must not **break a build** (CS1573, CS1028, CS7036, ...) or **lose information** (a `<remarks>` the base doc lacks, a summary that leaves a block headless).
- When a diagnostic shape is only *sometimes* safe to fix, put a property on the diagnostic (see `RedundantDocAnalyzer.NoFixProperty`, `RewrittenInheritedDocAnalyzer.CoveredByBaseProperty`, `DeadOptionalParameterAnalyzer.CanRemoveDefaultProperty`, `RedundantNullCoalescingAnalyzer.FixInterpolationEmpty`), and have the fixer register only when the property is present.
- Every fixer's limits are written down in its rule page under **What the code fix does**, including what it never does.
- If you cannot argue in one paragraph why a fix is always behaviour-preserving, remove the fix.

Past failures that shaped this rule (CBE audit, 547k lines):

- SLOP0011 removed configuration fallbacks and EF navigation guards, and broke the build five times. Its fix is now `?? ""`-in-interpolation only.
- SLOP0003 changed when exceptions surface. Its fix was removed.
- SLOP0009 broke a friend assembly. It now treats `InternalsVisibleTo` as making `internal` effectively public.

## Adding or changing a rule

Every rule needs all of these, in the same change:

1. The analyzer in `src/Chaff.Analyzers`, and the descriptor's `helpLinkUri: HelpLinks.For(id)`.
2. A page at `docs/rules/SLOPxxxx.md`: what it flags, why it is slop, a flagged example, the better version, and what the code fix does (or why there is none). `RuleDocsTests` fails without it.
3. A row in `README.md`'s rule table.
4. An entry in `src/Chaff.Analyzers/AnalyzerReleases.Unshipped.md` for a new ID or a changed category or severity.
5. Tests in `tests/Chaff.Tests`: true positives, the false-positive shapes you know about, and for a fixer, the exact fixed output. Real-world false positives become regression tests.

New IDs take the next free number. Never reuse or renumber an ID.

## Constraints

- Analyzers target `netstandard2.0` and Roslyn 4.8 (the .NET 8 SDK). Use no newer Roslyn APIs.
- Analyzers do no file or network IO (`EnforceExtendedAnalyzerRules`). They are deterministic: no clocks, no randomness, no models.
- Rules default to `Info` (suggestion). Users opt in to stricter levels. A rule against a habit some teams keep on purpose (SLOP0013 `#region`, SLOP0014 log-and-rethrow) ships disabled, and users opt in.
- Watch the cost. Chaff runs in every build: prefilter syntactically before calling `GetSymbolInfo`, and cache per-symbol work.
- `TreatWarningsAsErrors` is on. Keep the build at zero warnings.

## Build, test, release

```bash
dotnet test
dotnet pack src/Chaff.CodeFixes -c Release -o artifacts
```

- The version lives in `Directory.Build.props` (`<Version>`) and stamps the package and both assemblies.
- `publish.yml` publishes to NuGet when main has a version with no `v<version>` tag.
- Do not bump the version, push, or publish without the maintainer's explicit go-ahead.
