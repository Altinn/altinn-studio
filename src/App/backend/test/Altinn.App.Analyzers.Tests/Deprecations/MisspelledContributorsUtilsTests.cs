using Altinn.App.Analyzers.Deprecations;
using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;

namespace Altinn.App.Analyzers.Tests.Deprecations;

public class MisspelledContributorsUtilsTests
{
    private const string Path = "/repo/App/config/applicationmetadata.json";

    private static List<Diagnostic> Collect(string json)
    {
        var diagnostics = new List<Diagnostic>();
        MisspelledContributorsUtils.CollectDiagnostics(
            new InMemoryAdditionalText(Path, json),
            CancellationToken.None,
            diagnostics
        );
        return diagnostics;
    }

    private static string Metadata(params string[] dataTypes) =>
        $$"""
            {
              "id": "ttd/app",
              "dataTypes": [
                {{string.Join(",\n    ", dataTypes)}}
              ]
            }
            """;

    [Fact]
    public void The_Misspelling_Is_An_Error_On_Its_Value()
    {
        var json = Metadata("""{ "id": "model", "allowedContributers": ["app:owned"] }""");

        var diagnostic = Assert.Single(Collect(json));

        Assert.Equal(Diagnostics.Deprecations.AllowedContributers.Id, diagnostic.Id);
        Assert.Equal("ALTINNAPP0605", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "'allowedContributers' on dataType 'model' is a misspelling that this version of the app backend no "
                + "longer supports, and the app does not start with a non-empty one. Rename it to "
                + "'allowedContributors', and merge the values if both are set.",
            diagnostic.GetMessage()
        );
        Assert.Equal(Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(
            "[\"app:owned\"]",
            json.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)
        );
    }

    [Theory]
    [InlineData("""{ "id": "model", "allowedContributers": [] }""")]
    [InlineData("""{ "id": "model", "allowedContributers": null }""")]
    [InlineData("""{ "id": "model", "allowedContributers": "org:ttd" }""")]
    [InlineData("""{ "id": "model", "AllowedContributers": ["org:ttd"] }""")]
    [InlineData("""{ "id": "model", "allowedContributors": ["app:owned"], "allowedContributers": ["app:owned"] }""")]
    public void Every_Misspelling_Is_An_Error_Whatever_Its_Value(string dataType)
    {
        var diagnostic = Assert.Single(Collect(Metadata(dataType)));

        Assert.Equal(Diagnostics.Deprecations.AllowedContributers.Id, diagnostic.Id);
    }

    [Fact]
    public void Each_Data_Type_With_The_Misspelling_Is_Reported()
    {
        var json = Metadata(
            """{ "id": "first", "allowedContributers": [] }""",
            """{ "id": "correct", "allowedContributors": ["app:owned"] }""",
            """{ "id": "second", "allowedContributers": ["org:ttd"] }"""
        );

        Assert.Equal(["first", "second"], Collect(json).Select(d => d.GetMessage().Split('\'')[3]));
    }

    [Fact]
    public void The_Correct_Spelling_Is_Not_Reported()
    {
        Assert.Empty(Collect(Metadata("""{ "id": "model", "allowedContributors": ["app:owned"] }""")));
    }
}
