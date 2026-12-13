using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class DataTypeDeclarationsTests
{
    [Fact]
    public void RepeatedIdsRetainEveryIndexInFirstDeclarationOrder()
    {
        var types = Read(
            """
            {"DataTypes":[
              {"id":"z"}, {"id":"a"}, {"ID":"Z"}, {"id":"a"}, {"id":"z"}, {"id":"a"}
            ]}
            """
        );

        Assert.True(types.IsComplete);
        Assert.True(types.IsDuplicate("a"));
        Assert.True(types.IsDuplicate("z"));
        Assert.True(types.Contains("Z"));
        Assert.False(types.IsDuplicate("Z"));
        Assert.False(types.Contains("A"));
        Assert.True(types.TryFindFirstIndex("z", out var firstZ));
        Assert.Equal(0, firstZ);
        Assert.True(types.TryFindFirstIndex("a", out var firstA));
        Assert.Equal(1, firstA);
        Assert.True(types.TryFindFirstIndex("Z", out var firstUpperZ));
        Assert.Equal(2, firstUpperZ);
        Assert.False(types.TryFindFirstIndex("A", out _));
        Assert.Equal([new DuplicateDataType("z", [0, 4]), new DuplicateDataType("a", [1, 3, 5])], types.Duplicates);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"dataTypes":false}""")]
    [InlineData("""{"dataTypes":[],"DATATYPES":[]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","ID":"b"}]}""")]
    [InlineData("""{"dataTypes":[{"id":""}]}""")]
    [InlineData("""{"dataTypes":[{"id":1}]}""")]
    public void AmbiguousOrMissingDeclarationsPreventACompleteCheck(string text)
    {
        Assert.False(Read(text).IsComplete);
    }

    [Fact]
    public void MalformedEntriesCannotHideDuplicateIdsInOtherEntries()
    {
        var types = Read("""{"dataTypes":[{"id":"model"},null,{"id":"model"}]}""");

        Assert.False(types.IsComplete);
        Assert.True(types.IsDuplicate("model"));
        Assert.Equal(new DuplicateDataType("model", [0, 2]), Assert.Single(types.Duplicates));
    }

    private static DataTypeDeclarations Read(string text) =>
        new(Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(text)));
}
