using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace Altinn.App.Core.Tests.LayoutExpressions;

public class CircularHiddenTests
{
    private const string HiddenByItself = """
        [{ "id": "a", "type": "Input", "dataModelBindings": { "simpleBinding": "hide" }, "hidden": ["equals", ["component", "a"], "hide"] }]
        """;

    private const string OneHiddenByTheOther = """
        [
            { "id": "a", "type": "Input", "dataModelBindings": { "simpleBinding": "hide" }, "hidden": ["equals", ["component", "b"], "hide"] },
            { "id": "b", "type": "Input", "dataModelBindings": { "simpleBinding": "show" }, "hidden": ["equals", ["component", "a"], "hide"] }
        ]
        """;

    private const string HiddenByEachOther = """
        [
            { "id": "a", "type": "Input", "dataModelBindings": { "simpleBinding": "hide" }, "hidden": ["equals", ["component", "b"], "hide"] },
            { "id": "b", "type": "Input", "dataModelBindings": { "simpleBinding": "hide" }, "hidden": ["equals", ["component", "a"], "hide"] }
        ]
        """;

    private const string GroupHiddenByItsContent = """
        [
            { "id": "group", "type": "Group", "children": ["a"], "hidden": ["equals", ["component", "a"], "hide"] },
            { "id": "a", "type": "Input", "dataModelBindings": { "simpleBinding": "hide" } }
        ]
        """;

    private const string RowsHiddenByTheirContent = """
        [
            { "id": "group", "type": "RepeatingGroup", "children": ["a"], "dataModelBindings": { "group": "rows" }, "hiddenRow": ["equals", ["component", "a"], "hide"] },
            { "id": "a", "type": "Input", "dataModelBindings": { "simpleBinding": "rows.answer" } }
        ]
        """;

    [Theory]
    [InlineData(HiddenByItself, "a")]
    [InlineData(OneHiddenByTheOther, "b")]
    [InlineData(HiddenByEachOther, "")]
    [InlineData(GroupHiddenByItsContent, "group, a")]
    [InlineData(RowsHiddenByTheirContent, "group__group_row[1], a[1]")]
    public async Task ConditionThatComesBackToAComponent_ReadsItAsShown(string layout, string hidden)
    {
        Assert.Equal(hidden, await GetHidden(CreateState(layout), askLastFirst: false));
        Assert.Equal(hidden, await GetHidden(CreateState(layout), askLastFirst: true));

        // Removal of hidden data can start in a state of its own, and go on in the one that the data accessor has
        var otherState = CreateState(layout);
        Assert.Equal(
            hidden,
            await GetHidden(otherState.WithDataAccessor(otherState.DataAccessor), askLastFirst: false)
        );
    }

    [Fact]
    public async Task ConditionsEvaluatedAtTheSameTime_DoNotLookLikeACircle()
    {
        for (int i = 0; i < 100; i++)
        {
            var state = CreateState(GroupHiddenByItsContent);
            await state.GetComponentContexts();

            string[] hidden = await Task.WhenAll(
                Enumerable.Range(0, 8).Select(_ => Task.Run(() => GetHidden(state, askLastFirst: false)))
            );

            Assert.All(hidden, components => Assert.Equal("group, a", components));
        }
    }

    private static async Task<string> GetHidden(LayoutEvaluatorState state, bool askLastFirst)
    {
        var contexts = (await state.GetComponentContexts()).SelectMany(page => page.Descendants).ToList();
        List<string> hidden = [];
        foreach (var context in askLastFirst ? Enumerable.Reverse(contexts) : contexts)
        {
            if (await context.IsHidden(evaluateRemoveWhenHidden: false))
            {
                hidden.Add($"{context.Component?.Id}{(context.RowIndices is [var row] ? $"[{row}]" : "")}");
            }
        }

        return string.Join(", ", askLastFirst ? Enumerable.Reverse(hidden) : hidden);
    }

    private static LayoutEvaluatorState CreateState(string components)
    {
        var instance = new Instance { Data = [] };
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "default" };
        instance.Data.Add(dataElement);
        using var page = JsonDocument.Parse($$"""{ "data": { "layout": {{components}} } }""");
        var folder = new UiFolderComponent(
            [PageComponent.Parse(page.RootElement, "page", "layout")],
            "layout",
            new DataType { Id = "default" }
        );
        using var data = JsonDocument.Parse(
            """{ "hide": "hide", "show": "show", "rows": [{ "answer": "show" }, { "answer": "hide" }] }"""
        );

        return DynamicClassBuilder
            .DataAccessorFromJsonDocument(
                instance,
                Mock.Of<ITranslationService>(),
                new LayoutModel([folder], null),
                new FrontEndSettings(),
                data.RootElement,
                gatewayAction: null,
                language: null,
                dataElement
            )
            .GetLayoutEvaluatorState()!;
    }
}
