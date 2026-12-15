using System;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class V9UiBindingsTests
{
    private static V9UiBindings Read(TestApp app)
    {
        AppPath? metadataPath = null;
        FormsApplicationMetadata? metadata = null;
        AppPath? processPath = null;
        FormsProcess? process = null;

        foreach (var file in app.Paths)
        {
            var path = AppPath.Parse(file);
            if (path.Equals(AppPaths.Metadata, StringComparison.OrdinalIgnoreCase))
            {
                metadata =
                    metadataPath is null && TextContent.TryDecode(app.ReadBytes(file), out TextContent? text)
                        ? FormsApplicationMetadata.Parse(text)
                        : null;
                metadataPath = path;
            }
            else if (path.Equals(AppPaths.Process, StringComparison.OrdinalIgnoreCase))
            {
                process =
                    processPath is null && TextContent.TryDecode(app.ReadBytes(file), out TextContent? text)
                        ? FormsProcess.TryParse(text)
                        : null;
                processPath = path;
            }
        }

        return V9UiBindings.From(metadataPath, metadata, processPath, process);
    }

    [Fact]
    public void BuildsFromMetadataAndProcessWithNullDocumentsRepresentingUnreadableFiles()
    {
        var app = TaskBindingApps
            .SingleTask("data")
            .WithoutFile(AppPaths.Metadata)
            .WithFile("App/Config/ApplicationMetadata.json", "\uFEFF{/* c */\"DataTypes\":[{\"ID\":\"model\"},]}");

        var bindings = Read(app);
        Assert.Equal("App/Config/ApplicationMetadata.json", bindings.Metadata?.Value);
        Assert.Equal(AppPaths.Process, bindings.Process?.Value);
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(V9UiBindingIssue.MissingDataType, bindings.CheckDefaultDataType("Task_1", null));

        var unreadable = V9UiBindings.From(bindings.Metadata, null, bindings.Process, null);
        Assert.Equal(V9UiBindingIssue.ProcessUnavailable, unreadable.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(V9UiBindingIssue.MetadataUnavailable, unreadable.CheckDefaultDataType(null, "model"));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("payment")]
    [InlineData("signing")]
    public void RequiredTaskNeedsAnExactModelId(string type)
    {
        Assert.True(V9BuiltInTaskTypes.IsBuiltIn(type));
        var bindings = Read(TaskBindingApps.SingleTask(type));
        Assert.Equal(V9UiBindingIssue.MissingDataType, bindings.CheckDefaultDataType("Task_1", " "));
        Assert.Equal(V9UiBindingIssue.UndeclaredDataType, bindings.CheckDefaultDataType("Task_1", "Model"));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
    }

    [Theory]
    [InlineData("confirmation")]
    [InlineData("feedback")]
    [InlineData("pdf")]
    [InlineData("subformPdf")]
    [InlineData("eFormidling")]
    [InlineData("fiksArkiv")]
    public void OnlyTheDeclaredTaskCanOmitItsBinding(string type)
    {
        Assert.True(V9BuiltInTaskTypes.IsBuiltIn(type));
        var bindings = Read(TaskBindingApps.SingleTask(type));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", null));
        Assert.Equal(V9UiBindingIssue.MissingDataType, bindings.CheckDefaultDataType("task_1", null));
    }

    [Fact]
    public void TheFallbackImplementationDoesNotProveThatAUiCanOmitItsModel()
    {
        Assert.True(V9BuiltInTaskTypes.IsBuiltIn(V9BuiltInTaskTypes.NullType));
        Assert.Null(V9BuiltInTaskTypes.RequiresDefaultDataType(V9BuiltInTaskTypes.NullType));
    }

    [Theory]
    [InlineData("DATA")]
    [InlineData(" Payment ")]
    [InlineData(" feedback ")]
    [InlineData("PDF")]
    [InlineData("custom")]
    public void UnknownTypesRemainDistinctFromKnownRequiredAndOptionalTypes(string type)
    {
        var bindings = Read(TaskBindingApps.SingleTask(type));
        Assert.False(V9BuiltInTaskTypes.IsBuiltIn(type));
        Assert.Equal(type, bindings.TaskType("Task_1"));
        Assert.Null(V9BuiltInTaskTypes.RequiresDefaultDataType(type));
        Assert.Equal(V9UiBindingIssue.UnknownTaskType, bindings.CheckDefaultDataType("Task_1", null));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
    }

    [Theory]
    [InlineData("<definitions>")]
    [InlineData("<definitions><process/></definitions>")]
    [InlineData(
        """<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"><process/><process/></definitions>"""
    )]
    [InlineData(
        """<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"><process><task id="t"/><task id="t"/></process></definitions>"""
    )]
    [InlineData("<!DOCTYPE definitions><definitions><process/></definitions>")]
    public void ProcessUncertaintyIsDifferentFromAnOptionalTask(string content)
    {
        var bindings = Read(TestApp.Empty().WithFile(AppPaths.Process, content));
        Assert.Equal(V9UiBindingIssue.ProcessUnavailable, bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Null(bindings.CheckDefaultDataType(null, null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("""{"dataTypes":{}}""")]
    [InlineData("""{"dataTypes":[{"id":"model"},{"id":"model"},{}]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","ID":"model"}]}""")]
    [InlineData("""{"dataTypes":[],"dataTypes":[{"id":"model"}]}""")]
    public void MissingOrInvalidMetadataCannotAuthorizeARequiredBinding(string? metadata)
    {
        var app = TaskBindingApps.SingleTask("data");
        app = metadata is null ? app.WithoutFile(AppPaths.Metadata) : app.WithFile(AppPaths.Metadata, metadata);

        Assert.Equal(V9UiBindingIssue.MetadataUnavailable, Read(app).CheckDefaultDataType("Task_1", "model"));
    }

    [Fact]
    public void RejectsDocumentWithoutPathAndChecksDeclaredIdsDirectly()
    {
        var app = TaskBindingApps
            .SingleTask("data")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"a"},{"id":"model"},{"id":"a"}]}""");
        var metadata = FormsApplicationMetadata.Parse(app.ReadText(AppPaths.Metadata));
        var process = FormsProcess.TryParse(app.ReadText(AppPaths.Process));

        Assert.Throws<ArgumentException>(() => V9UiBindings.From(null, metadata, null, null));
        Assert.Throws<ArgumentException>(() => V9UiBindings.From(null, null, null, process));

        var bindings = Read(app);
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "a"));
        Assert.Equal(V9UiBindingIssue.UndeclaredDataType, bindings.CheckDefaultDataType("Task_1", "unknown"));
    }

    [Fact]
    public void SubformAlwaysRequiresADeclaredDataType()
    {
        var app = TaskBindingApps.SingleTask("data");
        var bindings = Read(app);

        Assert.Equal(V9UiBindingIssue.MissingDataType, bindings.CheckSubformDefaultDataType(null));
        Assert.Equal(V9UiBindingIssue.MissingDataType, bindings.CheckSubformDefaultDataType(" "));
        Assert.Equal(V9UiBindingIssue.UndeclaredDataType, bindings.CheckSubformDefaultDataType("unknown"));
        Assert.Null(bindings.CheckSubformDefaultDataType("model"));

        var withoutApp = V9UiBindings.From(null, null, null, null);
        Assert.Equal(V9UiBindingIssue.MissingDataType, withoutApp.CheckSubformDefaultDataType(null));
        Assert.Null(withoutApp.CheckSubformDefaultDataType("model"));

        var unreadableMetadata = Read(app.WithFile(AppPaths.Metadata, "{"));
        Assert.Equal(V9UiBindingIssue.MetadataUnavailable, unreadableMetadata.CheckSubformDefaultDataType("model"));
    }
}
