# Chaff

Roslyn analyzers and code fixes for slop: code and comments that add bulk without adding meaning.

Every rule is deterministic. No inference, no model calls.

## Install

```bash
dotnet add package Chaff
```

## Rules

| ID | Category | Fix | What it flags |
|---|---|---|---|
| SLOP0001 | `Chaff.Comments` | yes | A `<summary>`, `<param>`, `<typeparam>`, `<returns>` or `<value>` that only restates the name or type it documents |
| SLOP0002 | `Chaff.Comments` | yes | An override or interface implementation that rewrites its documentation instead of using `<inheritdoc />` |
| SLOP0003 | `Chaff.Async` | yes | A trivial `async`/`await` pass-through method returning an exact `Task` or `Task<T>` |
| SLOP0004 | `Chaff.Testing` | no | A `switch` or `if`/`else if` branch dispatching on a string or integral parameter inside a parameterized test (`[Theory]`, `[TestCase]`, `[DataRow]`) |
| SLOP0005 | `Chaff.Testing` | no | A type-only throw assertion (`Assert.Throws<T>` / `.Should().Throw<T>()`) on a broad BCL exception whose result is discarded and unchecked |
| SLOP0006 | `Chaff.Comments` | yes | A single-line `//` comment restating the next statement, standalone `// Arrange` / `// Act` / `// Assert` labels, ASCII divider banners, or `#region`/`#endregion` directives |
| SLOP0007 | `Chaff.Naming` | no | Sentence-length or `And`-joined method and test names (configurable via `chaff_max_method_words` and `chaff_max_test_words`) |
| SLOP0008 | `Chaff.Structure` | no | A hand-written `partial` type split across multiple non-generated files |
| SLOP0009 | `Chaff.Design` | yes | A dead speculative optional parameter on a `private` or `internal` method whose default is never omitted (fixable) or never passed a non-default value |
| SLOP0010 | `Chaff.Messages` | no | An exception or `ILogger` error/warning/critical message joining two failure causes with `or` (e.g. `"invalid or expired"`) |
| SLOP0011 | `Chaff.Nullability` | yes | `?? ""` / `?? string.Empty` inside string interpolation, or `??` / `?.` on expressions proven non-null under `#nullable enable` |

Rules report at `suggestion` (`Info`) severity. Raise one or tune naming limits in `.editorconfig`:

```ini
dotnet_diagnostic.SLOP0001.severity = warning

# Optional SLOP0007 limits (defaults: 6 and 10)
chaff_max_method_words = 6
chaff_max_test_words = 10
```

## Fix everything

```bash
dotnet format analyzers --diagnostics SLOP0001 --severity info
```

## Build

```bash
dotnet test
dotnet pack src/Chaff.CodeFixes -c Release -o artifacts
```
