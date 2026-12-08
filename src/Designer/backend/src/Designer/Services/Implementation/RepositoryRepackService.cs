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
using Medallion.Threading;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Repacks the local clones that have many loose objects or packs. libgit2 never packs a clone, so each commit made
/// through Designer leaves loose objects, and on the network share every loose object a git operation reads is a
/// round trip.
/// </summary>
/// <remarks>
/// <para>
/// Git stores each commit, tree and file version as an object. A loose object is a file of its own under
/// <c>.git/objects/xx/</c>. A pack holds many objects in one file, <c>.git/objects/pack/pack-*.pack</c>, compressed
/// and stored as deltas against similar objects, with a <c>.idx</c> index to find each one and a <c>.rev</c> reverse
/// index. Reading from a pack is a few large reads of a few files, where loose objects take an open, a read and a
/// close each.
/// </para>
/// <para>
/// It runs <c>git repack</c> rather than <c>git gc</c>, which also rewrites refs and reflogs: git killed while it
/// holds a ref's lock leaves the lock file behind, and no commit to that branch works until it's removed. A repack
/// only writes new packs and deletes the loose objects and packs they replace.
/// </para>
/// </remarks>
internal sealed class RepositoryRepackService : IRepositoryRepackService
{
    /// <summary>
    /// Git spreads loose objects over 256 folders by the first byte of their hash. Like <c>git gc --auto</c>, the
    /// estimate counts one of them.
    /// </summary>
    private const int LooseObjectFolders = 256;
    private const string SampledLooseObjectFolder = "17";

    /// <summary>
    /// The files a pack is written to before it's renamed: <c>.tmp-*</c> by git repack, <c>tmp_*</c> by git's other
    /// pack writers, and <c>pack_git2_*</c> by libgit2's fetch. Git or Designer stopped while writing leaves them behind,
    /// and only git prune, which Designer never runs, deletes them.
    /// </summary>
    private static readonly string[] s_temporaryPackFilePrefixes = [".tmp-", "tmp_", "pack_git2_"];

    /// <summary>
    /// Older than any repack or fetch could still be writing.
    /// </summary>
    private static readonly TimeSpan s_staleTemporaryPackFileAge = TimeSpan.FromDays(1);

    private readonly RepositoryCleanupSettings _settings;
    private readonly RepositoryCleanupCandidateSource _candidateSource;
    private readonly ILockService _lockService;
    private readonly GitCommandLine _git;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RepositoryRepackService> _logger;

    public RepositoryRepackService(
        SchedulingSettings schedulingSettings,
        RepositoryCleanupCandidateSource candidateSource,
        ILockService lockService,
        GitCommandLine git,
        TimeProvider timeProvider,
        ILogger<RepositoryRepackService> logger
    )
    {
        _settings = schedulingSettings.RepositoryCleanup;
        _candidateSource = candidateSource;
        _lockService = lockService;
        _git = git;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<RepositoryRepackResult> RepackAsync(CancellationToken cancellationToken = default)
    {
        using Activity? activity = ServiceTelemetry.Source.StartActivity($"{nameof(RepositoryRepackService)}.Repack");
        int repositories = 0;
        int repacked = 0;
        int failed = 0;
        int skipped = 0;
        int remaining = 0;

        try
        {
            // Only completed repacks count toward the limit, so that clones where the repack fails don't hold the others
            // back night after night. The job's timeout bounds a run. Past the limit, clones to repack are only counted.
            foreach (RepositoryCleanupCandidate repository in _candidateSource.FindRepositories(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                repositories++;
                if (!TryReadObjectStore(repository.RepositoryPath, out long looseObjects, out int packs))
                {
                    continue;
                }

                if (looseObjects <= _settings.RepackLooseObjectThreshold && packs <= _settings.RepackPackThreshold)
                {
                    continue;
                }

                if (repacked >= _settings.MaxRepacksPerRun)
                {
                    remaining++;
                    continue;
                }

                switch (await RepackRepositoryAsync(repository, looseObjects, packs, cancellationToken))
                {
                    case RepackOutcome.Repacked:
                        repacked++;
                        break;
                    case RepackOutcome.Failed:
                        failed++;
                        break;
                    case RepackOutcome.Skipped:
                        skipped++;
                        break;
                    default:
                        throw new InvalidOperationException("Unknown repack outcome.");
                }
            }
        }
        finally
        {
            Activity? jobSpan = RootSpan.OfJob();
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RepackRepositories, repositories);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.Repacked, repacked);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RepackFailed, failed);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RepackSkipped, skipped);
            jobSpan?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RepackRemaining, remaining);
        }

        return new RepositoryRepackResult(repositories, repacked, failed, skipped, remaining);
    }

    private async Task<RepackOutcome> RepackRepositoryAsync(
        RepositoryCleanupCandidate repository,
        long looseObjects,
        int packs,
        CancellationToken cancellationToken
    )
    {
        using Activity? activity = ServiceTelemetry.Source.StartActivity(
            $"{nameof(RepositoryRepackService)}.RepackRepository"
        );
        activity.SetRepository(repository.EditingContext.Org, repository.EditingContext.Repo);
        activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RepackLooseObjects, looseObjects);
        activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RepackPacks, packs);

        IDistributedSynchronizationHandle repositoryLock;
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
            return RepackOutcome.Skipped;
        }

        CancellationToken lockLost = repositoryLock.HandleLostToken;
        try
        {
            // If the lock's database connection drops, another pod can take the lock, so git stops too.
            using var lockHeld = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lockLost);
            int deleted = DeleteStaleTemporaryPackFiles(repository.RepositoryPath);
            if (deleted > 0)
            {
                activity?.SetTag(ServiceTelemetry.Attributes.RepositoryCleanup.RepackTemporaryFilesDeleted, deleted);
            }
            try
            {
                await _git.RunAsync(
                    repository.RepositoryPath,
                    // git repack writes the objects into a new pack with git pack-objects, under a temporary name it
                    // renames once the pack is complete, so anything reading the clone meanwhile sees either the old
                    // objects or the whole new pack.
                    // -a: pack every object reachable from the refs, reflogs and index, those in older packs too, so
                    //     that the clone ends with one pack.
                    // -d: then delete the packs the new one replaces, and the loose objects it holds
                    //     (git prune-packed).
                    // --keep-unreachable: pack the objects nothing refers to as well, rather than drop those in older
                    //     packs. A repack moves objects and never deletes one.
                    // -n: skip git update-server-info, which writes .git/info/refs and .git/objects/info/packs for
                    //     clients that download a repository from a plain web server. Nothing reads the clones that
                    //     way, and without them a repack only writes in .git/objects/pack, which the deletion of
                    //     inactive clones doesn't count as activity.
                    // -q: no progress output.
                    // core.bigFileThreshold: store files over 10 MB compressed but without searching for deltas. The
                    //     search holds up to ten objects in memory at once: a clone with six 50 MB files took 673 MB,
                    //     and 54 MB with this setting. Deltas between large binaries rarely save anything.
                    [
                        "-c",
                        "core.bigFileThreshold=10m",
                        "repack",
                        "-a",
                        "-d",
                        "-n",
                        "-q",
                        "--keep-unreachable",
                    ],
                    _settings.RepackTimeout,
                    lockHeld.Token
                );
                return RepackOutcome.Repacked;
            }
            catch (OperationCanceledException exception)
                when (lockLost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                activity?.AddException(exception);
                _logger.LogWarning(
                    "Stopped repacking local repository {Developer}/{Org}/{Repository}, because its lock was lost.",
                    repository.EditingContext.Developer,
                    repository.EditingContext.Org,
                    repository.EditingContext.Repo
                );
                return RepackOutcome.Failed;
            }
            catch (Exception exception) when (exception is GitCommandException or TimeoutException)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                activity?.AddException(exception);
                _logger.LogWarning(
                    exception,
                    "Failed to repack local repository {Developer}/{Org}/{Repository}.",
                    repository.EditingContext.Developer,
                    repository.EditingContext.Org,
                    repository.EditingContext.Repo
                );
                return RepackOutcome.Failed;
            }
        }
        finally
        {
            await ReleaseAsync(repositoryLock, lockLost);
        }
    }

    /// <summary>
    /// Releasing a lost lock fails, as the connection that held it is gone, and the lock with it.
    /// </summary>
    private static async Task ReleaseAsync(IDistributedSynchronizationHandle repositoryLock, CancellationToken lockLost)
    {
        try
        {
            await repositoryLock.DisposeAsync();
        }
        catch (Exception) when (lockLost.IsCancellationRequested) { }
    }

    /// <summary>
    /// Estimates the loose objects as <c>git gc --auto</c> does, and counts the packs as git finds them: by their index,
    /// with the pack next to it, and without the packs a <c>.keep</c> file keeps.
    /// </summary>
    private int DeleteStaleTemporaryPackFiles(string repositoryPath)
    {
        string packPath = Path.Combine(repositoryPath, ".git", "objects", "pack");
        DateTime staleBefore = _timeProvider.GetUtcNow().UtcDateTime - s_staleTemporaryPackFileAge;
        int deleted = 0;
        try
        {
            if (!Directory.Exists(packPath))
            {
                return 0;
            }

            foreach (string path in Directory.EnumerateFiles(packPath))
            {
                string name = Path.GetFileName(path);
                if (
                    s_temporaryPackFilePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))
                    && File.GetLastWriteTimeUtc(path) < staleBefore
                )
                {
                    File.Delete(path);
                    deleted++;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The repack goes on: leftovers only take space.
            _logger.LogWarning(
                exception,
                "Failed to delete temporary pack files in local repository {RepositoryPath}.",
                repositoryPath
            );
        }

        return deleted;
    }

    private bool TryReadObjectStore(string repositoryPath, out long looseObjects, out int packs)
    {
        string objectsPath = Path.Combine(repositoryPath, ".git", "objects");
        try
        {
            string samplePath = Path.Combine(objectsPath, SampledLooseObjectFolder);
            long sampled = Directory.Exists(samplePath)
                ? Directory.EnumerateFiles(samplePath).LongCount(path => IsLooseObjectName(Path.GetFileName(path)))
                : 0;
            looseObjects = sampled * LooseObjectFolders;

            string packPath = Path.Combine(objectsPath, "pack");
            packs = Directory.Exists(packPath)
                ? Directory
                    .EnumerateFiles(packPath, "pack-*.idx")
                    .Count(index =>
                        File.Exists(Path.ChangeExtension(index, ".pack"))
                        && !File.Exists(Path.ChangeExtension(index, ".keep"))
                    )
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

    private enum RepackOutcome
    {
        Repacked,
        Failed,
        Skipped,
    }
}
