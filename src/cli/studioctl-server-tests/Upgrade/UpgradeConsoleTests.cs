using System.Globalization;
using Altinn.Studio.Cli.Upgrade;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeConsoleTests
{
    [Fact]
    public void Report_CollectsStepsAndMessagesInEmissionOrder()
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

    [Fact]
    public void FreeText_WritesPlainText()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);

        using (UpgradeConsole.Use(output, error))
        {
            UpgradeConsole.WriteLine("A step");
            UpgradeConsole.WriteLine("typed line");
            UpgradeConsole.WriteErrorLine("error line");
        }

        Assert.Equal($"A step{Environment.NewLine}typed line{Environment.NewLine}", output.ToString());
        Assert.Contains("error line", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void MisuseThrows()
    {
        Assert.Throws<InvalidOperationException>(() => UpgradeConsole.WriteLine("nope"));
    }
}
