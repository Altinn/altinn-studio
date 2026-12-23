#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Altinn.Studio.DataModeling.Generation;
using Xunit;

namespace DataModeling.Tests.Generation;

public class AppDataTypeJsonTests
{
    private const string ClassRef = "Altinn.App.Models.model.model";

    [Fact]
    public void Apply_NoDataTypeWithTheId_AddsItForV9()
    {
        JsonObject applicationMetadata = Parse("""{ "id": "ttd/app", "dataTypes": [{ "id": "ref-data-as-pdf" }] }""");

        AppDataTypeChange change = AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true);

        Assert.Equal(AppDataTypeChange.Added, change);
        AssertJson(
            """
            {
              "id": "ttd/app",
              "dataTypes": [
                { "id": "ref-data-as-pdf" },
                {
                  "id": "model",
                  "allowedContentTypes": ["application/xml"],
                  "appLogic": {
                    "autoCreate": true,
                    "classRef": "Altinn.App.Models.model.model",
                    "allowAnonymousOnStateless": false,
                    "autoDeleteOnProcessEnd": false,
                    "disallowUserCreate": false,
                    "disallowUserDelete": false
                  },
                  "maxCount": 1,
                  "minCount": 1,
                  "enableFileScan": false,
                  "validationErrorOnPendingFileScan": false,
                  "enabledFileAnalysers": [],
                  "enabledFileValidators": []
                }
              ]
            }
            """,
            applicationMetadata
        );
    }

    [Fact]
    public void Apply_NoDataTypeWithTheIdInV8_AddsItWithPdfCreationDisabled()
    {
        JsonObject applicationMetadata = Parse("""{ "dataTypes": [] }""");

        AppDataTypeChange change = AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: false);

        Assert.Equal(AppDataTypeChange.Added, change);
        AssertJson(
            """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "allowedContentTypes": ["application/xml"],
                  "appLogic": {
                    "autoCreate": true,
                    "classRef": "Altinn.App.Models.model.model",
                    "allowAnonymousOnStateless": false,
                    "autoDeleteOnProcessEnd": false,
                    "disallowUserCreate": false,
                    "disallowUserDelete": false
                  },
                  "maxCount": 1,
                  "minCount": 1,
                  "enablePdfCreation": false,
                  "enableFileScan": false,
                  "validationErrorOnPendingFileScan": false,
                  "enabledFileAnalysers": [],
                  "enabledFileValidators": []
                }
              ]
            }
            """,
            applicationMetadata
        );
    }

    [Theory]
    [InlineData("""{ "id": "ttd/app" }""")]
    [InlineData("""{ "id": "ttd/app", "dataTypes": null }""")]
    public void Apply_NoDataTypes_CreatesThem(string json)
    {
        JsonObject applicationMetadata = Parse(json);

        AppDataTypeChange change = AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true);

        Assert.Equal(AppDataTypeChange.Added, change);
        Assert.Equal(["id", "dataTypes"], applicationMetadata.Select(property => property.Key));
        Assert.Equal("model", applicationMetadata["dataTypes"]![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void Apply_DataTypeWithoutAppLogic_AddsAppLogic()
    {
        JsonObject applicationMetadata = Parse(
            """{ "dataTypes": [{ "id": "model", "allowedContentTypes": ["text/xml"], "maxCount": 3 }] }"""
        );

        AppDataTypeChange change = AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true);

        Assert.Equal(AppDataTypeChange.Updated, change);
        AssertJson(
            """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "allowedContentTypes": ["text/xml"],
                  "maxCount": 3,
                  "appLogic": { "autoCreate": true, "classRef": "Altinn.App.Models.model.model" }
                }
              ]
            }
            """,
            applicationMetadata
        );
    }

    [Fact]
    public void Apply_AnotherClassRef_SetsTheClassRefOnly()
    {
        JsonObject applicationMetadata = Parse(
            """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "appLogic": { "classRef": "Altinn.App.Models.model", "autoCreate": false, "custom": 1 },
                  "minCount": 0
                }
              ]
            }
            """
        );

        AppDataTypeChange change = AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true);

        Assert.Equal(AppDataTypeChange.Updated, change);
        AssertJson(
            """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "appLogic": { "classRef": "Altinn.App.Models.model.model", "autoCreate": false, "custom": 1 },
                  "minCount": 0
                }
              ]
            }
            """,
            applicationMetadata
        );
    }

    [Fact]
    public void Apply_SameClassRef_ChangesNothing()
    {
        const string Json = """
            {
              "unknown": { "a": [1, 2] },
              "dataTypes": [
                { "id": "model", "appLogic": { "classRef": "Altinn.App.Models.model.model" }, "extra": true }
              ],
              "title": { "nb": "App" }
            }
            """;
        JsonObject applicationMetadata = Parse(Json);

        AppDataTypeChange change = AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: false);

        Assert.Equal(AppDataTypeChange.Unchanged, change);
        AssertJson(Json, applicationMetadata);
    }

    [Fact]
    public void Apply_UnknownProperties_KeepTheirValuesAndOrder()
    {
        JsonObject applicationMetadata = Parse(
            """
            {
              "z": 1,
              "dataTypes": [{ "id": "other", "x": { "y": null } }],
              "a": "text",
              "onEntry": { "show": "select-instance" }
            }
            """
        );

        AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true);

        Assert.Equal(["z", "dataTypes", "a", "onEntry"], applicationMetadata.Select(property => property.Key));
        Assert.Equal(1, applicationMetadata["z"]!.GetValue<int>());
        Assert.Equal("text", applicationMetadata["a"]!.GetValue<string>());
        AssertJson("""{ "id": "other", "x": { "y": null } }""", applicationMetadata["dataTypes"]![0]!);
        Assert.Equal("""{"show":"select-instance"}""", applicationMetadata["onEntry"]!.ToJsonString());
    }

    [Fact]
    public void Apply_DifferentlyCasedPropertyNames_AreMatched()
    {
        JsonObject applicationMetadata = Parse(
            """{ "DataTypes": [{ "Id": "model", "AppLogic": { "ClassRef": "Altinn.App.Models.model" } }] }"""
        );

        AppDataTypeChange change = AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true);

        Assert.Equal(AppDataTypeChange.Updated, change);
        AssertJson(
            """{ "DataTypes": [{ "Id": "model", "AppLogic": { "ClassRef": "Altinn.App.Models.model.model" } }] }""",
            applicationMetadata
        );
    }

    [Theory]
    [InlineData("""{ "dataTypes": [{ "id": "model", "appLogic": { "classRef": "a", "ClassRef": "b" } }] }""")]
    [InlineData("""{ "dataTypes": [{ "id": "model", "appLogic": {}, "AppLogic": {} }] }""")]
    [InlineData("""{ "dataTypes": [], "DataTypes": [] }""")]
    public void Apply_PropertyTwiceWithDifferentCasing_IsRefused(string json)
    {
        JsonObject applicationMetadata = Parse(json);

        Assert.Throws<InvalidOperationException>(() =>
            AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true)
        );
        AssertJson(json, applicationMetadata);
    }

    [Fact]
    public void Apply_DifferentlyCasedAppLogicThatIsNull_IsReplacedInPlace()
    {
        JsonObject applicationMetadata = Parse("""{ "dataTypes": [{ "ID": "model", "APPLOGIC": null, "x": 1 }] }""");

        AppDataTypeJson.Apply(applicationMetadata, "model", ClassRef, isV9OrNewer: true);

        AssertJson(
            """
            {
              "dataTypes": [
                {
                  "ID": "model",
                  "APPLOGIC": { "autoCreate": true, "classRef": "Altinn.App.Models.model.model" },
                  "x": 1
                }
              ]
            }
            """,
            applicationMetadata
        );
    }

    [Fact]
    public void Read_DataTypes_GivesIdsAndClassRefs()
    {
        JsonObject applicationMetadata = Parse(
            """
            {
              "DataTypes": [
                { "id": "ref-data-as-pdf" },
                { "Id": "model", "appLogic": { "CLASSREF": "Altinn.App.Models.model" } }
              ]
            }
            """
        );

        IReadOnlyList<AppDataType> dataTypes = AppDataTypeJson.Read(applicationMetadata);

        Assert.Equal([new("ref-data-as-pdf", null), new("model", "Altinn.App.Models.model")], dataTypes);
    }

    [Theory]
    [InlineData("""{ "id": "ttd/app" }""")]
    [InlineData("""{ "dataTypes": null }""")]
    public void Read_NoDataTypes_GivesNone(string json)
    {
        Assert.Empty(AppDataTypeJson.Read(Parse(json)));
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static void AssertJson(string expected, JsonNode actual) =>
        Assert.Equal(JsonNode.Parse(expected)!.ToJsonString(), actual.ToJsonString());
}
