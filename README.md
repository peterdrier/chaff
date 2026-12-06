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

## Rules

| ID | Category | Code fix | What it flags |
|---|---|---|---|
| [SLOP0001](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0001.md) | Comments | Removes the redundant docs; never leaves a block without `<summary>` | A `<summary>`/`<param>`/`<typeparam>`/`<returns>`/`<value>` that only restates the declaration, including GhostDoc output |
| [SLOP0002](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0002.md) | Comments | `<inheritdoc />`, only when the base already says everything | An override or implementation whose doc only paraphrases its documented base |
| [SLOP0003](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0003.md) | Async | **None** (it would change when exceptions surface) | A trivial `async`/`await` pass-through |
| [SLOP0004](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0004.md) | Testing | None | A parameterized test that `switch`es or branches on its own parameter (once per test) |
| [SLOP0005](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0005.md) | Testing | None | A throw assertion that only checks a broad exception type |
| [SLOP0006](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0006.md) | Comments | Deletes the line, tidies blank lines | A `//` comment that restates the next statement, or an ASCII divider |
| [SLOP0007](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0007.md) | Naming | None | Sentence-length method or test names, or `And` joining two actions. Supports a baseline file |
| [SLOP0008](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0008.md) | Structure | None | A hand-written `partial` type split across files |
| [SLOP0009](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0009.md) | Design | Removes a default value no caller relies on | A dead speculative optional parameter on a private or internal method |
| [SLOP0010](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0010.md) | Messages | None | A failure message that joins causes with `or` ("invalid or expired") |
| [SLOP0011](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0011.md) | Nullability | Only `?? ""` inside interpolation | `?? ""` in an interpolation, or `??`/`?.` on a value flow analysis **proves** non-null |
| [SLOP0012](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0012.md) | Comments | Deletes the line, tidies blank lines | `// Arrange` / `// Act` / `// Assert` labels |
| [SLOP0013](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0013.md) | Comments | None | `#region` / `#endregion`. **Off by default**, opt in |
| [SLOP0014](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0014.md) | Logging | None | A `catch` that only logs the exception with a fixed message and rethrows. **Off by default**, opt in |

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

Each fix is judged by its worst case, not by how often it is right. That is why some rules have no fix, or fix only their safest shape:

- **SLOP0003** has no fix, because removing `async`/`await` changes when exceptions surface.
- **SLOP0013** (`#region`) has no fix, and is off by default. How to restructure a region is the team's call.
- **SLOP0011** fixes only `?? ""` inside a string interpolation. Removing any other null guard rests on analysis that can be wrong.
- **SLOP0009** removes a default value only when every call site visible to the compiler passes the argument. It withholds the fix when a friend assembly (`InternalsVisibleTo`), a `dynamic` call or an inactive `#if` branch could be hiding a call.

Documentation and comment fixes cannot cause runtime bugs, but they still must not break a build or lose information:

- **SLOP0001** never leaves a doc block without a `<summary>`.
- **SLOP0002** reports only docs that paraphrase their base, and never replaces a block with an `<inheritdoc />` that inherits less.
- The comment fixes never leave stray blank lines.

## Running fixes in bulk

Fix one rule at a time, then build and run your tests:

```bash
dotnet format analyzers --diagnostics SLOP0001 --severity info
dotnet build
```

> **`WarningsNotAsErrors` turns the fix off.** `dotnet format analyzers` silently skips every diagnostic ID listed in `<WarningsNotAsErrors>`. It reports "Formatted 0 of N files" and exits 0. That bites exactly the projects that raise SLOP rules to `warning` under `TreatWarningsAsErrors` and exempt them from erroring. Remove the IDs from `WarningsNotAsErrors` for the format run, then put them back.

### Existing codebases

SLOP0007 accepts a baseline of names you have already accepted as debt: an AdditionalFile named `ChaffNameBaseline.txt` (or `NameBaseline.txt`), one `Namespace.Type.Method` per line. See [SLOP0007](https://github.com/peterdrier/chaff/blob/main/docs/rules/SLOP0007.md#baseline-for-existing-code). SLOP0007 started as a port of Humans' HUM0042/43, but differs: test names do not count the method-under-test segment, and a noun-joining `And` is allowed.

### Mandatory-doc repositories

SLOP0001's fix removes doc comments that only restate the name. If your build requires every member to be documented (CS1591 under `GenerateDocumentationFile`, or StyleCop SA1600/SA1602/SA1604/SA1611/SA1615), those rules will fire on the result. Chaff does not offer a "keep the noise because policy demands it" mode. A comment that restates the name is not documentation, and a rule that demands one rewards writing it. Relax those rules (set them to `none` or `suggestion`) before adopting SLOP0001.

## Build

```bash
dotnet test
dotnet pack src/Chaff.CodeFixes -c Release -o artifacts
```

The package version lives in `Directory.Build.props`. Contributor rules, including the autofix policy, are in [CLAUDE.md](https://github.com/peterdrier/chaff/blob/main/CLAUDE.md).
