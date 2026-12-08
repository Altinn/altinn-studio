using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Middleware.UserRequestSynchronization.Abstractions;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.Telemetry;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Runs git gc in the local clones that need it. libgit2 never packs a clone, so each commit made through Designer
/// leaves loose objects, and on the network share every loose object a git operation reads is a round trip.
/// </summary>
internal sealed class RepositoryGcService : IRepositoryGcService
{
    private const int LooseObjectSampleFactor = 256;

    private readonly RepositoryCleanupSettings _settings;
    private readonly RepositoryCleanupCandidateSource _candidateSource;
    private readonly ILockService _lockService;
    private readonly GitCommandLine _git;
    private readonly ILogger<RepositoryGcService> _logger;

    public RepositoryGcService(
        SchedulingSettings schedulingSettings,
        RepositoryCleanupCandidateSource candidateSource,
        ILockService lockService,
        GitCommandLine git,
        ILogger<RepositoryGcService> logger
    )
    {
        _settings = schedulingSettings.RepositoryCleanup;
        _candidateSource = candidateSource;
        _lockService = lockService;
        _git = git;
        _logger = logger;
    }

    public async Task<RepositoryGcResult> RunGcAsync(CancellationToken cancellationToken = default)
    {
        using Activity? activity = ServiceTelemetry.Source.StartActivity($"{nameof(RepositoryGcService)}.RunGc");
        int repositories = 0;
        int collected = 0;
        int failed = 0;
        int skipped = 0;
        int remaining = 0;

        try
        {
            // Only completed gc runs count toward the limit, so that clones where gc fails don't hold the others back
            // night after night. The job's timeout bounds a run. Past the limit, clones that need gc are only counted.
            foreach (RepositoryCleanupCandidate repository in _candidateSource.FindRepositories(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                repositories++;
                if (!TryReadObjectStore(repository.RepositoryPath, out int looseObjects, out int packs))
                {
                    continue;
                }

                if (!NeedsGc(looseObjects, packs))
                {
                    continue;
                }

                if (collected >= _settings.MaxGcPerRun)
                {
                    remaining++;
                    continue;
                }

                switch (await GcAsync(repository, looseObjects, packs, cancellationToken))
                {
                    case GcOutcome.Collected:
                        collected++;
                        break;
                    case GcOutcome.Failed:
                        failed++;
                        break;
                    case GcOutcome.Skipped:
                        skipped++;
                        break;
                    default:
                        throw new InvalidOperationException("Unknown git gc outcome.");
                }
            }
        }
        finally
        {
            Activity? jobSpan = RootSpan.OfJob();
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.GcRepositories, repositories);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.GcCollected, collected);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.GcFailed, failed);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.GcSkipped, skipped);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.GcRemaining, remaining);
        }

        return new RepositoryGcResult(repositories, collected, failed, skipped, remaining);
    }

    /// <summary>
    /// The same check as <c>git gc --auto</c>: git estimates the loose objects from one of the 256 object folders, and
    /// rounds <c>gc.auto</c> up to a multiple of 256. Git checks again under the lock, and does nothing below it.
    /// </summary>
    private bool NeedsGc(int looseObjects, int packs)
    {
        int looseObjectLimit =
            (_settings.GcAutoThreshold + LooseObjectSampleFactor - 1)
            / LooseObjectSampleFactor
            * LooseObjectSampleFactor;
        return looseObjects > looseObjectLimit || packs > _settings.GcAutoPackLimit;
    }

    private async Task<GcOutcome> GcAsync(
        RepositoryCleanupCandidate repository,
        int looseObjects,
        int packs,
        CancellationToken cancellationToken
    )
    {
        using Activity? activity = ServiceTelemetry.Source.StartActivity($"{nameof(RepositoryGcService)}.Gc");
        activity.SetRepository(repository.EditingContext.Org, repository.EditingContext.Repo);
        activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.GcLooseObjects, looseObjects);
        activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.GcPacks, packs);

        IAsyncDisposable repositoryLock;
        try
        {
            repositoryLock = await _lockService.AcquireRepoUserWideLockAsync(
                repository.EditingContext,
                _settings.LockTimeout,
                cancellationToken
            );
        }
        catch (TimeoutException)
        {
            return GcOutcome.Skipped;
        }

        await using (repositoryLock)
        {
            try
            {
                await _git.RunAsync(
                    repository.RepositoryPath,
                    [
                        "-c",
                        $"gc.auto={_settings.GcAutoThreshold}",
                        "-c",
                        $"gc.autoPackLimit={_settings.GcAutoPackLimit}",
                        // Otherwise gc --auto goes on in the background after git exits, and after the lock is released.
                        "-c",
                        "gc.autoDetach=false",
                        "gc",
                        "--auto",
                        "--quiet",
                    ],
                    _settings.GcTimeout,
                    cancellationToken
                );
                return GcOutcome.Collected;
            }
            catch (Exception exception) when (exception is GitCommandException or TimeoutException)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                activity?.AddException(exception);
                _logger.LogWarning(
                    exception,
                    "Failed to run git gc in local repository {Developer}/{Org}/{Repository}.",
                    repository.EditingContext.Developer,
                    repository.EditingContext.Org,
                    repository.EditingContext.Repo
                );
                return GcOutcome.Failed;
            }
        }
    }

    private bool TryReadObjectStore(string repositoryPath, out int looseObjects, out int packs)
    {
        string objectsPath = Path.Combine(repositoryPath, ".git", "objects");
        try
        {
            string samplePath = Path.Combine(objectsPath, "17");
            int sampled = Directory.Exists(samplePath)
                ? Directory.EnumerateFiles(samplePath).Count(path => IsLooseObjectName(Path.GetFileName(path)))
                : 0;
            looseObjects = sampled * LooseObjectSampleFactor;

            string packPath = Path.Combine(objectsPath, "pack");
            packs = Directory.Exists(packPath)
                ? Directory
                    .EnumerateFiles(packPath, "*.pack")
                    .Count(path => !File.Exists(Path.ChangeExtension(path, ".keep")))
                : 0;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                exception,
                "Failed to read the objects of local repository {RepositoryPath}.",
                repositoryPath
            );
            looseObjects = 0;
            packs = 0;
            return false;
        }
    }

    private static bool IsLooseObjectName(string fileName) =>
        fileName.Length is 38 or 62 && fileName.All(char.IsAsciiHexDigitLower);

    private enum GcOutcome
    {
        Collected,
        Failed,
        Skipped,
    }
}
