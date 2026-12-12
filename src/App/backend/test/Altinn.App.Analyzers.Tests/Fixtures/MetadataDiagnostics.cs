using Altinn.App.Analyzers.Deprecations;
using Microsoft.CodeAnalysis;

namespace Altinn.App.Analyzers.Tests.Fixtures;

internal static class MetadataDiagnostics
{
    internal static List<Diagnostic> Collect(string json) =>
        ApplicationMetadataAnalyzer.CollectDiagnostics(
            new InMemoryAdditionalText(AnalyzerApp.Metadata, json),
            CancellationToken.None
        );
}
