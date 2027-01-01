using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public class ComponentValuesTests
{
    private const string Layout = """
        { "data": { "layout": [
            { "id": "rows", "type": "RepeatingGroup", "children": ["choice"], "dataModelBindings": { "group": "rows" } },
            { "id": "choice", "type": "Dropdown", "dataModelBindings": { "simpleBinding": "rows.choice" } }
        ] } }
        """;

    [Theory]
    [InlineData("rows.choices", null, "[1,0]")]
    [InlineData("rows.choices", "other", "[0] [1]")]
    [InlineData("rows", null, "[0] [1]")]
    public async Task RowsOfAList_AreInTheRowOfTheComponentOnlyInTheSameDataModel(
        string list,
        string? dataType,
        string expected
    )
    {
        using var page = JsonDocument.Parse(Layout);
        var folder = new UiFolderComponent(
            [PageComponent.Parse(page.RootElement, "page", "layout")],
            "layout",
            new DataType { Id = "default" }
        );
        var data = new InstanceDataAccessorFake(
            new Instance { Data = [] },
            applicationMetadata: null,
            Mock.Of<ITranslationService>(),
            new LayoutModel([folder], null),
            new(),
            gatewayAction: null,
            language: null
        );
        data.Add(
            new DataElement { DataType = "default" },
            Parse("""{ "rows": [{ "choices": [] }, { "choices": [{ "a": "a" }] }] }""")
        );
        data.Add(
            new DataElement { DataType = "other" },
            Parse("""{ "rows": { "choices": [{ "a": "a" }, { "a": "b" }] } }""")
        );
        var component = (await data.GetLayoutEvaluatorState().GetComponentContexts())
            .Single()
            .Descendants.Single(context => context.Component?.Id == "choice" && context.RowIndices is [1]);

        var rows = await ComponentValues.GetRows(new ModelBinding { Field = list, DataType = dataType }, component);

        Assert.Equal(expected, string.Join(' ', rows.Select(row => $"[{string.Join(',', row.RowIndices ?? [])}]")));
    }

    private static object Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return DynamicClassBuilder.DataObjectFromJsonDocument(document.RootElement);
    }
}
