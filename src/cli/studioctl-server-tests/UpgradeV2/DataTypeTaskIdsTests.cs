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
    public async Task ADataTypeThatDoesNotParseIsLeftAsItIsAndDoesNotKeepTheOthersBack()
    {
        var run = await Run(
            """{"dataTypes":[{"id":"a","taskId":7},{"id":"b","taskId":"Task_1"},{"taskId":"Task_2"}]}"""
        );

        Assert.Equal(
            """{"dataTypes":[{"id":"a","taskId":7},{"id":"b","taskIds":["Task_1"]},{"taskId":"Task_2"}]}""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal("metadata.convertTaskId", Assert.Single(run.Findings).Code);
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

    [Fact]
    public async Task RemovingAnEmptyTaskIdPreservesAnExplicitEmptyTaskIdsList()
    {
        var run = await Run("""{"dataTypes":[{"id":"model","taskId":null,"taskIds":[]}]}""");

        Assert.Equal("""{"dataTypes":[{"id":"model","taskIds":[]}]}""", run.Text(AppPaths.Metadata));
        Assert.Equal("metadata.emptyTaskId", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task RepeatedIdsKeepTheirIndividualTasksAndLeaveUnboundAndConflictingEntriesIntact()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                """{"dataTypes":[{"id":"a","taskId":"X","taskIds":["Y"]},{"id":"a","taskId":"Z"},{"id":"b","taskId":"T"},{"id":"b"}]}"""
            );

        var run = await UpgradeRun.Of(app, new DataTypes(), new DataTypeTaskIds());

        Assert.Equal(
            """{"dataTypes":[{"id":"a","taskId":"X","taskIds":["Y"]},{"id":"a","taskIds":["Z"]},{"id":"b","taskIds":["T"]},{"id":"b"}]}""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Equal(2, run.Step("app.dataTypes").Findings.Count(f => f.Code == "metadata.repeatedId"));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal(
            ["metadata.conflictingBinding", "metadata.convertTaskId", "metadata.convertTaskId"],
            run.Step(Id).Findings.Select(f => f.Code)
        );
    }

    [Fact]
    public async Task OneBatchKeepsDuplicateTaskIdsAndMigratesTheRestWithEscapesAndUntouchedCustomSections()
    {
        const string source = """
            {
              "title": "mentions \"taskId\": \"X\"",
              "dataTypes": [
                {"id":"a","taskId":"Task_1","TaskId":""},
                {"id":"b","TaskId" : "Task\u005F2"},
                {"id":"c","taskId":null,"maxCount":1},
                {"id":"d","taskId":"Task_3","taskIds":["Task_3","Task_4"]},
                {"id":"e","taskId":"Task_4"}
              ],
              "custom":{"taskId":"Task_1"}
            }
            """;

        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Metadata, source),
            new DataTypes(),
            new DataTypeTaskIds()
        );

        Assert.Equal(
            """
            {
              "title": "mentions \"taskId\": \"X\"",
              "dataTypes": [
                {"id":"a","taskId":"Task_1","TaskId":""},
                {"id":"b","taskIds" : ["Task_2"]},
                {"id":"c","maxCount":1},
                {"id":"d","taskIds":["Task_3","Task_4"]},
                {"id":"e","taskIds":["Task_4"]}
              ],
              "custom":{"taskId":"Task_1"}
            }
            """,
            run.Text(AppPaths.Metadata)
        );
        Assert.Equal("/dataTypes/0/taskId", Assert.Single(run.Step("app.dataTypes").Findings).Evidence[0].Symbol);
        Assert.Equal(
            ["metadata.convertTaskId", "metadata.emptyTaskId", "metadata.redundantTaskId", "metadata.convertTaskId"],
            run.Step(Id).Findings.Select(f => f.Code)
        );
    }

    [Theory]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x","taskIds":["x",42]}]}""", "/dataTypes/0/taskIds/1")]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x","taskIds":[],"TaskIds":["x"]}]}""", "/dataTypes/0/taskIds")]
    [InlineData("""{"dataTypes":[{"id":"a","id":"b","taskId":"x"}]}""", "/dataTypes/0/id")]
    public async Task MalformedOrDuplicateBindingsAreReportedByDataTypesCheckAndSkipped(string metadata, string symbol)
    {
        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Metadata, metadata),
            new DataTypes(),
            new DataTypeTaskIds()
        );

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(symbol, Assert.Single(run.Step("app.dataTypes").Findings).Evidence[0].Symbol);
    }

    [Theory]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x"}],"DataTypes":[]}""", "file.unreadablePart")]
    [InlineData("""{"dataTypes":{} }""", "file.unreadablePart")]
    [InlineData("{", "file.unreadable")]
    public async Task UnreadableMetadataDocumentBlocksTheMigration(string metadata, string code)
    {
        var run = await Run(metadata);

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Equal(code, Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
    }

    [Fact]
    public async Task InvalidUtf8MetadataBlocksTheMigration()
    {
        var bytes = System.Text.Encoding.Latin1.GetBytes("""{"title":"søknad"}""");
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Metadata, bytes), new DataTypeTaskIds());

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(bytes, run.Result.Find(AppPath.Parse(AppPaths.Metadata))?.Content.Bytes.ToArray());
    }
}
