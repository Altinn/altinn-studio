using System;
using System.Linq;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class FormsTextResourcesTests
{
    [Fact]
    public void LocatesOnlyStringIdentifiersAtTheExactPropertyPath()
    {
        const string source = """
            {
              "Resources": [{"id":"wrong case"}],
              "resources": [
                null, 3, {"id":false}, {"Id":"different"}, {"info":{"id":"nested"}},
                // "id":"ignored"
                {"\u0069d": "first\u002ekey", "value":"second"},
                {"id":"second"}, {"id": "second"},
              ],
            }
            """;

        var document = FormsTextResources.Parse(source, out _);

        Assert.NotNull(document);
        Assert.Equal(["first.key", "second", "second"], document.Ids.Select(id => id.Value));
        Assert.Equal([6, 7, 7], document.Ids.Select(id => id.Line));
        var first = document.Ids[0];
        Assert.Equal("\"first\\u002ekey\"", source.Substring(first.Start, first.End - first.Start));
    }

    [Fact]
    public void EditingIsPositionalAndCopiesEverythingBetweenSelectedTokens()
    {
        const string source = """
            {"resources":[
              {"id":"a\u002eb", "value":"a.b"},
              /* "a.b" */ {"id":"a.b", "nested":{"id":"a.b"}},
              {"id": "z"},
            ]}
            """;
        const string expected = """
            {"resources":[
              {"id":"a\u002eb", "value":"a.b"},
              /* "a.b" */ {"id":"quoted\"key", "nested":{"id":"a.b"}},
              {"id": "x\\y"},
            ]}
            """;
        var document = FormsTextResources.Parse(source, out _);
        Assert.NotNull(document);
        Assert.Same(source, document.RenameIds(["a.b", null, null]));
        Assert.Equal(expected, document.RenameIds([null, "quoted\"key", "x\\y"]));
        Assert.Throws<ArgumentException>(() => document.RenameIds(["too few"]));
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void CountsPhysicalLinesAcrossMultilineComments(string newline)
    {
        var source = "{\"resources\":[/*" + newline + "*/" + newline + "{\"id\":\"key\"}]}";
        var document = FormsTextResources.Parse(source, out _);
        Assert.NotNull(document);
        Assert.Equal(3, Assert.Single(document.Ids).Line);
    }

    [Theory]
    [InlineData("""{"resources":[{"id":"a","\u0069d":"b"}]}""", nameof(NanoReadErrorKind.DuplicateKey))]
    [InlineData("""{"resources":[],"resources":[]}""", nameof(NanoReadErrorKind.DuplicateKey))]
    [InlineData("""{"resources":[""", nameof(NanoReadErrorKind.Syntax))]
    [InlineData("""{"resources":{}}""", nameof(NanoReadErrorKind.None))]
    [InlineData("[]", nameof(NanoReadErrorKind.None))]
    public void AmbiguousOrUnreadableDocumentsDoNotExposeAPartialIndex(string source, string kind)
    {
        Assert.Null(FormsTextResources.Parse(source, out var error));
        Assert.Equal(kind, error.Kind.ToString());
    }
}
