using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Telemetry;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using Quartz;

namespace Altinn.Studio.Designer.Scheduling;

[DisallowConcurrentExecution]
public class RepositoryCleanupJob : IJob
{
    private readonly IRepositoryCleanupService _repositoryCleanupService;
    private readonly IRepositoryRepackService _repositoryRepackService;
    private readonly SchedulingSettings _schedulingSettings;

    public RepositoryCleanupJob(
        IRepositoryCleanupService repositoryCleanupService,
        IRepositoryRepackService repositoryRepackService,
        SchedulingSettings schedulingSettings
    )
    {
        _repositoryCleanupService = repositoryCleanupService;
        _repositoryRepackService = repositoryRepackService;
        _schedulingSettings = schedulingSettings;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var activity = RootSpan.OfJob();
        activity?.SetAlwaysSample();

        RepositoryCleanupSettings settings = _schedulingSettings.RepositoryCleanup;
        activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RetentionDays, settings.RetentionDays);
        activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.BatchMaximum, settings.MaxRepositoriesPerRun);
        activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.TimeoutMinutes, settings.JobTimeoutMinutes);

        using var timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
            context.CancellationToken
        );
        timeoutCancellationTokenSource.CancelAfter(settings.JobTimeout);

        try
        {
            // The services put their counts on the job's span.
            await _repositoryCleanupService.DeleteInactiveRepositoriesAsync(timeoutCancellationTokenSource.Token);
            await _repositoryRepackService.RepackAsync(timeoutCancellationTokenSource.Token);
        }
        catch (OperationCanceledException exception)
            when (timeoutCancellationTokenSource.IsCancellationRequested
                && !context.CancellationToken.IsCancellationRequested
            )
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Job timed out.");
            activity?.AddException(exception);
            throw new TimeoutException(
                $"{nameof(RepositoryCleanupJob)} timed out after {settings.JobTimeout}.",
                exception
            );
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.AddException(exception);
            throw;
        }
    }
}
