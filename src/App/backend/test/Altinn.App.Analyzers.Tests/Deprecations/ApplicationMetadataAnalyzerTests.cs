using Altinn.App.Analyzers.Deprecations;
using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.App.Analyzers.Tests.Deprecations;

public sealed class ApplicationMetadataAnalyzerTests
{
    [Fact]
    public void ReportsAllFourChecksAgainstOneRead()
    {
        var source = SourceText.From(
            """
            {
              "dataTypes": [{ "id": "blå🌐", "enablePdfCreation": true, "taskId": "Task_1" }],
              "dataFields": [{ "id": "name", "dataTypeId": "unknown" }],
              "autoDeleteOnProcessEnd": true,
              "preventInstanceDeletionForDays": 1
            }
            """
        );
        var file = new SingleReadFile(source);

        var diagnostics = ApplicationMetadataAnalyzer.CollectDiagnostics(file, CancellationToken.None);

        Assert.Equal(
            [
                (Diagnostics.Deprecations.EnablePdfCreation.Id, "true"),
                (Diagnostics.Metadata.UnknownFieldDataType.Id, "\"unknown\""),
                (Diagnostics.Metadata.AutoDeleteWithDeletionPrevention.Id, "1"),
                (Diagnostics.Deprecations.TaskId.Id, "\"Task_1\""),
            ],
            diagnostics.Select(diagnostic => (diagnostic.Id, source.ToString(diagnostic.Location.SourceSpan)))
        );
        foreach (var diagnostic in diagnostics)
        {
            var location = diagnostic.Location;
            Assert.Equal(source.Lines.GetLinePositionSpan(location.SourceSpan), location.GetLineSpan().Span);
        }
    }

    private sealed class SingleReadFile(SourceText source) : AdditionalText
    {
        private bool _read;
        public override string Path => MetadataDiagnostics.MetadataPath;

        public override SourceText GetText(CancellationToken cancellationToken = default)
        {
            Assert.False(_read);
            _read = true;
            return source;
        }
    }
}
