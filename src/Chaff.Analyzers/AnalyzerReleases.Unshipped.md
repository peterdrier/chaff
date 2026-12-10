; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SLOP0015 | Chaff.ErrorHandling | Info | Empty catch-all block
SLOP0016 | Chaff.Comments | Info | Titled section banner comment
SLOP0017 | Chaff.Async | Info | Fake async: every await is an already-completed task
