using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers the build of the upgraded app at the end of the upgrade: an app that does not build is reported with its
/// errors as to-dos, and the upgrade ends with the exit code for manual follow-up.
/// </summary>
public sealed class BuildCheckTests
{
    private static readonly string _folder = Path.Combine(Path.GetTempPath(), "app");

    private static async Task<(int ExitCode, IReadOnlyList<UpgradeMessage> Messages)> Check(string output, int exitCode)
    {
        var report = new UpgradeReport();
        int result;
        using (UpgradeConsole.Use(report, TextWriter.Null))
        {
            result = await V8Tov9Upgrade.CheckBuild(
                _folder,
                Path.Combine(_folder, "App", "App.csproj"),
                TestContext.Current.CancellationToken,
                _ => Task.FromResult((output, exitCode))
            );
        }

        return (result, Assert.Single(report.Steps).Messages);
    }

    [Fact]
    public async Task ListsEachErrorOnceRelativeToTheApp()
    {
        var project = Path.Combine(_folder, "App", "App.csproj");
        var task = Path.Combine(_folder, "App", "Code", "FailServiceTask.cs");
        var process = Path.Combine(_folder, "App", "config", "process", "process.bpmn");
        var output = $"""
              Determining projects to restore...
            {task}(9,32): error CS0535: 'FailServiceTask' does not implement interface member 'IServiceTask.DefineExecute(PipelineBuilder.ServiceTask)' [{project}]
            {process}(64,7): error ALTINNAPP1030: Exclusive gateway 'Gateway_07jde91' reads ["gatewayAction"] [{project}]
            {task}(9,32): error CS0535: 'FailServiceTask' does not implement interface member 'IServiceTask.DefineExecute(PipelineBuilder.ServiceTask)' [{project}]
            {task}(12,5): warning CS1998: This async method lacks 'await' operators [{project}]
            """;

        var (exitCode, messages) = await Check(output, 1);

        Assert.Equal(3, exitCode);
        Assert.Equal(
            [
                (
                    UpgradeMessageStatus.Todo,
                    "The upgraded app does not build yet: dotnet build reports 2 error(s). Fix them, then run dotnet "
                        + "build again."
                ),
                (
                    UpgradeMessageStatus.Todo,
                    Path.Combine("App", "Code", "FailServiceTask.cs")
                        + "(9,32): error CS0535: 'FailServiceTask' does not implement interface member "
                        + "'IServiceTask.DefineExecute(PipelineBuilder.ServiceTask)'"
                ),
                (
                    UpgradeMessageStatus.Todo,
                    Path.Combine("App", "config", "process", "process.bpmn")
                        + "(64,7): error ALTINNAPP1030: Exclusive gateway 'Gateway_07jde91' reads [\"gatewayAction\"]"
                ),
            ],
            messages.Select(static message => (message.Status, message.Text))
        );
    }

    [Fact]
    public async Task CutsALongListShort()
    {
        var output = string.Join(
            "\n",
            Enumerable
                .Range(1, BuildCheck.MaxListedErrors + 3)
                .Select(static line => $"A.cs({line},1): error CS0001: x")
        );

        var (_, messages) = await Check(output, 1);

        Assert.Equal(BuildCheck.MaxListedErrors + 2, messages.Count);
        Assert.StartsWith("... and 3 more.", messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaysSoWhenTheAppBuilds()
    {
        var (exitCode, messages) = await Check("", 0);

        Assert.Equal(0, exitCode);
        Assert.Equal(UpgradeMessageStatus.Ok, Assert.Single(messages).Status);
    }

    [Fact]
    public async Task AFailedBuildWithoutErrorLinesIsStillReported()
    {
        var (exitCode, messages) = await Check("Build FAILED.", 1);

        Assert.Equal(3, exitCode);
        Assert.Equal(UpgradeMessageStatus.Todo, Assert.Single(messages).Status);
        Assert.Contains("exited with code 1", Assert.Single(messages).Text, StringComparison.Ordinal);
    }
}
