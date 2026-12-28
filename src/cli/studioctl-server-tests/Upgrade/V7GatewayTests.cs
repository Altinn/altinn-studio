using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class V7GatewayTests
{
    private const string Path = "App/Gateway.cs";
    private static readonly Lazy<CSharpProject> _project = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using System.Collections.Generic;
                using System.Threading.Tasks;
                namespace Altinn.App.Core.Features;
                public class SequenceFlow {}
                public class Instance {}
                public interface IProcessExclusiveGateway { Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> flows, Instance instance); }
                """
            )
        )
    );

    private static Task<UpgradeRun> Run(string code, bool compiled) =>
        UpgradeRun.Of(
            UpgradeRun
                .Snapshot(TestApp.Empty().WithFile(Path, code))
                .WithAnalysis(V7Code.Analysis, compiled ? _project.Value : null),
            new V7Gateway()
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheParameterAndWithTheProjectImportsItsType(bool compiled)
    {
        var run = await Run(
            """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            class Gateway : IProcessExclusiveGateway { public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> flows, Instance instance) => null; }
            class Other : global::Altinn.App.Core.Features.IProcessExclusiveGateway { public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> flows, Instance instance) => null; }
            """,
            compiled
        );
        var type = compiled ? "ProcessGatewayInformation" : "Altinn.App.Core.Models.Process.ProcessGatewayInformation";
        Assert.Equal(
            compiled,
            run.Text(Path).Contains("using Altinn.App.Core.Models.Process;", StringComparison.Ordinal)
        );
        Assert.Equal(2, run.Text(Path).Split($"Instance instance, {type} processGatewayInformation)").Length - 1);
        Assert.Equal(2, run.Findings.Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotShadowNames(bool compiled)
    {
        var run = await Run(
            """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            class ProcessGatewayInformation {}
            class Gateway : IProcessExclusiveGateway { public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> flows, Instance processGatewayInformation) => null; }
            """,
            compiled
        );
        Assert.Contains(
            ", Altinn.App.Core.Models.Process.ProcessGatewayInformation processGatewayInformation2",
            run.Text(Path)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesOtherGatewaysAndAnExistingParameter(bool compiled)
    {
        foreach (
            var prefix in new[]
            {
                "interface IProcessExclusiveGateway {}",
                "using IProcessExclusiveGateway = Other; interface Other {}",
            }
        )
        {
            var code =
                prefix
                + " class Gateway : IProcessExclusiveGateway { public void FilterAsync(List<SequenceFlow> f, Instance i) {} }";
            Assert.Equal(code, (await Run(code, compiled)).Text(Path));
        }
        const string upgraded =
            "using Altinn.App.Core.Features; class G : IProcessExclusiveGateway { public void FilterAsync(int f, int i, Altinn.App.Core.Models.Process.ProcessGatewayInformation p) {} }";
        Assert.Empty((await Run(upgraded, compiled)).Findings);
    }
}
