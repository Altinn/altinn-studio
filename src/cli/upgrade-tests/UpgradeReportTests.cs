using Altinn.Studio.Cli.Upgrade;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeReportTests
{
    [Fact]
    public void ATypedMessageBelongsToTheStepThatStartedIt()
    {
        var report = new UpgradeReport();

        var first = report.BeginStep("First");
        first.Ok("ok");
        var second = report.BeginStep("Second");
        second.Add("todo", UpgradeMessageStatus.Todo);
        first.Skip("skip");
        second.Add("A detail", UpgradeMessageStatus.Info);

        Assert.Equal(["First", "Second"], report.Steps.Select(step => step.Name));
        Assert.Equal(
            [(UpgradeMessageStatus.Ok, "ok"), (UpgradeMessageStatus.Skip, "skip")],
            report.Steps[0].Messages.Select(message => (message.Status, message.Text))
        );
        Assert.Equal(
            [(UpgradeMessageStatus.Todo, "todo"), (UpgradeMessageStatus.Info, "A detail")],
            report.Steps[1].Messages.Select(message => (message.Status, message.Text))
        );
    }
}
