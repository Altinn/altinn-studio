using System;
using System.Linq;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class TaskBindingReaderTests
{
    private static TaskBindings Read(TestApp app)
    {
        var reader = new TaskBindingReader();
        TestAppSource.Read(app, reader);
        return reader.Build();
    }

    [Fact]
    public void DescriptionAndBindingReadersObserveTheSameFilesInAnyOrder()
    {
        var app = TaskBindingApps
            .SingleTask("data")
            .WithoutFile(AppPaths.Metadata)
            .WithFile("App/Config/ApplicationMetadata.json", "\uFEFF{/* c */\"DataTypes\":[{\"ID\":\"model\"},]}");
        var reader = new TaskBindingReader();
        var description = new AppDescriptionReader();
        foreach (var file in app.Paths.Reverse())
        {
            var path = TestAppSource.Path(file);
            if (description.Needs(path))
                description.Read(path, app.ReadText(file));
            if (reader.Needs(path))
                reader.Read(path, app.ReadBytes(file));
        }

        var bindings = reader.Build();
        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(description.Build());
        Assert.Equal("App/Config/ApplicationMetadata.json", bindings.Metadata?.Value);
        Assert.Equal(AppPaths.Process, bindings.Process?.Value);
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(TaskBindingIssue.MissingDataType, bindings.CheckDefaultDataType("Task_1", null));

        // A second file differing only by case makes this source ambiguous. Earlier observations stay valid.
        reader.Read(TestAppSource.Path(AppPaths.Metadata), TaskBindingApps.Legacy.ReadText(AppPaths.Metadata));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(TaskBindingIssue.MetadataUnavailable, reader.Build().CheckDefaultDataType("Task_1", "model"));
    }

    [Fact]
    public void AlreadyParsedMetadataAndRawFilesShareTheSameAmbiguityRules()
    {
        var app = TaskBindingApps.SingleTask("data");
        var reader = new TaskBindingReader();
        var path = TestAppSource.Path("App/Config/ApplicationMetadata.json");
        var metadata = MetadataBindings.Parse(app.ReadText(AppPaths.Metadata));
        reader.Read(TestAppSource.Path(AppPaths.Process), app.ReadText(AppPaths.Process));
        reader.ReadMetadata(path, metadata);
        var valid = reader.Build();
        Assert.Same(path, valid.Metadata);
        Assert.Null(valid.CheckDefaultDataType("Task_1", "model"));

        reader.Read(TestAppSource.Path(AppPaths.Metadata), app.ReadBytes(AppPaths.Metadata));
        Assert.Equal(TaskBindingIssue.MetadataUnavailable, reader.Build().CheckDefaultDataType("Task_1", "model"));
        Assert.Null(valid.CheckDefaultDataType("Task_1", "model"));

        reader = new TaskBindingReader();
        reader.ReadMetadata(path, null);
        reader.ReadMetadata(TestAppSource.Path(AppPaths.Metadata), metadata);
        Assert.Equal(TaskBindingIssue.MetadataUnavailable, reader.Build().CheckDefaultDataType("Task_1", "model"));
        Assert.Throws<ArgumentException>(() => reader.ReadMetadata(TestAppSource.Path(AppPaths.Process), metadata));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("payment")]
    [InlineData("signing")]
    public void RequiredTaskNeedsAnExactModelId(string type)
    {
        var bindings = Read(TaskBindingApps.SingleTask(type));
        Assert.Equal(TaskBindingIssue.MissingDataType, bindings.CheckDefaultDataType("Task_1", " "));
        Assert.Equal(TaskBindingIssue.UndeclaredDataType, bindings.CheckDefaultDataType("Task_1", "Model"));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
    }

    [Theory]
    [InlineData("confirmation")]
    [InlineData("feedback")]
    [InlineData("pdf")]
    [InlineData("fiksArkiv")]
    public void OnlyTheDeclaredTaskCanOmitItsBinding(string type)
    {
        var bindings = Read(TaskBindingApps.SingleTask(type));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", null));
        Assert.Equal(TaskBindingIssue.MissingDataType, bindings.CheckDefaultDataType("task_1", null));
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
        Assert.Equal(type, bindings.TaskType("Task_1"));
        Assert.Null(BuiltInTaskTypes.RequiresDefaultDataType(type));
        Assert.Equal(TaskBindingIssue.UnknownTaskType, bindings.CheckDefaultDataType("Task_1", null));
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
        Assert.Equal(TaskBindingIssue.ProcessUnavailable, bindings.CheckDefaultDataType("Task_1", "model"));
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

        Assert.Equal(TaskBindingIssue.MetadataUnavailable, Read(app).CheckDefaultDataType("Task_1", "model"));
    }

    [Fact]
    public void DuplicateIdsBlockNewBindingsButNotTheTransferOfAnExistingReference()
    {
        var bindings = Read(
            TaskBindingApps
                .SingleTask("data")
                .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"a"},{"id":"model"},{"id":"a"}]}""")
        );

        Assert.Equal(new DuplicateDataType("a", [0, 2]), Assert.Single(bindings.DuplicateDataTypes));
        Assert.Equal(TaskBindingIssue.DuplicateDataTypeId, bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Null(bindings.CheckDefaultDataType(null, null));
        Assert.IsType<TaskSettings.Changed>(TaskSettings.CarryForwardDefaultDataType(bindings, "Task_1", "a", null));
        Assert.Equal(
            new TaskSettings.InvalidBinding(TaskBindingIssue.UndeclaredDataType),
            TaskSettings.CarryForwardDefaultDataType(bindings, "Task_1", "unknown", null)
        );
    }
}
