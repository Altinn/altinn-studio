using System.Linq;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using Quartz;

namespace Altinn.Studio.Designer.Scheduling;

/// <summary>
/// Tells the service owner that an app's first install still hasn't succeeded, <see
/// cref="InstallRetryNoticeJobConstants.NoticeAfter"/> after its first failed attempt. Flux keeps trying, so the deploy
/// stays open, and the notice comes from this job rather than from a later attempt, which may never be reported.
/// </summary>
public sealed class InstallRetryNoticeJob(
    IDeploymentRepository deploymentRepository,
    IDeploymentService deploymentService
) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        JobDataMap jobData = context.MergedJobDataMap;
        string org = jobData.GetRequiredString(InstallRetryNoticeJobConstants.Arguments.Org);
        string app = jobData.GetRequiredString(InstallRetryNoticeJobConstants.Arguments.App);
        string buildId = jobData.GetRequiredString(InstallRetryNoticeJobConstants.Arguments.BuildId);
        string environment = jobData.GetRequiredString(InstallRetryNoticeJobConstants.Arguments.Environment);

        var span = RootSpan.OfJob();
        span.SetRepository(org, app);
        span.SetTargetEnvironment(environment);
        span.SetAppDeployBuild(buildId);

        DeploymentEntity deployment = await deploymentRepository.Get(org, buildId);
        // An attempt succeeded, or Flux stopped trying and Designer already told the service owner.
        if (deployment.HasFinalEvent)
        {
            span?.SetTag(ServiceTelemetry.Attributes.AppDeploy.RetryNoticeSkipped, "ended");
            return;
        }

        // A newer deploy or an undeploy replaced it, which the service owner started.
        DeploymentEntity latest = await deploymentRepository.GetLastDeployed(org, app, deployment.EnvName);
        if (latest.Build.Id != buildId)
        {
            span?.SetTag(ServiceTelemetry.Attributes.AppDeploy.RetryNoticeSkipped, "replaced");
            return;
        }

        await deploymentService.SendToSlackAsync(
            org,
            AltinnEnvironment.FromName(environment),
            app,
            DeployEventType.InstallRetrying,
            buildId,
            deployment.Events.FirstOrDefault()?.Created,
            context.CancellationToken
        );
    }
}
