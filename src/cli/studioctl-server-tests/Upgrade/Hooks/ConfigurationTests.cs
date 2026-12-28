using Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class ConfigurationTests
{
    [Fact]
    public void ReadsTaskBindingsFieldsAndSourcePackageVersions()
    {
        const string metadata = """
            {
              "id": "org/sample",
              "dataTypes": [
                { "id": "model", "appLogic": { "autoCreate": true, "classRef": "App.Model" }, "taskId": "Entry" },
                { "id": "receipt", "appLogic": { "classRef": "App.Receipt", "autoDeleteOnProcessEnd": true },
                  "taskId": "Entry", "taskIds": ["Entry","Receipt"], "enablePdfCreation": false },
                { "id": "ref-data-as-pdf" }
              ],
              "dataFields": [ { "id": "version", "path": "Info.Version", "dataTypeId": "model" } ],
              "presentationFields": [ { "id": "period", "path": "Info.Period", "dataTypeId": "model" } ],
            }
            """;
        const string process = """
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process">
              <bpmn:process id="Process">
                <bpmn:startEvent id="Start" />
                <bpmn:task id="Entry" />
                <bpmn:task id="Receipt" />
                <bpmn:serviceTask id="Pdf">
                  <bpmn:extensionElements>
                    <altinn:taskExtension><altinn:taskType>pdf</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
                <bpmn:endEvent id="End" />
              </bpmn:process>
            </bpmn:definitions>
            """;
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.7.0" />
                <PackageReference Include="Example.Library" Version="1.3.5-alpha" />
              </ItemGroup>
            </Project>
            """;
        Assert.True(FormsApplicationMetadataDocument.TryParse(TextContent.From(metadata).Encode(), out var app, out _));
        Assert.True(FormsProcessDocument.TryParse(TextContent.From(process).Encode(), out var bpmn, out _));
        Assert.True(ProjectFileDocument.TryParse(TextContent.From(project).Encode(), out var source, out _));
        var config = new Configuration(app, bpmn, [source]);
        Assert.Equal("org/sample", config.AppId);
        Assert.Equal(["Entry", "Pdf", "Receipt"], config.Tasks.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("pdf", config.Tasks["Pdf"]);
        Assert.Equal("example.library 1.3.5-alpha", config.Package("example.library"));
        Assert.Equal(["Entry"], config.Forms["model"].Tasks);
        Assert.True(config.Forms["model"].Data.AutoCreate);
        Assert.Equal("App.Model", config.Forms["model"].Data.ClassRef);
        Assert.Equal(["Entry", "Receipt"], config.Forms["receipt"].Tasks);
        Assert.False(config.Forms["receipt"].Conflict);
        Assert.True(config.Forms["receipt"].Delete);
        Assert.False(config.Forms["receipt"].Data.EnablePdfCreation);
        Assert.Empty(config.Forms["ref-data-as-pdf"].Tasks);
        Assert.Equal("model", config.Values["version"].DataTypeId);
        Assert.Equal("Info.Version", config.Values["version"].Path);
        Assert.Equal("model", config.Texts["period"].DataTypeId);
        Assert.Equal("Info.Period", config.Texts["period"].Path);
    }

    [Fact]
    public void MissingInputsLeaveNoKnownBindingsOrVersions()
    {
        var config = new Configuration(null, null, []);
        Assert.Equal("App", config.AppId);
        Assert.Empty(config.Tasks);
        Assert.Empty(config.Forms);
        Assert.Equal("Example.Library", config.Package("Example.Library"));
    }
}
