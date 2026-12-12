using System.Text.Json;
using Altinn.Studio.AppUpgrade.v8Tov9.PdfServiceTaskMigration;

namespace Altinn.Studio.AppUpgrade.Tests.v8Tov9;

public sealed class ApplicationMetadataPdfRewriterTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<(ApplicationMetadataPdfRewriter Rewriter, string After)> Strip(string json)
    {
        var file = _app.Write("config/applicationmetadata.json", json);
        var rewriter = new ApplicationMetadataPdfRewriter(file);
        await rewriter.StripEnablePdfCreation();
        return (rewriter, _app.Read("config/applicationmetadata.json"));
    }

    [Fact]
    public async Task LastPropertyInObject_CommaOnPreviousLineIsRemoved()
    {
        // Raw string literals inherit the source file's line endings (CRLF on Windows checkouts),
        // so normalize to LF to match the "\n" assertion below on every platform.
        var json = """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "enablePdfCreation": true
                }
              ]
            }
            """.ReplaceLineEndings("\n");

        var (_, after) = await Strip(json);

        Assert.DoesNotContain("enablePdfCreation", after, StringComparison.Ordinal);
        using var _ = JsonDocument.Parse(after); // still valid JSON
        Assert.Contains("\"id\": \"model\"\n", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CrlfFile_CommaRemovalPreservesLineEndings()
    {
        var json = "{\r\n  \"id\": \"ttd/myapp\",\r\n  \"enablePdfCreation\": true\r\n}\r\n";

        var (_, after) = await Strip(json);

        Assert.DoesNotContain("enablePdfCreation", after, StringComparison.Ordinal);
        Assert.Contains("\"id\": \"ttd/myapp\"\r\n", after, StringComparison.Ordinal);
        using var _ = JsonDocument.Parse(after);
    }

    [Fact]
    public async Task LineWithOtherContent_IsLeftInPlaceWithWarning()
    {
        // Compact formatting: removing the whole line would take "maxCount" with it, so the property
        // must be left for manual removal.
        var json = """
            {
              "dataTypes": [
                { "id": "model", "enablePdfCreation": true, "maxCount": 1 }
              ]
            }
            """;

        var (rewriter, after) = await Strip(json);

        Assert.Contains("enablePdfCreation", after, StringComparison.Ordinal);
        Assert.Contains("maxCount", after, StringComparison.Ordinal);
        Assert.Contains(rewriter.GetWarnings(), w => w.Contains("unexpected formatting", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PropertyInsideStringValue_IsNotStripped()
    {
        var json = """
            {
              "title": { "nb": "\"enablePdfCreation\": true" },
              "enablePdfCreation": false
            }
            """;

        var (_, after) = await Strip(json);

        Assert.Contains("\"nb\": \"\\\"enablePdfCreation\\\": true\"", after, StringComparison.Ordinal);
        Assert.DoesNotContain("\"enablePdfCreation\": false", after, StringComparison.Ordinal);
        using var _ = JsonDocument.Parse(after);
    }

    [Fact]
    public async Task FlagWithUnexpectedCasing_IsStripped()
    {
        // v8 binds the flag via Newtonsoft (case-insensitive), so an odd-cased "EnablePdfCreation"
        // was live under v8 and must be removed, not left behind.
        var json = """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "EnablePdfCreation": true
                }
              ]
            }
            """.ReplaceLineEndings("\n");

        var (_, after) = await Strip(json);

        Assert.DoesNotContain("EnablePdfCreation", after, StringComparison.OrdinalIgnoreCase);
        using var _ = JsonDocument.Parse(after); // still valid JSON
    }

    [Fact]
    public async Task FileWithoutTheFlag_IsUntouched()
    {
        var json = """
            {
              "id": "ttd/myapp"
            }
            """;

        var (rewriter, after) = await Strip(json);

        Assert.Equal(json, after);
        Assert.Empty(rewriter.GetWarnings());
    }

    [Fact]
    public async Task BomIsPreservedThroughStrip_AndAbsenceStaysAbsent()
    {
        var json = "{\n  \"id\": \"ttd/myapp\",\n  \"enablePdfCreation\": true\n}\n";
        var file = _app.WriteBytes(
            "config/applicationmetadata.json",
            [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(json)]
        );

        await new ApplicationMetadataPdfRewriter(file).StripEnablePdfCreation();

        Assert.True(
            _app.ReadBytes("config/applicationmetadata.json") is [0xEF, 0xBB, 0xBF, ..],
            "expected the UTF-8 BOM to be preserved"
        );
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );

        // And the inverse: a BOM-less file must not gain one.
        using var second = new TempAppFolder();
        var secondFile = second.Write("config/applicationmetadata.json", json);

        await new ApplicationMetadataPdfRewriter(secondFile).StripEnablePdfCreation();

        Assert.False(
            second.ReadBytes("config/applicationmetadata.json") is [0xEF, 0xBB, 0xBF, ..],
            "expected no UTF-8 BOM to be introduced"
        );
    }

    [Theory]
    [InlineData("", false)] // unlike v8, whose default is true
    [InlineData("\"enablePdfCreation\": true,", true)]
    [InlineData("\"enablePdfCreation\": false,", false)]
    [InlineData("\"enablePdfCreation\": \"true\",", false)]
    public void FormDataType_RequiresPdfOnlyWhenTheFlagIsTrue(string flagProperty, bool requiresPdf)
    {
        var file = _app.Write(
            "config/applicationmetadata.json",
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

        var tasks = TasksRequiringPdf(file);

        (string TaskId, string? DataTypeId)[] expected = requiresPdf ? [("Task_1", "model")] : [];
        Assert.Equal(expected, tasks.Select(t => (t.TaskId, t.DataTypeIds.Single())));
    }

    [Fact]
    public void FormDataType_RequiresPdfInEveryTaskItsTaskIdsLists()
    {
        var file = _app.Write(
            "config/applicationmetadata.json",
            """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "taskIds": ["Task_1", "Task_2"],
                  "enablePdfCreation": true,
                  "appLogic": { "classRef": "Altinn.App.Models.model" }
                }
              ]
            }
            """
        );

        var tasks = TasksRequiringPdf(file);

        Assert.Equal(["Task_1", "Task_2"], tasks.Select(t => t.TaskId));
        Assert.All(tasks, t => Assert.Equal(["model"], t.DataTypeIds));
    }

    [Fact]
    public void FormDataTypes_AreListedPerTask_InDocumentOrder()
    {
        var file = _app.Write(
            "config/applicationmetadata.json",
            """
            {
              "dataTypes": [
                { "id": "first", "taskId": "Task_1", "enablePdfCreation": true, "appLogic": { "classRef": "A" } },
                { "id": "second", "taskId": "Task_2", "enablePdfCreation": true, "appLogic": { "classRef": "B" } },
                { "id": "third", "taskId": "Task_1", "enablePdfCreation": true, "appLogic": { "classRef": "C" } }
              ]
            }
            """
        );

        var tasks = TasksRequiringPdf(file);

        Assert.Equal(["Task_1", "Task_2"], tasks.Select(t => t.TaskId));
        Assert.Equal(["first", "third"], tasks[0].DataTypeIds);
        Assert.Equal(["second"], tasks[1].DataTypeIds);
    }

    private static IReadOnlyList<TaskRequiringPdf> TasksRequiringPdf(string file)
    {
        var rewriter = new ApplicationMetadataPdfRewriter(file);
        using var metadata = rewriter.Read();
        return rewriter.GetTasksRequiringPdf(metadata.RootElement);
    }
}
