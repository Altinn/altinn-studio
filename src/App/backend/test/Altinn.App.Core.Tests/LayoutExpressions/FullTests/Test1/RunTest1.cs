#nullable disable
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Layout;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.Test1;

public class RunTest1
{
    // Functionality for validation data model references has been removed, but might be reintroduced in the future
    // [Fact]
    // public async Task ValidateDataModel()
    // {
    //     var state = await LayoutTestUtils.GetLayoutModelTools(new DataModel(), "Test1");
    //     var errors = state.GetModelErrors();
    //     Assert.Empty(errors);
    // }

    [Fact]
    public async Task DoNotRemoveAnyData_WhenPageExpressionIsFalse()
    {
        var state = await LayoutTestUtils.GetLayoutModelTools(
            new DataModel
            {
                Some = new()
                {
                    Data = new() { Binding = "don't hide second page", Binding2 = 1235 },
                },
            },
            "Test1"
        );
        var hidden = await LayoutEvaluator.GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: false);
        Assert.Empty(hidden);
    }

    [Fact]
    public async Task RemoveData_WhenPageExpressionIsTrue()
    {
        var state = await LayoutTestUtils.GetLayoutModelTools(
            new DataModel
            {
                Some = new()
                {
                    Data = new() { Binding = "hideSecondPage", Binding2 = 1235 },
                },
            },
            "Test1"
        );
        var hidden = await LayoutEvaluator.GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: false);
        Assert.Equivalent(
            new DataReference[]
            {
                new DataReference()
                {
                    Field = "some.data.binding3",
                    DataElementIdentifier = state.GetDefaultDataElementId(),
                },
                new DataReference()
                {
                    Field = "some.data.binding2",
                    DataElementIdentifier = state.GetDefaultDataElementId(),
                },
            },
            hidden,
            strict: true
        );
    }

    [Fact]
    public async Task RunLayoutValidationsForRequired_InvalidComponentHidden_ReturnsNoIssus()
    {
        var state = await LayoutTestUtils.GetLayoutModelTools(
            new DataModel
            {
                Some = new()
                {
                    Data = new() { Binding = "hideSecondPage", Binding2 = 1235 },
                },
            },
            "Test1"
        );
        var validationIssues = await LayoutEvaluator.RunLayoutValidationsForRequired(state);
        Assert.Empty(validationIssues);
    }

    [Fact]
    public async Task RunLayoutValidationsForRequired_InvalidComponentHidden_ReturnsSingleIssue()
    {
        var state = await LayoutTestUtils.GetLayoutModelTools(
            new DataModel
            {
                Some = new()
                {
                    Data = new() { Binding = "don't hide second page", Binding2 = 1235 },
                },
            },
            "Test1"
        );
        var validationIssues = await LayoutEvaluator.RunLayoutValidationsForRequired(state);
        var issue = Assert.Single(validationIssues);
        Assert.Equal("required", issue.Code);
        Assert.Equal("some.data.binding3", issue.Field);
    }
}

public class DataModel
{
    [JsonPropertyName("some")]
    public Some Some { get; set; }
}

public class Some
{
    [JsonPropertyName("data")]
    public Data Data { get; set; }
}

public class Data
{
    [JsonPropertyName("binding")]
    public string Binding { get; set; }

    [JsonPropertyName("binding2")]
    public int Binding2 { get; set; }

    [JsonPropertyName("binding3")]
    public string Binding3 { get; set; }
}
