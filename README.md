# Chaff

Roslyn analyzers and code fixes for slop: code and comments that add bulk without adding meaning.

Every rule is deterministic. No inference, no model calls.

## Install

```bash
dotnet add package Chaff
```

## Rules

| ID | Fix | What it flags |
|---|---|---|
| SLOP0001 | yes | A `<summary>`, `<param>`, `<typeparam>`, `<returns>` or `<value>` that only restates the name or type it documents |
| SLOP0002 | yes | An override or interface implementation that rewrites its documentation instead of using `<inheritdoc />` |

Rules report at `suggestion` severity. Raise one in `.editorconfig`:

```ini
dotnet_diagnostic.SLOP0001.severity = warning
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
