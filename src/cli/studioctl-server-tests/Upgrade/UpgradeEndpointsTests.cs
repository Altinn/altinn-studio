using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeEndpointsTests
{
    [Fact]
    public void FallbackMessagesMapEditedAndCleanStepsToOkAndSkip()
    {
        var edited = new UpgradeStep(
            "app.launchSettings",
            "Launch settings",
            new MigrationResult(edits: [WorkspaceEdit.Replace("file", [1], [2])])
        );
        Assert.False(edited.IsUnchanged);
        Assert.Equal("OK", Assert.Single(OldResponses.ToStepResponse(edited).Messages).Status);

        var clean = new UpgradeStep(
            "app.pdfServiceTasks",
            "PDF service tasks",
            new MigrationResult(),
            "No flags remain"
        );
        Assert.True(clean.IsUnchanged);
        Assert.Equal(
            new Endpoints.UpgradeMessageResponse("No flags remain", "SKIP"),
            Assert.Single(OldResponses.ToStepResponse(clean).Messages)
        );
    }
}
