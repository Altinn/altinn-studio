using Altinn.App.Analyzers.Deprecations;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;

namespace Altinn.App.Analyzers.Tests.Fixtures;

internal static class MetadataDiagnostics
{
    internal const string MetadataPath = "/repo/" + TestApp.MetadataPath;

    internal static List<Diagnostic> Collect(string json) =>
        ApplicationMetadataAnalyzer.CollectDiagnostics(
            new InMemoryAdditionalText(MetadataPath, json),
            CancellationToken.None
        );
}
