using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class DataTypeTaskIdsTests
{
    private const string Id = "app.dataTypeTaskIds";

    private static Task<UpgradeRun> Run(string metadata) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Metadata, metadata), new DataTypeTaskIds());

    [Fact]
    public async Task MovesTheTaskToTheListAndLeavesEverythingElseAsWritten()
    {
        var run = await Run(
            """
            {
              // The data types of the app.
              "dataTypes": [
                { "id": "model", "taskId": "Task_1", "appLogic": {} },
                { "id": "attachment" }
              ]
            }
            """
        );

        Assert.Equal(
            """
            {
              // The data types of the app.
              "dataTypes": [
                { "id": "model", "taskIds": ["Task_1"], "appLogic": {} },
                { "id": "attachment" }
              ]
            }
            """,
            run.Text(AppPaths.Metadata)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(AppPaths.Metadata)], step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("metadata.convertTaskId", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal([new Evidence(AppPath.Parse(AppPaths.Metadata), 4, "model")], finding.Evidence);
    }

    [Fact]
    public async Task RemovesATaskThatTheListAlreadyHas()
    {
        var run = await Run("""{"dataTypes":[{"id":"model","taskId":"Task_1","taskIds":["Task_1","Task_2"]}]}""");

        Assert.Equal("""{"dataTypes":[{"id":"model","taskIds":["Task_1","Task_2"]}]}""", run.Text(AppPaths.Metadata));
        Assert.Equal("metadata.redundantTaskId", Assert.Single(run.Findings).Code);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("null")]
    public async Task RemovesATaskThatBindsToNothing(string taskId)
    {
        var run = await Run($$"""{"dataTypes":[{"id":"model","taskId":{{taskId}}}]}""");

        Assert.Equal("""{"dataTypes":[{"id":"model"}]}""", run.Text(AppPaths.Metadata));
        Assert.Equal("metadata.emptyTaskId", Assert.Single(run.Findings).Code);
    }

    [Fact]
    public async Task ReadsAListWrittenAsNullAsNoList()
    {
        var run = await Run("""{"dataTypes":[{"id":"model","taskId":"Task_1","taskIds":null}]}""");

        Assert.Equal("""{"dataTypes":[{"id":"model","taskIds":["Task_1"]}]}""", run.Text(AppPaths.Metadata));
    }

    [Fact]
    public async Task LeavesATaskThatTheListLeavesOutToAPerson()
    {
        const string metadata = """{"dataTypes":[{"id":"model","taskId":"Task_1","taskIds":["Task_2"]}]}""";

        var run = await Run(metadata);

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("metadata.conflictingBinding", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("'model'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADataTypeThatDoesNotParseIsReportedAndDoesNotKeepTheOthersBack()
    {
        var run = await Run(
            """{"dataTypes":[{"id":"a","taskId":7},{"id":"b","taskId":"Task_1"},{"taskId":"Task_2"}]}"""
        );

        Assert.Equal(
            """{"dataTypes":[{"id":"a","taskId":7},{"id":"b","taskIds":["Task_1"]},{"taskId":"Task_2"}]}""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal(
            ["file.unreadablePart", "metadata.convertTaskId", "file.unreadablePart"],
            run.Findings.Select(finding => finding.Code)
        );
        Assert.Contains("/dataTypes/0/taskId", run.Findings.First().Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"dataTypes":[{"id":"model","taskIds":["Task_1"]},{"id":"attachment"}]}""")]
    [InlineData("""{"id":"org/app"}""")]
    public async Task HasNothingToSayAboutAnAppWithoutTaskId(string metadata)
    {
        var run = await Run(metadata);

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.Equal("No data type has a taskId", step.CleanMessage);
    }

    [Fact]
    public async Task HasNothingToSayAboutAnAppWithoutTheFile()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new DataTypeTaskIds());

        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task KeepsTheByteOrderMarkAndTheLineEndings()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        var text = "{\r\n  \"dataTypes\": [\r\n    { \"id\": \"model\", \"taskId\": \"Task_1\" }\r\n  ]\r\n}\r\n";
        var app = TestApp.Empty().WithFile(AppPaths.Metadata, [.. bom, .. System.Text.Encoding.UTF8.GetBytes(text)]);

        var run = await UpgradeRun.Of(app, new DataTypeTaskIds());

        var after = run.Result.Find(AppPath.Parse(AppPaths.Metadata))?.Content.Bytes.ToArray() ?? [];
        Assert.Equal(bom, after[..3]);
        Assert.Equal(
            text.Replace("\"taskId\": \"Task_1\"", "\"taskIds\": [\"Task_1\"]", StringComparison.Ordinal),
            run.Text(AppPaths.Metadata)
        );
    }
}
