using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Scheduling;
using Altinn.Studio.Designer.Services.Interfaces;
using Moq;
using Quartz;
using Xunit;

namespace Designer.Tests.Scheduling;

public class InstallRetryNoticeJobTests
{
    private const string Org = "ttd";
    private const string App = "apps-test";
    private const string BuildId = "123";
    private static readonly DateTimeOffset s_firstAttempt = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    private readonly Mock<IDeploymentRepository> _deploymentRepository = new();
    private readonly Mock<IDeploymentService> _deploymentService = new();

    [Fact]
    public async Task Execute_WhenTheInstallStillRetries_TellsTheServiceOwner()
    {
        DeploymentEntity deployment = Deployment(BuildId, DeployEventType.InstallRetrying);
        Setup(deployment, latest: deployment);

        await Execute();

        _deploymentService.Verify(
            s =>
                s.SendToSlackAsync(
                    Org,
                    It.Is<AltinnEnvironment>(e => e.Name == "at22"),
                    App,
                    DeployEventType.InstallRetrying,
                    BuildId,
                    s_firstAttempt,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(DeployEventType.InstallSucceeded)]
    [InlineData(DeployEventType.InstallFailed)]
    public async Task Execute_WhenTheDeployHasEnded_SendsNothing(DeployEventType finalEvent)
    {
        DeploymentEntity deployment = Deployment(BuildId, DeployEventType.InstallRetrying, finalEvent);
        Setup(deployment, latest: deployment);

        await Execute();

        _deploymentService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Execute_WhenANewerDeployReplacedIt_SendsNothing()
    {
        DeploymentEntity deployment = Deployment(BuildId, DeployEventType.InstallRetrying);
        Setup(deployment, latest: Deployment("124", DeployEventType.PipelineScheduled));

        await Execute();

        _deploymentService.VerifyNoOtherCalls();
    }

    private void Setup(DeploymentEntity deployment, DeploymentEntity latest)
    {
        _deploymentRepository.Setup(r => r.Get(Org, BuildId)).ReturnsAsync(deployment);
        _deploymentRepository.Setup(r => r.GetLastDeployed(Org, App, "at22")).ReturnsAsync(latest);
    }

    private Task Execute()
    {
        var job = new InstallRetryNoticeJob(_deploymentRepository.Object, _deploymentService.Object);
        var context = new Mock<IJobExecutionContext>();
        context.Setup(c => c.CancellationToken).Returns(CancellationToken.None);
        context
            .Setup(c => c.MergedJobDataMap)
            .Returns(
                new JobDataMap
                {
                    [InstallRetryNoticeJobConstants.Arguments.Org] = Org,
                    [InstallRetryNoticeJobConstants.Arguments.App] = App,
                    [InstallRetryNoticeJobConstants.Arguments.BuildId] = BuildId,
                    [InstallRetryNoticeJobConstants.Arguments.Environment] = "at22",
                }
            );
        return job.Execute(context.Object);
    }

    private static DeploymentEntity Deployment(string buildId, params DeployEventType[] eventTypes) =>
        new()
        {
            Org = Org,
            App = App,
            EnvName = "at22",
            Build = new BuildEntity { Id = buildId },
            Events =
            [
                .. Array.ConvertAll(
                    eventTypes,
                    t => new DeployEvent
                    {
                        EventType = t,
                        Created = s_firstAttempt,
                        Timestamp = s_firstAttempt,
                    }
                ),
            ],
        };
}
