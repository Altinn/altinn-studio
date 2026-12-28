using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.Telemetry;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Services.Implementation;

internal sealed class RepositoryCleanupService : IRepositoryCleanupService
{
    private readonly RepositoryCleanupSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly RepositoryCleanupCandidateSource _candidateSource;
    private readonly RepositoryCleanupCandidateProcessor _candidateProcessor;
    private readonly ILogger<RepositoryCleanupService> _logger;

    public RepositoryCleanupService(
        SchedulingSettings schedulingSettings,
        TimeProvider timeProvider,
        RepositoryCleanupCandidateSource candidateSource,
        RepositoryCleanupCandidateProcessor candidateProcessor,
        ILogger<RepositoryCleanupService> logger
    )
    {
        _settings = schedulingSettings.RepositoryCleanup;
        _timeProvider = timeProvider;
        _candidateSource = candidateSource;
        _candidateProcessor = candidateProcessor;
        _logger = logger;
    }

    public async Task<RepositoryCleanupResult> DeleteInactiveRepositoriesAsync(
        CancellationToken cancellationToken = default
    )
    {
        using Activity? activity = ServiceTelemetry.Source.StartActivity(
            $"{nameof(RepositoryCleanupService)}.DeleteInactiveRepositories"
        );
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset cutoff = now - _settings.RetentionPeriod;
        int candidates = 0;
        int deleted = 0;
        int failed = 0;
        int skipped = 0;

        // The counts go on the job's span as each pass ends, also when the job's timeout ends it, so a run that
        // times out still shows what it did.
        try
        {
            foreach (
                RepositoryCleanupCandidate candidate in _candidateSource
                    .FindInactiveRepositories(cutoff, cancellationToken)
                    .Take(_settings.MaxRepositoriesPerRun)
            )
            {
                cancellationToken.ThrowIfCancellationRequested();
                candidates++;

                RepositoryCleanupCandidateOutcome outcome = await _candidateProcessor.ProcessAsync(
                    candidate,
                    cutoff,
                    cancellationToken
                );
                switch (outcome)
                {
                    case RepositoryCleanupCandidateOutcome.Deleted:
                        deleted++;
                        break;
                    case RepositoryCleanupCandidateOutcome.Failed:
                        failed++;
                        break;
                    case RepositoryCleanupCandidateOutcome.Skipped:
                        skipped++;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null);
                }
            }
        }
        finally
        {
            Activity? jobSpan = RootSpan.OfJob();
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.Candidates, candidates);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.Deleted, deleted);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.Failed, failed);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.Skipped, skipped);
        }

        (int leftoversDeleted, int leftoversFailed) = DeleteLeftovers(
            now - _settings.LeftoverGracePeriod,
            cutoff,
            cancellationToken
        );

        return new RepositoryCleanupResult(candidates, deleted, failed, skipped, leftoversDeleted, leftoversFailed);
    }

    private (int Deleted, int Failed) DeleteLeftovers(
        DateTimeOffset scheduledForDeleteCutoff,
        DateTimeOffset replacedByNewCloneCutoff,
        CancellationToken cancellationToken
    )
    {
        int deleted = 0;
        int failed = 0;
        int remaining = 0;
        bool counted = false;
        RepositoryCleanupLeftover? firstFailed = null;
        Exception? firstException = null;
        try
        {
            // Only deletions count toward the limit, so that folders that can't be deleted don't hold the others
            // back night after night. The job's timeout bounds a run in which every deletion fails. Past the limit,
            // the rest are only counted, which opens no repository, to show how many are left.
            foreach (
                RepositoryCleanupLeftover leftover in _candidateSource.FindLeftovers(
                    scheduledForDeleteCutoff,
                    replacedByNewCloneCutoff,
                    cancellationToken
                )
            )
            {
                if (deleted >= _settings.MaxLeftoversPerRun)
                {
                    remaining++;
                }
                else if (_candidateProcessor.TryDeleteLeftover(leftover, out Exception? exception))
                {
                    deleted++;
                }
                else
                {
                    failed++;
                    remaining++;
                    firstFailed ??= leftover;
                    firstException ??= exception;
                }
            }

            counted = true;
        }
        finally
        {
            Activity? jobSpan = RootSpan.OfJob();
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.LeftoversDeleted, deleted);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.LeftoversFailed, failed);
            if (counted)
            {
                jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.LeftoversRemaining, remaining);
            }
            if (firstFailed is not null)
            {
                _logger.LogWarning(
                    firstException,
                    "Failed to delete {FailedCount} leftover local repository folders, the first {RepositoryPath}.",
                    failed,
                    firstFailed.RepositoryPath
                );
            }
        }

        return (deleted, failed);
    }
}
