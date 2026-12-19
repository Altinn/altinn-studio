using System.Text.Json.Nodes;
using Altinn.App.Api.Helpers.Patch;
using Altinn.App.Api.Models;

namespace Altinn.App.Api.Tests.Helpers.Patch;

public class JsonPatchApplierTests
{
    private static JsonNode Document() => JsonNode.Parse("""{"name":null,"tags":["a"],"nested":{"n":1}}""")!;

    [Fact]
    public void Apply_AppliesOperationsInOrderToACopy()
    {
        var document = Document();
        var operations = JsonPatchOperation.ParseList(
            """
            [
                { "op": "test", "path": "/name", "value": null },
                { "op": "replace", "path": "/name", "value": "Ola" },
                { "op": "add", "path": "/tags/-", "value": "b" },
                { "op": "remove", "path": "/tags/0" }
            ]
            """
        );

        var result = JsonPatchApplier.Apply(operations, document);

        var applied = Assert.IsType<JsonPatchApplied>(result.Value);
        Assert.Equal("""{"name":"Ola","tags":["b"],"nested":{"n":1}}""", applied.Document!.ToJsonString());
        // the input document is not changed
        Assert.Equal(Document().ToJsonString(), document.ToJsonString());
    }

    [Fact]
    public void Apply_ReportsAFailedTestAsATestFailure()
    {
        var operations = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/name", "value": "Ola" },
                { "op": "test", "path": "/name", "value": "Kari" },
                { "op": "remove", "path": "/tags" }
            ]
            """
        );

        var result = JsonPatchApplier.Apply(operations, Document());

        var failed = Assert.IsType<JsonPatchFailed>(result.Value);
        Assert.True(failed.IsTestFailure);
        Assert.Equal(1, failed.OperationIndex);
        Assert.Same(operations[1], failed.Operation);
        Assert.Equal(
            "Test operation 1 failed: the value at `/name` is not equal to the expected value.",
            failed.Message
        );
    }

    [Fact]
    public void Apply_ReportsATestOfAMissingLocationAsAnError()
    {
        var operations = JsonPatchOperation.ParseList(
            """
            [
                { "op": "remove", "path": "/nested" },
                { "op": "test", "path": "/nested/n", "value": 1 }
            ]
            """
        );

        var result = JsonPatchApplier.Apply(operations, Document());

        var failed = Assert.IsType<JsonPatchFailed>(result.Value);
        Assert.False(failed.IsTestFailure);
        Assert.Equal(1, failed.OperationIndex);
        Assert.StartsWith("Operation 1 (test `/nested/n`) failed: ", failed.Message);
    }

    [Fact]
    public void Apply_ReportsOtherFailuresWithTheOperationAndPath()
    {
        var operations = JsonPatchOperation.ParseList(
            """
            [
                { "op": "test", "path": "/name", "value": null },
                { "op": "replace", "path": "/missing", "value": 1 }
            ]
            """
        );

        var result = JsonPatchApplier.Apply(operations, Document());

        var failed = Assert.IsType<JsonPatchFailed>(result.Value);
        Assert.False(failed.IsTestFailure);
        Assert.Equal(1, failed.OperationIndex);
        Assert.StartsWith("Operation 1 (replace `/missing`) failed: ", failed.Message);
    }
}
