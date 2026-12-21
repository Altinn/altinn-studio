using System.Text.Json.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Layout;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.Test3;

public class RunTest3
{
    // Functionality for validation data model references has been removed, but might be reintroduced in the future
    // [Fact]
    // public async Task ValidateDataModel()
    // {
    //     var state = await LayoutTestUtils.GetLayoutModelTools(new DataModel(), "Test3");
    //     var errors = state.GetModelErrors();
    //     Assert.Empty(errors);
    // }

    [Fact]
    public async Task RemoveRowFromGroup()
    {
        var data = new DataModel()
        {
            Some = new()
            {
                NotRepeating = "showGroup",
                Data = new()
                {
                    new()
                    {
                        Binding = default,
                        Binding2 = default,
                        Binding3 = default,
                    },
                    new()
                    {
                        Binding = "binding",
                        Binding2 = 2,
                        Binding3 = default,
                    },
                    new()
                    {
                        Binding = "hideRow",
                        Binding2 = 3,
                        Binding3 = "text",
                    },
                    new()
                    {
                        Binding = "binding",
                        Binding2 = 4,
                        Binding3 = default,
                    },
                    new()
                    {
                        Binding = "hideRow",
                        Binding2 = 5,
                        Binding3 = default,
                    },
                    new()
                    {
                        Binding = "binding",
                        Binding2 = 6,
                        Binding3 = default,
                    },
                },
            },
        };
        var state = await LayoutTestUtils.GetLayoutModelTools(data, "Test3");
        var hidden = await LayoutEvaluator.GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: false);

        // Should try to remove "some.data[0].binding2", because it is not nullable int and the parent object exists
        Assert.Equivalent(
            new string[]
            {
                "some.data[2]",
                "some.data[2].binding",
                "some.data[2].binding2",
                "some.data[2].binding3",
                "some.data[4]",
                "some.data[4].binding",
                "some.data[4].binding2",
                "some.data[4].binding3",
            },
            hidden.Select(d => d.Field),
            strict: true
        );

        // Verify before removing data
        Assert.Equal(6, data.Some.Data.Count);
        Assert.Null(data.Some.Data[0].Binding);
        Assert.Equal(0, data.Some.Data[0].Binding2); // binding is not nullable, but will be reset to zero
        Assert.Equal("binding", data.Some.Data[1].Binding);
        Assert.Equal(2, data.Some.Data[1].Binding2);
        Assert.Equal("hideRow", data.Some.Data[2].Binding);
        Assert.Equal(3, data.Some.Data[2].Binding2);
        Assert.Equal("text", data.Some.Data[2].Binding3);
        Assert.Equal("binding", data.Some.Data[3].Binding);
        Assert.Equal(4, data.Some.Data[3].Binding2);
        Assert.Null(data.Some.Data[3].Binding3);
        Assert.Equal("hideRow", data.Some.Data[4].Binding);
        Assert.Equal(5, data.Some.Data[4].Binding2);
        Assert.Null(data.Some.Data[4].Binding3);
        Assert.Equal("binding", data.Some.Data[5].Binding);
        Assert.Equal(6, data.Some.Data[5].Binding2);
        Assert.Null(data.Some.Data[5].Binding3);

        // Verify rows deleted
        await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);
        Assert.Equal(4, data.Some.Data.Count);
        Assert.Null(data.Some.Data[0].Binding);
        Assert.Equal(0, data.Some.Data[0].Binding2); // binding is not nullable, but will be reset to zero
        Assert.Equal("binding", data.Some.Data[1].Binding);
        Assert.Equal(2, data.Some.Data[1].Binding2);
        Assert.Equal("binding", data.Some.Data[2].Binding);
        Assert.Equal(4, data.Some.Data[2].Binding2);
        Assert.Equal("binding", data.Some.Data[3].Binding);
        Assert.Equal(6, data.Some.Data[3].Binding2);
    }
}

public class DataModel
{
    [JsonPropertyName("some")]
    public Some? Some { get; set; }
}

public class Some
{
    [JsonPropertyName("notRepeating")]
    public string? NotRepeating { get; set; }

    [JsonPropertyName("data")]
    public List<Data>? Data { get; set; }
}

public class Data
{
    [JsonPropertyName("binding")]
    public string? Binding { get; set; }

    [JsonPropertyName("binding2")]
    public int Binding2 { get; set; }

    [JsonPropertyName("binding3")]
    public string? Binding3 { get; set; }
}
