; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SLOP0001 | Chaff.Comments | Info | XML doc element only restates the declaration
SLOP0002 | Chaff.Comments | Info | Override or interface implementation rewrites its documentation

## Release 0.2.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SLOP0003 | Chaff.Async | Info | Trivial async/await pass-through
SLOP0004 | Chaff.Testing | Info | Switch or branch dispatch in parameterized test
SLOP0005 | Chaff.Testing | Info | Type-only throw assertion on a broad exception
SLOP0006 | Chaff.Comments | Info | Comment restates the code or adds scaffold noise
SLOP0007 | Chaff.Naming | Info | Method or test name is too long or joins actions with 'And'
SLOP0008 | Chaff.Structure | Info | Hand-written partial type is split across multiple files
SLOP0009 | Chaff.Design | Info | Dead speculative optional parameter
SLOP0010 | Chaff.Messages | Info | Failure message joins multiple causes with 'or'
SLOP0011 | Chaff.Nullability | Info | Redundant null-coalescing or conditional access

## Release 0.3.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SLOP0012 | Chaff.Comments | Info | Arrange/Act/Assert scaffold comment (split from SLOP0006)
SLOP0013 | Chaff.Comments | Disabled | #region directive (split from SLOP0006; off by default)
SLOP0014 | Chaff.Logging | Disabled | Catch block only logs the exception and rethrows it (off by default)

## Release 0.5.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SLOP0015 | Chaff.ErrorHandling | Info | Empty catch-all block
SLOP0016 | Chaff.Comments | Info | Titled section banner comment
SLOP0017 | Chaff.Async | Info | Fake async: every await is an already-completed task
