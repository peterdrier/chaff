# Chaff

Roslyn analyzers for **slop**: code and comments that add bulk without adding meaning.

## Why Chaff exists

More and more code is written by inference: AI coding agents, and developers working alongside them. That code compiles, passes its tests, and still carries chaff. Doc comments restate the method name, comments read the next line aloud, `?.` guards values that cannot be null, `async` wraps a single `await`, and test names run to sentences. None of it is a bug. All of it makes the next reader, human or model, read more to learn less. It also teaches the next generation of code that this is normal.

The best place to catch that is the place an agent already listens: **the build**. Chaff turns these patterns into ordinary compiler diagnostics. They show up in the same loop as errors and warnings, in the IDE, in `dotnet build`, and in the output an agent reads after every change. Each one points at a rule page that explains what was flagged, what the better version looks like (often: delete it), and what the fix does.

Chaff's principles:

- **Deterministic.** No model calls and no heuristics that change between runs. The same code always gets the same diagnostics.
- **Explainable.** Every diagnostic links to a [rule page](https://github.com/peterdrier/chaff/tree/main/docs/rules) with a flagged example and the better version.
- **Fixes you can trust blindly.** See [Autofix policy](#autofix-policy).

## Install

```bash
dotnet add package Chaff
```

Chaff is a development dependency (`PrivateAssets="all"`): it runs at build time and ships nothing with your code.

`dotnet build` hides `Info` diagnostics, so by default Chaff shows up only in the IDE. To put it in the build output an agent reads, set one property in the project or `Directory.Build.props`:

```xml
<PropertyGroup>
  <ChaffPreset>warn</ChaffPreset>
</PropertyGroup>
```

| `ChaffPreset` | Effect |
|---|---|
| `default` or unset | Default-on rules (SLOP0001–SLOP0012, SLOP0015–SLOP0017) at `suggestion`; SLOP0013 and SLOP0014 off |
| `warn` | Default-on rules (SLOP0001–SLOP0012, SLOP0015–SLOP0017) at `warning`; SLOP0013 and SLOP0014 off |
| `strict` | Every rule, including SLOP0013 and SLOP0014, at `warning` |
| `error` | Default-on rules (SLOP0001–SLOP0012, SLOP0015–SLOP0017) at `error`; SLOP0013 and SLOP0014 off |

A preset is a `.globalconfig` at `global_level = -100`, so any `.editorconfig` or `.globalconfig` severity in your repository overrides it. An unknown value fails the build with `CHAFF001`.

## Rules

| ID | Category | Code fix | What it flags |
|---|---|---|---|
| [SLOP0001](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0001.md) | Comments | None | A `<summary>`/`<param>`/`<typeparam>`/`<returns>`/`<value>` that only restates the declaration, including GhostDoc output |
| [SLOP0002](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0002.md) | Comments | Replaces eligible identical one-line docs with `<inheritdoc />` | An override or implementation whose docs repeat its documented base |
| [SLOP0003](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0003.md) | Async | **None** (it would change when exceptions surface) | A trivial `async`/`await` pass-through |
| [SLOP0004](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0004.md) | Testing | None | A parameterized test that `switch`es or branches on its own parameter (once per test) |
| [SLOP0005](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0005.md) | Testing | None | A throw assertion that only checks a broad exception type |
| [SLOP0006](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0006.md) | Comments | None | A `//` comment that restates the next statement, or an ASCII divider |
| [SLOP0007](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0007.md) | Naming | None | Sentence-length method or test names, or `And` joining two actions |
| [SLOP0008](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0008.md) | Structure | None | A hand-written `partial` type split across files |
| [SLOP0009](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0009.md) | Design | None | A dead speculative optional parameter on a private or internal method |
| [SLOP0010](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0010.md) | Messages | None | A failure message that joins causes with `or` or `/` ("invalid or expired") |
| [SLOP0011](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0011.md) | Nullability | None | `?? ""` or `?? string.Empty` in an interpolation, or `??`/`?.` on a value flow analysis **proves** non-null |
| [SLOP0012](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0012.md) | Comments | None | `// Arrange` / `// Act` / `// Assert` labels, alone or before text (`// Act - …`) |
| [SLOP0013](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0013.md) | Comments | None | `#region` / `#endregion`. **Off by default**, opt in |
| [SLOP0014](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0014.md) | Logging | None | A `catch` that only logs the exception, with no runtime context, and rethrows. **Off by default**, opt in |
| [SLOP0015](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0015.md) | ErrorHandling | None | An empty, uncommented `catch { }` or `catch (Exception) { }` with no `when` filter |
| [SLOP0016](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0016.md) | Comments | None | A titled section banner such as `// ── Helpers ──` or `// === Validation ===` |
| [SLOP0017](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0017.md) | Async | **None** (it would change when exceptions surface) | An `async` method or lambda whose every `await` is an already-completed task (`await Task.CompletedTask`) |

Every rule reports at `suggestion` (`Info`) severity, except SLOP0013 (regions) and SLOP0014 (log-and-rethrow), which are off until you enable them. Both describe habits some teams keep on purpose. Raise or silence rules, and tune limits, in `.editorconfig`:

```ini
[*.cs]
dotnet_diagnostic.SLOP0001.severity = warning
dotnet_diagnostic.SLOP0012.severity = none         # we like our AAA labels
dotnet_diagnostic.SLOP0013.severity = suggestion   # we don't like regions

# SLOP0007 word limits (defaults: 6 and 10)
chaff_max_method_words = 6
chaff_max_test_words = 10
```

## Autofix policy

> **If an autofix could possibly introduce a bug, it does not ship. If a fix can't be made perfect, the rule ships as a diagnostic with no fix.**

SLOP0002 offers a fix for eligible identical single-line XML documentation on a member with one documented base. It skips declarations that share a summary across multiple events. The other rules are diagnostic-only. For example, deleting comment lines can change `CallerLineNumber`, simplifying an interpolation can change `CallerArgumentExpression`, and removing optional defaults can break other build configurations.

The [dogfooding project](tests/Chaff.Dogfood/) builds labeled examples of all seventeen rules. Automated analyzer and code-fix assertions live in `tests/Chaff.Tests`.

## Running fixes in bulk

Fix one rule at a time, then build and run your tests:

```bash
dotnet format analyzers --diagnostics SLOP0002 --severity info
dotnet build
```

> **`WarningsNotAsErrors` turns the fix off.** `dotnet format analyzers` silently skips every diagnostic ID listed in `<WarningsNotAsErrors>`. It reports "Formatted 0 of N files" and exits 0. That bites exactly the projects that raise SLOP rules to `warning` under `TreatWarningsAsErrors` and exempt them from erroring. Remove the IDs from `WarningsNotAsErrors` for the format run, then put them back.

## Build

```bash
dotnet test
dotnet pack src/Chaff.CodeFixes -c Release -o artifacts
pwsh scripts/verify-package.ps1 -TargetFramework net10.0
```

`verify-package.ps1` (PowerShell 7 or Windows PowerShell 5.1) packs Chaff, installs the `.nupkg` in a throwaway consumer on the current SDK, and checks the rules, the `ChaffPreset` presets, generated-code silence, and the `dotnet format` fix. Supply `-PackagePath` to test an existing package without rebuilding it.

CI packs once and tests the same artifact on SDK 8.0.1xx (Roslyn 4.8), 9.0.1xx, and 10.0. Publication requires all three consumer builds and a matching SHA-256 digest.

The package version lives in `Directory.Build.props`. Contributor rules, including the autofix policy, are in [CLAUDE.md](https://github.com/peterdrier/chaff/blob/main/CLAUDE.md).
