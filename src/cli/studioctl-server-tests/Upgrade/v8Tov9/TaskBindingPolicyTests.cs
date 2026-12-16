using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class TaskBindingPolicyTests
{
    [Theory]
    [InlineData("""{"dataTypes":[]}""")]
    [InlineData("""{"dataTypes":[{"id":"model","taskIds":["wrong"]}]}""")]
    [InlineData("""{"dataTypes":[{"id":"different","taskIds":["Task_1"]}]}""")]
    [InlineData("""{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""")]
    [InlineData("""{"dataTypes":[{"id":"model","taskIds":["Task_1","extra"]}]}""")]
    [InlineData("""{"dataTypes":[{"id":"model","taskIds":["Task_1"],"taskIds":["Task_1"]}]}""")]
    [InlineData("""{"dataTypes":[{"id":"model","taskIds":["Task_1",null]}]}""")]
    public void DisappearanceOfADiagnosticIsNotProofOfPreservation(string candidate)
    {
        var original = Assert.IsType<FormsApplicationMetadata>(
            FormsApplicationMetadata.Parse(TaskBindingApps.Legacy.ReadText(AppPaths.Metadata))
        );
        Assert.False(
            TaskBindingPolicy.Preserves(
                original,
                FormsApplicationMetadata.Parse(candidate),
                [TaskIdEdit.ReplaceWithList]
            )
        );
    }

    [Fact]
    public void VerificationRequiresAnEditForEachPositionAndCannotJustifyAConflict()
    {
        var original = Read("""{"id":"model","taskId":"a","taskIds":["b"]}""");
        var lostTask = Read("""{"id":"model","taskIds":["b"]}""");
        Assert.False(TaskBindingPolicy.Preserves(original, lostTask, [TaskIdEdit.Remove]));
        Assert.False(TaskBindingPolicy.Preserves(original, original, []));
        Assert.False(TaskBindingPolicy.Preserves(original, original, [TaskIdEdit.Keep, TaskIdEdit.Keep]));
        Assert.True(TaskBindingPolicy.Preserves(original, original, [TaskIdEdit.Keep]));
    }

    [Fact]
    public void RemovingAScalarPreservesAnExplicitEmptyList()
    {
        var original = Read("""{"id":"model","taskId":null,"taskIds":[]}""");
        var withList = Read("""{"id":"model","taskIds":[]}""");
        Assert.True(TaskBindingPolicy.Preserves(original, withList, [TaskIdEdit.Remove]));
        Assert.False(TaskBindingPolicy.Preserves(original, Read("""{"id":"model"}"""), [TaskIdEdit.Remove]));
    }

    [Fact]
    public void ConvertingOneEntryDoesNotJustifyChangingAnother()
    {
        const string untouched = """{"id":"a","taskIds":["A"],"taskId":"B","TaskId":"C"}""";
        var original = Read($$"""{"id":"a","taskId":"A"},{{untouched}}""");
        var converted = Read($$"""{"id":"a","taskIds":["A"]},{{untouched}}""");
        var lostDeclaration = Read("""{"id":"a","taskIds":["A"]},{"id":"a","taskIds":["A"],"taskId":"C"}""");
        TaskIdEdit[] edits = [TaskIdEdit.ReplaceWithList, TaskIdEdit.Keep];
        Assert.True(TaskBindingPolicy.Preserves(original, converted, edits));
        Assert.False(TaskBindingPolicy.Preserves(original, lostDeclaration, edits));
    }

    [Fact]
    public void AManualConflictRetainsTheEarlierModelIdThroughSubsequentEdits()
    {
        var original = Read("""{"id":"A","taskId":"t"},{"id":"B","ID":"C","taskId":"u"}""");
        var retained = Read("""{"id":"A","taskIds":["t"]},{"id":"B","ID":"C","taskId":"u"}""");
        var changed = Read("""{"id":"A","taskIds":["t"]},{"id":"D","ID":"C","taskId":"u"}""");
        TaskIdEdit[] edits = [TaskIdEdit.ReplaceWithList, TaskIdEdit.Keep];
        Assert.True(TaskBindingPolicy.Preserves(original, retained, edits));
        Assert.False(TaskBindingPolicy.Preserves(original, changed, edits));
    }

    private static FormsApplicationMetadata Read(string items) =>
        Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse($$"""{"dataTypes":[{{items}}]}"""));
}
