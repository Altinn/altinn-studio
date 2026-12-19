using System.Text.Json.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Layout;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.Test2;

public class RunTest2
{
    // Functionality for validation data model references has been removed, but might be reintroduced in the future
    // [Fact]
    // public async Task ValidateDataModel()
    // {
    //     var state = await LayoutTestUtils.GetLayoutModelTools(new DataModel(), "Test2");
    //     var errors = state.GetModelErrors();
    //     Assert.Empty(errors);
    // }

    [Fact]
    public async Task RemoveWholeGroup()
    {
        var data = new DataModel()
        {
            Some = new()
            {
                NotRepeating = "hideGroup",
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
                },
            },
        };
        var state = await LayoutTestUtils.GetLayoutModelTools(data, "Test2");

        var hidden = await LayoutEvaluator.GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: false);
        Assert.Equivalent(
            new string[]
            {
                "some.data",
                "some.data[0]",
                "some.data[0].binding",
                "some.data[0].binding2",
                "some.data[0].binding3",
                "some.data[1]",
                "some.data[1].binding",
                "some.data[1].binding2",
                "some.data[1].binding3",
            },
            hidden.Select(d => d.Field),
            strict: true
        );

        // Verify before removing data
        Assert.Null(data.Some.Data[0].Binding);
        Assert.Equal(0, data.Some.Data[0].Binding2); // binding is not nullable, but will be reset to zero
        Assert.Equal("binding", data.Some.Data[1].Binding);
        Assert.Equal(2, data.Some.Data[1].Binding2);
        await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);

        // Verify data was removed
        Assert.Null(data.Some.Data);
    }

    [Fact]
    public async Task RemoveSingleRow()
    {
        var state = await LayoutTestUtils.GetLayoutModelTools(
            new DataModel()
            {
                Some = new()
                {
                    NotRepeating = "showGroup",
                    Data = new()
                    {
                        new() { Binding = "binding" },
                        new() { Binding2 = 2, Binding3 = "hidden" },
                    },
                },
            },
            "Test2"
        );
        var hidden = await LayoutEvaluator.GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: false);

        Assert.Equivalent(new string[] { "some.data[1].binding2" }, hidden.Select(d => d.Field), strict: true);
    }

    [Fact]
    public async Task RemoveSingleRow_LegacyInit_SharesStateAcrossContexts()
    {
        var state = await LayoutTestUtils.GetLegacyLayoutModelTools(
            new DataModel()
            {
                Some = new()
                {
                    NotRepeating = "showGroup",
                    Data = new()
                    {
                        new() { Binding = "binding" },
                        new() { Binding2 = 2, Binding3 = "hidden" },
                    },
                },
            },
            "Test2"
        );

        var hidden = await LayoutEvaluator.GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: false);
        Assert.Equivalent(new string[] { "some.data[1].binding2" }, hidden.Select(d => d.Field), strict: true);

        // ["component", ...] lookups go through context.State, so a fresh state per call would regenerate all contexts
        var contexts = (await state.GetComponentContexts()).SelectMany(c => c.Descendants).ToList();
        Assert.NotEmpty(contexts);
        Assert.All(contexts, context => Assert.Same(state, context.State));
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
