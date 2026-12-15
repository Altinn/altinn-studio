using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class DataTypeTaskIdsMigrationTests
{
    private static AppFile Metadata(byte[] content, string name = AppPaths.Metadata) =>
        new(AppPath.Parse(name), content);

    private static MigrationResult Plan(TestApp app, bool canEdit = true) =>
        DataTypeTaskIdsMigration.Plan(Metadata(app.ReadBytes(AppPaths.Metadata)), canEdit);

    private static MigrationResult Plan(string text) => Plan(TestApp.Empty().WithFile(AppPaths.Metadata, text));

    [Fact]
    public void RepeatedIdsKeepTheirIndividualTasksAndPdfIntents()
    {
        var source = BpmnBuilder.Metadata(
            BpmnBuilder.FormDataType("model", "Task_1", true),
            BpmnBuilder.FormDataType("model", "Task_2", false)
        );

        var result = Plan(source);

        Assert.Equal(MigrationStatus.Completed, result.Status);
        var warning = Assert.Single(result.Findings, f => f.Code == "metadata.repeatedId");
        Assert.Contains("'model'", warning.Message, StringComparison.Ordinal);
        Assert.Equal(UpgradeFindingKind.Warning, warning.Kind);
        Assert.Equal(["dataTypes[0].id", "dataTypes[1].id"], warning.Evidence.Select(e => e.Symbol));
        var proposed = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits)).Proposed;
        var updated = Assert.IsType<FormsApplicationMetadata>(MetadataEditor.ParseMetadata(proposed));
        Assert.Equal(["Task_1", "Task_2"], updated.DataTypes.Select(t => Assert.Single(t.ListedTasks)));
        Assert.All(updated.DataTypes, t => Assert.Null(t.TaskId));
        var pdf = PdfMetadataPlan.Create(updated);
        Assert.NotNull(pdf);
        Assert.Equal("Task_1", Assert.Single(pdf.Tasks).TaskId);
        var again = Plan(pdf.Updated);
        Assert.Empty(again.Edits);
        Assert.Equal(warning.Code, Assert.Single(again.Findings).Code);
    }

    [Fact]
    public void AnUnboundDeclarationStaysUnboundWhenItsIdIsRepeated()
    {
        var result = Plan("""{"dataTypes":[{"id":"a","taskId":"x"},{"id":"a"}]}""");
        var proposed = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits)).Proposed;
        var updated = Assert.IsType<FormsApplicationMetadata>(MetadataEditor.ParseMetadata(proposed));
        Assert.Equal("x", Assert.Single(updated.DataTypes[0].ListedTasks));
        Assert.False(new V9TaskBinding(updated.DataTypes[1]).IsTaskBound);
    }

    [Fact]
    public void RepeatedIdsDoNotMakeConflictingBindingsSafe()
    {
        var source = """
            {"dataTypes":[{"id":"a","taskId":"X","taskIds":["Y"],"enablePdfCreation":true},{"id":"a","taskId":"Z"}]}
            """;
        var result = Plan(source);
        Assert.Equal(MigrationStatus.Manual, result.Status);
        var proposed = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits)).Proposed;
        var updated = Assert.IsType<FormsApplicationMetadata>(MetadataEditor.ParseMetadata(proposed));
        Assert.Equal("X", updated.DataTypes[0].TaskId?.Value);
        Assert.Equal("Y", Assert.Single(updated.DataTypes[0].ListedTasks));
        Assert.Equal("Z", Assert.Single(updated.DataTypes[1].ListedTasks));
        Assert.Null(PdfMetadataPlan.Create(updated));
    }

    [Theory]
    [InlineData("""{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""")]
    [InlineData("invalid")]
    public void EvidenceAndEditsUseThePathObservedByTheSource(string text)
    {
        const string path = "App/config/ApplicationMetadata.json";
        var source = Metadata(Encoding.UTF8.GetBytes(text), path);
        var result = DataTypeTaskIdsMigration.Plan(source);
        Assert.Equal(path, Assert.Single(Assert.Single(result.Findings).Evidence).Path.Value);
        if (MetadataEditor.ParseMetadata(source.Bytes.Span) is null)
            Assert.Empty(result.Edits);
        else
            Assert.Equal(path, Assert.Single(result.Edits).Path.Value);
    }

    [Fact]
    public void LegacyTaskIdHasAVerifiedAutomaticRepair()
    {
        foreach (var app in new[] { TaskBindingApps.Legacy, TaskBindingApps.Commented })
        {
            var source = app.ReadText(AppPaths.Metadata);
            var result = Plan(app);
            var finding = Assert.Single(result.Findings);
            Assert.Equal("metadata.convertTaskId", finding.Code);
            Assert.Equal(UpgradeFindingKind.Changed, finding.Kind);
            Assert.Equal(UpgradeEvidence.File(AppPaths.Metadata, 1, "model"), Assert.Single(finding.Evidence));
            Assert.Contains("'model'", finding.Message, StringComparison.Ordinal);
            var edit = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits));
            Assert.Equal(app.ReadBytes(AppPaths.Metadata), edit.Expected);
            var after = Encoding.UTF8.GetString(edit.Proposed);
            Assert.Equal(
                source.Replace("\"taskId\":\"Task_1\"", "\"taskIds\":[\"Task_1\"]", StringComparison.Ordinal),
                after
            );
            var second = Plan(after);
            Assert.Empty(second.Edits);
            Assert.Empty(second.Findings);
        }
    }

    [Fact]
    public void ABlockedTargetStillYieldsAnAnalysisWithoutClaimingARepair()
    {
        var result = Plan(TaskBindingApps.Legacy, canEdit: false);
        Assert.Empty(result.Edits);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("metadata.convertTaskId", finding.Code);
        Assert.Equal(UpgradeFindingKind.Unchanged, finding.Kind);
        Assert.Equal(UpgradeEvidence.File(AppPaths.Metadata, 1, "model"), Assert.Single(finding.Evidence));
    }

    [Fact]
    public void AConflictingListPreservesTheOnlyEvidenceOfTheOldBinding()
    {
        var result = Plan(TaskBindingApps.Conflicting);
        Assert.Empty(result.Edits);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("metadata.conflictingBinding", finding.Code);
        Assert.Equal(UpgradeFindingKind.Manual, finding.Kind);
        Assert.Equal(UpgradeEvidence.File(AppPaths.Metadata, 1, "model"), Assert.Single(finding.Evidence));
        Assert.Contains("'model' (taskId 'Task_1')", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateDeclarationsRecordBothEvidenceSitesAndStayManual()
    {
        var result = Plan(TaskBindingApps.Duplicate);
        Assert.Empty(result.Edits);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("metadata.duplicateBinding", finding.Code);
        Assert.Equal(UpgradeFindingKind.Manual, finding.Kind);
        Assert.Equal(
            [UpgradeEvidence.File(AppPaths.Metadata, 1, "model"), UpgradeEvidence.File(AppPaths.Metadata, 1, "model")],
            finding.Evidence
        );
    }

    [Fact]
    public void EmptyTaskIdIsRemovedDirectly()
    {
        var result = Plan(TaskBindingApps.EmptyTaskId);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("metadata.emptyTaskId", finding.Code);
        Assert.Equal(UpgradeFindingKind.Changed, finding.Kind);
        Assert.Equal(UpgradeEvidence.File(AppPaths.Metadata, 1, "model"), Assert.Single(finding.Evidence));
        Assert.Equal(
            """{"dataTypes":[{"id":"model"}]}"""u8.ToArray(),
            Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits)).Proposed
        );
    }

    [Fact]
    public void OneBatchKeepsAmbiguousBindingsAndGroupsEditsByDecision()
    {
        const string source = """
            {
              "title": "🔵 mentions \"taskId\": \"X\"",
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
        var bytes = Encoding.UTF8.GetBytes("\uFEFF" + source.ReplaceLineEndings("\r\n"));
        var result = DataTypeTaskIdsMigration.Plan(Metadata(bytes));
        Assert.True(result.RequiresManualFollowUp);
        Assert.Equal(["TODO", "OK", "OK", "OK"], result.Messages.Select(message => message.Status));
        var converted = Assert.Single(result.Findings, f => f.Code == "metadata.convertTaskId");
        Assert.Equal([5, 8], converted.Evidence.Select(e => e.Line));
        Assert.Equal(["b", "e"], converted.Evidence.Select(e => e.Symbol));
        const string expected = """
            {
              "title": "🔵 mentions \"taskId\": \"X\"",
              "dataTypes": [
                {"id":"a","taskId":"Task_1","TaskId":""},
                {"id":"b","taskIds" : ["Task\u005F2"]},
                {"id":"c","maxCount":1},
                {"id":"d","taskIds":["Task_3","Task_4"]},
                {"id":"e","taskIds":["Task_4"]}
              ],
              "custom":{"taskId":"Task_1"}
            }
            """;
        Assert.Equal(
            Encoding.UTF8.GetBytes("\uFEFF" + expected.ReplaceLineEndings("\r\n")),
            Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits)).Proposed
        );
        var again = Plan(expected);
        Assert.Empty(again.Edits);
        Assert.Equal("metadata.duplicateBinding", Assert.Single(again.Findings).Code);
    }

    [Theory]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":5}]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x","taskIds":null}]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x","taskIds":"x"}]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x","taskIds":["x",42]}]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x","taskIds":[],"TaskIds":["x"]}]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","id":"b","taskId":"x"}]}""")]
    [InlineData("""{"dataTypes":[{"id":"a","taskId":"x"}],"DataTypes":[]}""")]
    [InlineData("""{"dataTypes":{} }""")]
    [InlineData("{")]
    public void MalformedOrAmbiguousBindingsAreManual(string text)
    {
        var result = Plan(text);
        Assert.Empty(result.Edits);
        Assert.True(result.RequiresManualFollowUp);
    }

    [Fact]
    public void InvalidUtf8IsNeverReencoded()
    {
        var result = DataTypeTaskIdsMigration.Plan(Metadata(Encoding.Latin1.GetBytes("""{"title":"søknad"}""")));
        Assert.Empty(result.Edits);
        Assert.Equal("metadata.unreadable", Assert.Single(result.Findings).Code);
    }

    [Fact]
    public async Task LaterEditsMustPreserveBothVerifiedBindingsAndUnresolvedDeclarations()
    {
        using var app = new TempAppFolder();
        var path = AppPaths.ProjectRelative(AppPaths.Metadata);
        const string source = """
            {"dataTypes":[{"id":"a","taskId":"X"},{"id":"b","taskId":"Y","taskIds":["Z"]}]}
            """;
        app.Write(path, source);
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var workspaceApp = UpgradeApp.From(workspace);
        var result = DataTypeTaskIdsMigration.Plan(await workspaceApp.Read(AppPaths.Metadata, token));
        workspace.ApplyEdits("bindings", result.Edits);
        var file = Assert.Single(result.Edits).Path;
        var fullFile = workspaceApp.ResolveOsPath(file);

        var beforeCombined = await File.ReadAllBytesAsync(fullFile, token);
        var combined = (await File.ReadAllTextAsync(fullFile, token)).Insert(1, "/* another change */");
        var combinedBytes = Encoding.UTF8.GetBytes(combined);
        workspace.ApplyEdits("later", [WorkspaceEdit.Replace(file, beforeCombined, combinedBytes)]);
        Assert.Throws<InvalidDataException>(() =>
            workspace.ApplyEdits("later", [WorkspaceEdit.Delete(file, combinedBytes)])
        );
        Assert.Throws<InvalidDataException>(() =>
            workspace.ApplyEdits("later", [WorkspaceEdit.Replace(file, combinedBytes, Encoding.UTF8.GetBytes(source))])
        );
        Assert.Throws<InvalidDataException>(() =>
            workspace.ApplyEdits(
                "later",
                [
                    WorkspaceEdit.Replace(
                        file,
                        combinedBytes,
                        Encoding.UTF8.GetBytes(combined.Replace("X", "other", StringComparison.Ordinal))
                    ),
                ]
            )
        );
        var lostConflict = combined.Replace("\"taskId\":\"Y\",", "", StringComparison.Ordinal);
        var unrelated = WorkspaceEdit.Create(AppPath.Parse(file.Value + ".new"), [1]);
        var mistaken = WorkspaceEdit.Replace(file, combinedBytes, Encoding.UTF8.GetBytes(lostConflict));
        var failure = Assert.Throws<InvalidDataException>(() => workspace.ApplyEdits("later", [unrelated, mistaken]));
        Assert.Contains("bindings", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(workspaceApp.ResolveOsPath(unrelated.Path)));
        Assert.Equal(combined, await File.ReadAllTextAsync(fullFile, token));
        Assert.Equal(source, app.Read(path));
    }

    [Fact]
    public async Task PlanningDoesNotWriteAndTheBatchRejectsAnInterveningEdit()
    {
        using var app = new TempAppFolder();
        app.WriteRepository(TaskBindingApps.Commented);
        var result = DataTypeTaskIdsMigration.Plan(
            await app.App.Read(AppPaths.Metadata, TestContext.Current.CancellationToken)
        );
        var path = AppPaths.ProjectRelative(AppPaths.Metadata);
        Assert.Equal(TaskBindingApps.Commented.ReadText(AppPaths.Metadata), app.Read(path));
        app.Write(path, "{}");
        Assert.Throws<IOException>(() => app.Apply(result));
        Assert.Equal("{}", app.Read(path));
    }
}
