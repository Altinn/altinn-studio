#nullable enable
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Altinn.Studio.DataModeling.Generation;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Interfaces;
using Designer.Tests.Utils;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

/// <summary>
/// Hosts that edit <c>applicationmetadata.json</c> as JSON add the data type of a new data model with
/// <see cref="AppDataTypeJson.Apply"/>. What it writes must match what Designer writes.
/// </summary>
public class AppDataTypeJsonParityTests
{
    private const string ModelName = "model";

    // Designer writes its typed model, which also has the properties that are not set. Each must hold the value
    // an app reads when the property is missing: false, or an empty list.
    private static readonly string[] s_onlyDesignerWrites =
    [
        "allowAnonymousOnStateless",
        "autoDeleteOnProcessEnd",
        "disallowUserCreate",
        "disallowUserDelete",
        "enableFileScan",
        "validationErrorOnPendingFileScan",
        "enabledFileAnalysers",
        "enabledFileValidators",
    ];

    private const string ModelJsonSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "model.schema.json",
          "type": "object",
          "@xsdRootElement": "model",
          "properties": { "name": { "type": "string" } }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Apply_NewDataType_WritesWhatDesignerWrites(bool isV9OrNewer)
    {
        GeneratedDatamodel generated = await CreateSchemaModelService()
            .GenerateDatamodel(
                new GenerateDatamodelRequest
                {
                    ModelName = ModelName,
                    Schema = JsonNode.Parse(ModelJsonSchema)!,
                    ApplicationMetadata = new ApplicationMetadata("ttd/app") { DataTypes = [] },
                    IsV9OrNewer = isV9OrNewer,
                }
            );
        JsonObject designerDataType = JsonNode.Parse(generated.ApplicationMetadata)!["dataTypes"]!
            .AsArray()
            .Single()!
            .AsObject();
        string classRef = designerDataType["appLogic"]!["classRef"]!.GetValue<string>();

        JsonObject applicationMetadata = new() { ["dataTypes"] = new JsonArray() };
        AppDataTypeJson.Apply(applicationMetadata, ModelName, classRef, isV9OrNewer);
        JsonObject appliedDataType = applicationMetadata["dataTypes"]![0]!.AsObject();

        Assert.Equal(isV9OrNewer, !appliedDataType.ContainsKey("enablePdfCreation"));
        AssertSameValues(appliedDataType, designerDataType, s_onlyDesignerWrites);
    }

    private static void AssertSameValues(JsonObject applied, JsonObject designer, string[] onlyDesignerWrites)
    {
        Assert.Equal(
            designer.Select(property => property.Key).Except(onlyDesignerWrites).Order(),
            applied.Select(property => property.Key).Order()
        );
        foreach (string propertyName in onlyDesignerWrites.Where(designer.ContainsKey))
        {
            JsonNode? designerValue = designer[propertyName];
            Assert.True(
                designerValue is JsonArray { Count: 0 } || JsonNode.DeepEquals(designerValue, JsonValue.Create(false)),
                $"Designer writes '{propertyName}' as {designerValue?.ToJsonString()}, which is not what a missing property means."
            );
        }

        foreach ((string propertyName, JsonNode? appliedValue) in applied)
        {
            JsonNode? designerValue = designer[propertyName];
            if (appliedValue is JsonObject appliedObject)
            {
                AssertSameValues(appliedObject, designerValue!.AsObject(), onlyDesignerWrites);
                continue;
            }

            Assert.True(
                JsonNode.DeepEquals(appliedValue, designerValue),
                $"'{propertyName}' is {appliedValue?.ToJsonString()} but Designer writes {designerValue?.ToJsonString()}."
            );
        }
    }

    private static SchemaModelService CreateSchemaModelService() =>
        new(
            new AltinnGitRepositoryFactory(TestDataHelper.GetTestDataRepositoriesRootDirectory()),
            TestDataHelper.LogFactory,
            TestDataHelper.ServiceRepositorySettings,
            TestDataHelper.XmlSchemaToJsonSchemaConverter,
            TestDataHelper.JsonSchemaToXmlSchemaConverter,
            TestDataHelper.ModelMetadataToCsharpConverter,
            new Mock<IApplicationMetadataService>().Object,
            new Mock<IAppVersionService>().Object
        );
}
