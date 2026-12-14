using System.Linq;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class FormsTextResourcesTests
{
    [Fact]
    public void LocatesOnlyStringIdentifiersAtThePropertyPathIgnoringPropertyNameCase()
    {
        const string source = """
            {
              "Resources": [
                null, 3, {"id":false}, {"Id":"PascalCase"}, {"info":{"id":"nested"}},
                // "id":"ignored"
                {"\u0069d": "first\u002ekey", "value":"second"},
                {"id":"second"}, {"ID": "second"},
              ],
            }
            """;

        var document = FormsTextResources.Parse(source, out _);

        Assert.NotNull(document);
        Assert.Equal(["PascalCase", "first.key", "second", "second"], document.Ids.Select(id => id.Value));
        Assert.Equal([3, 5, 6, 6], document.Ids.Select(id => id.Line));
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
    [InlineData("""{"resources":[{"id":"a","Id":"b"}]}""", nameof(NanoReadErrorKind.DuplicateKey))]
    [InlineData("""{"resources":[],"resources":[]}""", nameof(NanoReadErrorKind.DuplicateKey))]
    [InlineData("""{"Resources":[],"resources":[]}""", nameof(NanoReadErrorKind.DuplicateKey))]
    [InlineData("""{"resources":[""", nameof(NanoReadErrorKind.Syntax))]
    [InlineData("""{"resources":{}}""", nameof(NanoReadErrorKind.None))]
    [InlineData("[]", nameof(NanoReadErrorKind.None))]
    public void AmbiguousOrUnreadableDocumentsDoNotExposeAPartialIndex(string source, string kind)
    {
        Assert.Null(FormsTextResources.Parse(source, out var error));
        Assert.Equal(kind, error.Kind.ToString());
    }
}
