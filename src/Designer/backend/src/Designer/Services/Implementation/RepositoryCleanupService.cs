using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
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
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset cutoff = now - _settings.RetentionPeriod;
        int candidates = 0;
        int deleted = 0;
        int failed = 0;
        int skipped = 0;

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
        RepositoryCleanupLeftover? firstFailed = null;
        Exception? firstException = null;
        try
        {
            // Only deletions count toward the limit, so that folders that can't be deleted don't hold the others
            // back night after night. As many failures end the run too.
            foreach (
                RepositoryCleanupLeftover leftover in _candidateSource.FindLeftovers(
                    scheduledForDeleteCutoff,
                    replacedByNewCloneCutoff,
                    cancellationToken
                )
            )
            {
                if (_candidateProcessor.TryDeleteLeftover(leftover, out Exception? exception))
                {
                    deleted++;
                }
                else
                {
                    failed++;
                    firstFailed ??= leftover;
                    firstException ??= exception;
                }

                if (deleted >= _settings.MaxLeftoversPerRun || failed >= _settings.MaxLeftoversPerRun)
                {
                    break;
                }
            }
        }
        finally
        {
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
