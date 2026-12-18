; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
ALTINNINT0001 | General | Error | Dangerous constructor injection
ALTINNINT0002 | General | Error | Dangerous 'IServiceProvider' service resolution
ALTINNINT0003 | General | Error | Dangerous 'AppImplementationFactory' service resolution
ALTINNINT0004 | General | Error | Invalid 'AppImplementationFactory' service resolution
ALTINNINT9999 | General | Error | Unknown error
ALTINNINT0005 | General | Error | The app contract can't be read
ALTINNINT0006 | General | Error | The libraries declare no runtime version
