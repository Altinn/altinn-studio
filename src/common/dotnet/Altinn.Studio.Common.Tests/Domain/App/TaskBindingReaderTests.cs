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
            .WithoutFile(TestApp.MetadataPath)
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
        Assert.Equal(TaskBindingReader.Process, bindings.Process?.Value);
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(TaskBindingIssue.MissingDataType, bindings.CheckDefaultDataType("Task_1", null));

        // A second file differing only by case makes this source ambiguous. Earlier observations stay valid.
        reader.Read(TestAppSource.Path(TestApp.MetadataPath), TaskBindingApps.Legacy.ReadText(TestApp.MetadataPath));
        Assert.Null(bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(TaskBindingIssue.MetadataUnavailable, reader.Build().CheckDefaultDataType("Task_1", "model"));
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
        var bindings = Read(TestApp.Empty().WithFile(TaskBindingReader.Process, content));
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
        app = metadata is null ? app.WithoutFile(TestApp.MetadataPath) : app.WithFile(TestApp.MetadataPath, metadata);

        Assert.Equal(TaskBindingIssue.MetadataUnavailable, Read(app).CheckDefaultDataType("Task_1", "model"));
    }

    [Fact]
    public void DuplicateIdsBlockEvenUnrelatedBindings()
    {
        var bindings = Read(
            TaskBindingApps
                .SingleTask("data")
                .WithFile(TestApp.MetadataPath, """{"dataTypes":[{"id":"a"},{"id":"model"},{"id":"a"}]}""")
        );

        Assert.Equal(new DuplicateDataType("a", [0, 2]), Assert.Single(bindings.DuplicateDataTypes));
        Assert.Equal(TaskBindingIssue.DuplicateDataTypeId, bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Null(bindings.CheckDefaultDataType(null, null));
    }
}
