using Altinn.App.Core.Internal.Expressions;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CalculatedField;

public class CalculatedFieldTests
{
    public class Model
    {
        public string? FirstName { get; set; }

        public string? Secret { get; set; }

        public string FullName => $"{FirstName} Nordmann";

        public string Initials => $"{FirstName?[0]}";
    }

    [Fact]
    public async Task RemoveHiddenData_RemovesWhatACalculatedFieldHidesButNotTheCalculatedField()
    {
        var model = new Model { FirstName = "Kari", Secret = "answer" };
        var state = await LayoutTestUtils.GetLayoutModelTools(model, "CalculatedField");

        await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: true);

        Assert.Null(model.Secret);
        Assert.Equal("Kari Nordmann", model.FullName);
    }

    [Theory]
    [InlineData("Kari", 0)]
    [InlineData(null, 1)]
    public async Task RequiredCalculatedField_IsMissingOnlyWhenItIsEmpty(string? firstName, int expectedIssues)
    {
        var state = await LayoutTestUtils.GetLayoutModelTools(new Model { FirstName = firstName }, "CalculatedField");

        Assert.Equal(expectedIssues, (await LayoutEvaluator.RunLayoutValidationsForRequired(state)).Count);
    }
}
