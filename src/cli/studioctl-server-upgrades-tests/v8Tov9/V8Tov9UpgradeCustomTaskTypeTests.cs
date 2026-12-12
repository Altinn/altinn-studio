using Altinn.Studio.StudioctlServer.Studioctl;
using static Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9.BpmnBuilder;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

/// <summary>
/// Checks that the upgrade runs the custom task type check. The csproj upgrade and semantic analysis are skipped so
/// the run stays offline and local.
/// </summary>
public sealed class V8Tov9UpgradeCustomTaskTypeTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Upgrade_WarnsAboutACustomTaskType()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
              <PackageReference Include="Altinn.App.Core" Version="9.0.0" />
            </ItemGroup></Project>
            """
        );
        _app.Write("config/process/process.bpmn", Process(Task("Task_1", "data"), Task("Task_Sftp", "sftp")));

        var report = new UpgradeReport();
        await OfflineUpgrade.Run(_app.Root, report);

        var step = Assert.Single(report.Steps, step => step.Name == "Custom task types");
        var finding = Assert.Single(report.Findings, item => item.RuleId == step.RuleId);
        var message = Assert.Single(UpgradePresentation.Messages(finding));
        Assert.Equal(UpgradeMessageStatus.Warning, message.Status);
        Assert.StartsWith(
            "The process uses the custom task type(s) 'sftp' (Task_Sftp).",
            message.Text,
            StringComparison.Ordinal
        );
    }
}
