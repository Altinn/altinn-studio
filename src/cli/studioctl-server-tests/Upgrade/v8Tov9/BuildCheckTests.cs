using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers the build of the upgraded app at the end of the upgrade: an app that does not build is reported with its
/// errors as manual work.
/// </summary>
public sealed class BuildCheckTests
{
    private static readonly string _folder = Path.Combine(Path.GetTempPath(), "app");

    private static async Task<IReadOnlyList<(string Status, string Text)>> Check(string output, int exitCode)
    {
        var result = await V8Tov9Upgrade.CheckBuild(
            _folder,
            _ => Task.FromResult((output, exitCode)),
            TestContext.Current.CancellationToken
        );
        return [.. result.Messages.Select(static message => (message.Status, message.Text))];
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

        var messages = await Check(output, 1);

        Assert.Equal(
            [
                (
                    "TODO",
                    "The upgraded app does not build yet: dotnet build reports 2 error(s). Fix them, then run dotnet "
                        + "build again."
                ),
                (
                    "TODO",
                    Path.Combine("App", "Code", "FailServiceTask.cs")
                        + "(9,32): error CS0535: 'FailServiceTask' does not implement interface member "
                        + "'IServiceTask.DefineExecute(PipelineBuilder.ServiceTask)'"
                ),
                (
                    "TODO",
                    Path.Combine("App", "config", "process", "process.bpmn")
                        + "(64,7): error ALTINNAPP1030: Exclusive gateway 'Gateway_07jde91' reads [\"gatewayAction\"]"
                ),
            ],
            messages
        );
    }

    [Fact]
    public void MakesPathsRelativeWhenTheAppIsBehindALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link on Windows needs extra rights.");
        using var app = new TempAppFolder();
        Directory.CreateDirectory(Path.Combine(app.Root, "target", "copy"));
        Directory.CreateSymbolicLink(Path.Combine(app.Root, "link"), Path.Combine(app.Root, "target"));
        // The temporary folder on macOS is itself behind a link, to the same path under /private.
        var root = Directory.Exists("/private" + app.Root) ? "/private" + app.Root : app.Root;

        var errors = BuildCheck.FindErrors(
            $"{root}/target/copy/App/A.cs(1,1): error CS0001: x\n{app.Root}/link/copy/App/B.cs(1,1): error CS0001: x",
            Path.Combine(app.Root, "link", "copy")
        );

        Assert.Equal(["App/A.cs(1,1): error CS0001: x", "App/B.cs(1,1): error CS0001: x"], errors);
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

        var messages = await Check(output, 1);

        Assert.Equal(BuildCheck.MaxListedErrors + 2, messages.Count);
        Assert.StartsWith("... and 3 more.", messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaysSoWhenTheAppBuilds()
    {
        var messages = await Check("", 0);

        Assert.Equal("OK", Assert.Single(messages).Status);
    }

    [Fact]
    public async Task AFailedBuildWithoutErrorLinesIsStillReported()
    {
        var messages = await Check("Build FAILED.", 1);

        Assert.Equal("TODO", Assert.Single(messages).Status);
        Assert.Contains("exited with code 1", Assert.Single(messages).Text, StringComparison.Ordinal);
    }
}
