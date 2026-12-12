using System;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class MetadataFileTests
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
        var document = Assert.IsType<FormsMetadata>(FormsMetadata.Parse(source));
        var text = document.RenameLegacyContributors();
        Assert.NotNull(text);
        Assert.Equal(
            source.Replace("allowed\\u0043ontributers", "allowedContributors", StringComparison.Ordinal),
            text
        );
        var candidate = Assert.IsType<FormsMetadata>(FormsMetadata.Parse(text));
        Assert.True(document.PreservesTaskBindings(candidate));
        Assert.Same(text, candidate.RenameLegacyContributors());
    }

    [Theory]
    [InlineData("allowedContributers")]
    [InlineData("AllowedContributors")]
    [InlineData("ALLOWEDCONTRIBUTERS")]
    public void ConflictingContributorListsBlockTheWholeRename(string other)
    {
        var document = FormsMetadata.Parse(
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
        var document = Assert.IsType<FormsMetadata>(FormsMetadata.Parse(prefix + suffix));
        var edited = document.AddAllowedContentTypes([
            ["application/pdf", "application/json"],
        ]);
        Assert.Equal(prefix + ",\r\n  \"application/pdf\",\r\n  \"application/json\"" + suffix, edited);
        var candidate = Assert.IsType<FormsMetadata>(FormsMetadata.Parse(edited));
        Assert.True(document.PreservesTaskBindings(candidate));
        Assert.Equal(
            ["text/plain", "application/pdf", "application/json"],
            Assert.IsType<AllowedContentTypes>(Assert.Single(candidate.DataTypes).ContentTypes).Values
        );
    }

    [Fact]
    public void TheFirstDataTypeWinsAndIdCaseMatters()
    {
        const string json = """{"dataTypes":[{"id":"A"},{"id":"a"},{"id":"a"}]}""";
        var document = Assert.IsType<FormsMetadata>(FormsMetadata.Parse(json));
        var ids = new DataTypeDeclarations(document);
        Assert.True(ids.TryFindFirstIndex("a", out var index));
        Assert.Equal(1, index);
        Assert.False(ids.TryFindFirstIndex("missing", out _));
    }

    [Fact]
    public void CannotInsertTheSameValueTwice()
    {
        const string json = """{"dataTypes":[{"id":"a","allowedContentTypes":["text/plain"]}]}""";
        var document = Assert.IsType<FormsMetadata>(FormsMetadata.Parse(json));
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
        var document = FormsMetadata.Parse($$"""{"dataTypes":[{"id":"a","allowedContentTypes":{{value}} }]}""");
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
