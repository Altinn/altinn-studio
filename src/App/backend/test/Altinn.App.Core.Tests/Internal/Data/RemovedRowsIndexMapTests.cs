using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;

namespace Altinn.App.Core.Tests.Internal.Data;

public class RemovedRowsIndexMapTests
{
    [Theory]
    // Rows 0 and 2 of [0, 1, 2, 3] are deleted, so the clean rows are the original rows 1 and 3
    [InlineData("group[0].value", "group[1].value")]
    [InlineData("group[1].value", "group[3].value")]
    [InlineData("group[1]", "group[3]")]
    // Fields outside the list, and other lists, are unchanged
    [InlineData("value", "value")]
    [InlineData("other[0].value", "other[0].value")]
    [InlineData("groupSuffix[0].value", "groupSuffix[0].value")]
    // A list inside a row is looked up by the original index of its row
    [InlineData("group[1].nested[0].value", "group[3].nested[2].value")]
    [InlineData("group[0].nested[0].value", "group[1].nested[0].value")]
    public void ToOriginalField_MapsIndexesPastDeletedRows(string cleanField, string originalField)
    {
        var map = RemovedRowsIndexMap.FromRemovedFields([
            "group[0]",
            "group[0].value",
            "group[2]",
            "group[3].nested[0]",
            "group[3].nested[1]",
            "hiddenValue",
        ]);

        Assert.Equal(originalField, map.ToOriginalField(cleanField));
    }

    [Theory]
    // The same rows as above: original rows 1 and 3 are the clean rows 0 and 1
    [InlineData("group[1].value", "group[0].value")]
    [InlineData("group[3].value", "group[1].value")]
    [InlineData("group[3]", "group[1]")]
    [InlineData("value", "value")]
    [InlineData("hiddenValue", "hiddenValue")]
    [InlineData("other[0].value", "other[0].value")]
    [InlineData("groupSuffix[2].value", "groupSuffix[2].value")]
    [InlineData("group[3].nested[2].value", "group[1].nested[0].value")]
    [InlineData("group[1].nested[0].value", "group[0].nested[0].value")]
    // Fields in a deleted row are not in the cleaned data
    [InlineData("group[0].value", null)]
    [InlineData("group[2]", null)]
    [InlineData("group[3].nested[1].value", null)]
    public void ToCleanField_MapsIndexesPastDeletedRows(string originalField, string? cleanField)
    {
        var map = RemovedRowsIndexMap.FromRemovedFields([
            "group[0]",
            "group[0].value",
            "group[2]",
            "group[3].nested[0]",
            "group[3].nested[1]",
            "hiddenValue",
        ]);

        Assert.Equal(cleanField, map.ToCleanField(originalField));
        if (cleanField is not null)
        {
            Assert.Equal(originalField, map.ToOriginalField(cleanField));
        }
    }

    [Theory]
    [InlineData("group[1].value")]
    [InlineData("group[x].value")]
    [InlineData("group[1")]
    [InlineData("")]
    public void ToOriginalField_WithoutDeletedRows_KeepsField(string field)
    {
        var map = RemovedRowsIndexMap.FromRemovedFields(["hiddenValue", "group[1].value"]);

        Assert.Equal(field, map.ToOriginalField(field));
    }

    [Fact]
    public void ToOriginalField_StopsMappingAtAnIndexItCannotParse()
    {
        var map = RemovedRowsIndexMap.FromRemovedFields(["group[0]"]);

        Assert.Equal("group[1].list[x].value", map.ToOriginalField("group[0].list[x].value"));
    }

    [Fact]
    public void FromRemovedFields_OnlyUsesTheGivenDataElement()
    {
        var dataElement = new DataElementIdentifier(Guid.NewGuid());
        var otherDataElement = new DataElementIdentifier(Guid.NewGuid());
        var map = RemovedRowsIndexMap.FromRemovedFields(
            [
                new DataReference { Field = "group[0]", DataElementIdentifier = otherDataElement },
                new DataReference { Field = "group[1]", DataElementIdentifier = dataElement },
            ],
            dataElement
        );

        Assert.Equal("group[0].value", map.ToOriginalField("group[0].value"));
        Assert.Equal("group[2].value", map.ToOriginalField("group[1].value"));
    }
}
