using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Services.Implementation;

internal sealed class RepositoryCleanupCandidateSource
{
    private readonly string _repositoryRoot;
    private readonly RepositoryFileTimestampScanner _timestampScanner;
    private readonly ILogger<RepositoryCleanupCandidateSource> _logger;

    public RepositoryCleanupCandidateSource(
        ServiceRepositorySettings repositorySettings,
        RepositoryFileTimestampScanner timestampScanner,
        ILogger<RepositoryCleanupCandidateSource> logger
    )
    {
        _repositoryRoot = repositorySettings.RepositoryLocation;
        _timestampScanner = timestampScanner;
        _logger = logger;
    }

    public IEnumerable<RepositoryCleanupCandidate> FindInactiveRepositories(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken
    )
    {
        int invalidCount = 0;
        string? firstInvalidPath = null;
        try
        {
            foreach (string developerPath in GetDirectories(_repositoryRoot))
            {
                foreach (string organizationPath in GetDirectories(developerPath))
                {
                    foreach (string repositoryPath in GetDirectories(organizationPath))
                    {
                        // FindLeftovers finds these. Their names are not valid repository names.
                        if (RepositoryCleanupLeftoverName.HasLeftoverSuffix(Path.GetFileName(repositoryPath)))
                        {
                            continue;
                        }

                        if (
                            !AltinnRepoEditingContext.TryFromOrgRepoDeveloper(
                                Path.GetFileName(organizationPath),
                                Path.GetFileName(repositoryPath),
                                Path.GetFileName(developerPath),
                                out AltinnRepoEditingContext? editingContext
                            )
                        )
                        {
                            invalidCount++;
                            firstInvalidPath ??= repositoryPath;
                            continue;
                        }

                        if (IsGitRepository(repositoryPath) && IsInactive(repositoryPath, cutoff, cancellationToken))
                        {
                            yield return new RepositoryCleanupCandidate(
                                editingContext,
                                developerPath,
                                organizationPath,
                                repositoryPath
                            );
                        }
                    }
                }
            }
        }
        finally
        {
            // Once per scan, also when the caller stops early: every scan meets the same folders again, so a
            // warning for each would repeat every night.
            if (invalidCount > 0)
            {
                _logger.LogWarning(
                    "Skipped {InvalidCount} local repository folders with an invalid developer, organization or repository name, the first {RepositoryPath}.",
                    invalidCount,
                    firstInvalidPath
                );
            }
        }
    }

    /// <summary>
    /// Finds leftover repository folders renamed before the cutoff of their kind: a clone renamed for deletion is
    /// deleted once its background deletion has had time to end, and a backup of a replaced clone once it is as old
    /// as an inactive repository.
    /// </summary>
    public IEnumerable<RepositoryCleanupLeftover> FindLeftovers(
        DateTimeOffset scheduledForDeleteCutoff,
        DateTimeOffset replacedByNewCloneCutoff
    )
    {
        foreach (string developerPath in GetDirectories(_repositoryRoot))
        {
            foreach (string organizationPath in GetDirectories(developerPath))
            {
                foreach (string repositoryPath in GetDirectories(organizationPath))
                {
                    if (
                        !RepositoryCleanupLeftoverName.TryParse(
                            Path.GetFileName(repositoryPath),
                            out RepositoryCleanupLeftoverKind kind,
                            out DateTimeOffset renamedAt
                        )
                    )
                    {
                        continue;
                    }

                    DateTimeOffset cutoff =
                        kind == RepositoryCleanupLeftoverKind.ScheduledForDelete
                            ? scheduledForDeleteCutoff
                            : replacedByNewCloneCutoff;
                    if (renamedAt < cutoff)
                    {
                        yield return new RepositoryCleanupLeftover(
                            kind,
                            renamedAt,
                            developerPath,
                            organizationPath,
                            repositoryPath
                        );
                    }
                }
            }
        }
    }

    private bool IsInactive(string repositoryPath, DateTimeOffset cutoff, CancellationToken cancellationToken) =>
        _timestampScanner.TryGetLatestModification(
            repositoryPath,
            cancellationToken,
            out DateTimeOffset latestModification
        )
        && latestModification < cutoff;

    private string[] GetDirectories(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetDirectories(path) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Failed to enumerate local repository directory {DirectoryPath}.", path);
            return [];
        }
    }

    private static bool IsGitRepository(string repositoryPath)
    {
        string gitPath = Path.Combine(repositoryPath, ".git");
        return Directory.Exists(gitPath) || File.Exists(gitPath);
    }
}
