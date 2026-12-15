using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class MetadataEditorTests
{
    [Fact]
    public void RenamingPreservesTheExactListAndUnrelatedReferences()
    {
        const string source = """
            {"label":"👀", "DATATYPES":[
              {"id":"første","allowed\u0043ontributers" : /* old */ ["\u00e6", "org:ttd"], "taskId":"T"},
              {"id":"andre","allowedContributors":[]}
            ],"custom":{"allowedContributers":["untouched"]}}
            """;
        var document = Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(source));
        var text = document.RenameLegacyContributors();
        Assert.NotNull(text);
        Assert.Equal(
            source.Replace("allowed\\u0043ontributers", "allowedContributors", StringComparison.Ordinal),
            text
        );
        var candidate = Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(text));
        Assert.True(document.PreservesTaskBindings(candidate));
        Assert.Same(text, candidate.RenameLegacyContributors());
    }

    [Theory]
    [InlineData("allowedContributers")]
    [InlineData("AllowedContributors")]
    [InlineData("ALLOWEDCONTRIBUTERS")]
    public void ConflictingContributorListsBlockTheWholeRename(string other)
    {
        var document = FormsApplicationMetadata.Parse(
            $$"""
            {"dataTypes":[
              {"id":"a","allowedContributers":[]},
              {"id":"b","allowedContributers":[],"{{other}}":["org:test"]}
            ]}
            """
        );
        Assert.NotNull(document);
        Assert.Equal(2, document.DataTypes[1].Contributors.Count);
        Assert.Null(document.RenameLegacyContributors());
    }

    [Fact]
    public void AppendsOnlyToTheLastDeclarationAndPreservesWhitespaceAndEscapes()
    {
        const string prefix =
            "{\"dataTypes\":[{\"id\":\"🏔\",\"allowedContentTypes\":[\"shadowed\"],\"AllowedContentTypes\":[\r\n  \"text/plain\"";
        const string suffix = " /* keep */,\r\n]}]}";
        var document = Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(prefix + suffix));
        var edited = document.AddAllowedContentTypes([
            ["application/pdf", "application/json"],
        ]);
        Assert.Equal(prefix + ",\r\n  \"application/pdf\",\r\n  \"application/json\"" + suffix, edited);
        var candidate = Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(edited));
        Assert.True(document.PreservesTaskBindings(candidate));
        Assert.Equal(
            ["text/plain", "application/pdf", "application/json"],
            Assert.IsType<AllowedContentTypes>(Assert.Single(candidate.DataTypes).ContentTypes).Values
        );
    }

    [Fact]
    public void CannotInsertTheSameValueTwice()
    {
        const string json = """{"dataTypes":[{"id":"a","allowedContentTypes":["text/plain"]}]}""";
        var document = Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(json));
        Assert.Throws<ArgumentException>(() =>
            document.AddAllowedContentTypes([
                ["text/plain"],
            ])
        );
        Assert.Throws<ArgumentException>(() =>
            document.AddAllowedContentTypes([
                ["a", "a"],
            ])
        );
        Assert.Throws<ArgumentException>(() => document.AddAllowedContentTypes([]));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("[false]")]
    [InlineData("[\"a\",{}]")]
    [InlineData("\"text/plain\"")]
    public void OpenOrMalformedRestrictionsCannotBeNarrowed(string value)
    {
        var document = FormsApplicationMetadata.Parse(
            $$"""{"dataTypes":[{"id":"a","allowedContentTypes":{{value}} }]}"""
        );
        Assert.NotNull(document);
        Assert.Throws<ArgumentException>(() =>
            document.AddAllowedContentTypes([
                ["application/pdf"],
            ])
        );
        Assert.Same(
            document.Source,
            document.AddAllowedContentTypes([
                [],
            ])
        );
    }
}
