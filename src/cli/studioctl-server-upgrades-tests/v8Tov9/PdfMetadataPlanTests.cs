using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.PdfServiceTaskMigration;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

public sealed class PdfMetadataPlanTests
{
    [Fact]
    public void CompactMetadataKeepsEveryOtherProperty()
    {
        var json = """{"dataTypes":[{ "id": "model", "enablePdfCreation": true, "maxCount": 1 }]}""";
        var plan = Create(json);

        Assert.Equal("""{"dataTypes":[{ "id": "model", "maxCount": 1 }]}""", plan.Updated);
    }

    [Fact]
    public void FileWithoutTheFlagIsUntouched()
    {
        var json = """{"id":"ttd/myapp"}""";
        var plan = Create(json);

        Assert.Same(json, plan.Updated);
        Assert.Empty(plan.Tasks);
        Assert.Empty(plan.UnboundModels);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("\"enablePdfCreation\": true,", true)]
    [InlineData("\"enablePdfCreation\": false,", false)]
    public void FormDataTypeRequiresPdfOnlyWhenTheFlagIsTrue(string flagProperty, bool requiresPdf)
    {
        var plan = Create(
            $$"""
            {
              "dataTypes": [
                {
                  "id": "model",
                  "taskId": "Task_1",
                  {{flagProperty}}
                  "appLogic": { "classRef": "Altinn.App.Models.model" }
                }
              ]
            }
            """
        );

        (string TaskId, string? DataTypeId)[] expected = requiresPdf ? [("Task_1", "model")] : [];
        Assert.Equal(expected, plan.Tasks.Select(t => (t.TaskId, t.DataTypeIds.Single())));
    }

    [Fact]
    public void AConflictingBindingBlocksRetiringItsPdfFlag()
    {
        const string source = """
            {"dataTypes":[
                {"id":"model","taskId":"A","taskIds":["B"],"enablePdfCreation":true,"appLogic":{"classRef":"Model"}}
            ]}
            """;
        var document = Assert.IsType<MetadataBindings>(MetadataBindings.Parse(source));

        Assert.Null(PdfMetadataPlan.Create(document));
    }

    [Fact]
    public void AnUnrelatedConflictStaysVisibleWhileAnotherModelsPdfIsMigrated()
    {
        const string source = """
            {"dataTypes":[
                {"id":"other","taskId":"A","taskIds":["B"]},
                {"id":"model","taskId":"C","enablePdfCreation":true,"appLogic":{"classRef":"Model"}}
            ]}
            """;
        var plan = Create(source);

        Assert.Equal("C", Assert.Single(plan.Tasks).TaskId);
        Assert.Equal(source.Replace("\"enablePdfCreation\":true,", "", StringComparison.Ordinal), plan.Updated);
    }

    [Fact]
    public void FormDataTypesAreListedOncePerTaskInDocumentOrder()
    {
        var plan = Create(
            """
            {
              "dataTypes": [
                { "id": "first", "taskId": "Task_1", "enablePdfCreation": true, "appLogic": { "classRef": "A" } },
                { "id": "second", "taskIds": ["Task_2", "Task_1", "Task_2"], "enablePdfCreation": true, "appLogic": { "classRef": "B" } },
                { "id": "third", "taskId": "Task_1", "enablePdfCreation": true, "appLogic": { "classRef": "C" } }
              ]
            }
            """
        );

        Assert.Equal(["Task_1", "Task_2"], plan.Tasks.Select(t => t.TaskId));
        Assert.Equal(["first", "second", "third"], plan.Tasks[0].DataTypeIds);
        Assert.Equal(["second"], plan.Tasks[1].DataTypeIds);
    }

    private static PdfMetadataPlan Create(string text) =>
        Assert.IsType<PdfMetadataPlan>(
            PdfMetadataPlan.Create(Assert.IsType<MetadataBindings>(MetadataBindings.Parse(text)))
        );
}
