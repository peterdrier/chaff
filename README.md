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
| SLOP0001 | yes | A doc comment that is only a `<summary>` restating the member name |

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
