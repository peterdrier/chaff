; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SLOP0012 | Chaff.Comments | Info | Arrange/Act/Assert scaffold comment (split from SLOP0006)
SLOP0013 | Chaff.Comments | Disabled | #region directive (split from SLOP0006; off by default)
SLOP0014 | Chaff.Logging | Disabled | Catch block only logs the exception and rethrows it (off by default)
