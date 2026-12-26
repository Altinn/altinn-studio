using System.Text.Json;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.HiddenByListPath;

public class HiddenByListPathTests
{
    [Theory]
    [InlineData("askedForFirstRow", true)]
    [InlineData("askedForLength", true)]
    [InlineData("askedForIndexOnObject", false)]
    public async Task RemoveHiddenData_KeepsTheAnswersTheFormShows(string field, bool isKept)
    {
        using var json = JsonDocument.Parse(
            """
            {
                "askedForFirstRow": "answer",
                "askedForLength": "answer",
                "askedForIndexOnObject": "answer",
                "person": { "name": "Kari" },
                "children": [{ "name": "Ola" }]
            }
            """
        );
        var data = DynamicClassBuilder.DataObjectFromJsonDocument(json.RootElement);
        var state = await LayoutTestUtils.GetLayoutModelTools(data, "HiddenByListPath");

        await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: true);

        var value = await state.GetModelData(new ModelBinding { Field = field }, state.GetDefaultDataElementId(), null);
        Assert.Equal(isKept ? "answer" : null, value);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(0, null)]
    public async Task LengthOfAList_IsNotGuessedInARowOfAnUnknownList(int? row, int? expected)
    {
        using var json = JsonDocument.Parse("""{ "children": [{ "name": "Ola" }] }""");
        var data = DynamicClassBuilder.DataObjectFromJsonDocument(json.RootElement);
        var state = await LayoutTestUtils.GetLayoutModelTools(data, "HiddenByListPath");
        var context = new ComponentContext(
            state.DataAccessor,
            component: null,
            rowIndices: row is { } index ? [index] : null,
            state.GetDefaultDataElementId()
        );

        Assert.Equal(expected, await state.LookUpModelData(new ModelBinding { Field = "children.length" }, context));
    }
}
