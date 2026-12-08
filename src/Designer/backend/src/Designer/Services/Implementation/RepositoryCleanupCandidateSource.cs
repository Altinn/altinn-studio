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
    private readonly string _templateCachePath;
    private readonly RepositoryFileTimestampScanner _timestampScanner;
    private readonly ILogger<RepositoryCleanupCandidateSource> _logger;

    public RepositoryCleanupCandidateSource(
        ServiceRepositorySettings repositorySettings,
        CustomTemplateSettings templateSettings,
        RepositoryFileTimestampScanner timestampScanner,
        ILogger<RepositoryCleanupCandidateSource> logger
    )
    {
        _repositoryRoot = repositorySettings.RepositoryLocation;
        _templateCachePath = NormalizePath(Path.Combine(_repositoryRoot, templateSettings.Cache.LocalCacheFolder));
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
            foreach (RepositoryFolder folder in EnumerateRepositoryFolders(cancellationToken))
            {
                // FindLeftovers finds these. Their names are not valid repository names.
                if (folder.IsLeftover(out _, out _))
                {
                    continue;
                }

                if (
                    !AltinnRepoEditingContext.TryFromOrgRepoDeveloper(
                        folder.Organization,
                        folder.Repository,
                        folder.Developer,
                        out AltinnRepoEditingContext? editingContext
                    )
                )
                {
                    invalidCount++;
                    firstInvalidPath ??= folder.RepositoryPath;
                    continue;
                }

                if (
                    IsGitRepository(folder.RepositoryPath)
                    && IsInactive(folder.RepositoryPath, cutoff, cancellationToken)
                )
                {
                    yield return new RepositoryCleanupCandidate(
                        editingContext,
                        folder.DeveloperPath,
                        folder.OrganizationPath,
                        folder.RepositoryPath
                    );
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
    /// Finds every local clone, active or not. <see cref="FindInactiveRepositories"/> warns about folders with invalid
    /// names, so this skips them silently. It skips a clone whose folder or <c>.git</c> is a link, which could lead to
    /// another user's clone while the lock is taken for this one.
    /// </summary>
    public IEnumerable<RepositoryCleanupCandidate> FindRepositories(CancellationToken cancellationToken)
    {
        foreach (RepositoryFolder folder in EnumerateRepositoryFolders(cancellationToken))
        {
            if (
                !folder.IsLeftover(out _, out _)
                && AltinnRepoEditingContext.TryFromOrgRepoDeveloper(
                    folder.Organization,
                    folder.Repository,
                    folder.Developer,
                    out AltinnRepoEditingContext? editingContext
                )
                && IsGitRepository(folder.RepositoryPath)
                && !IsLinkOrUnreadable(folder.RepositoryPath)
                && !IsLinkOrUnreadable(Path.Combine(folder.RepositoryPath, ".git"))
            )
            {
                yield return new RepositoryCleanupCandidate(
                    editingContext,
                    folder.DeveloperPath,
                    folder.OrganizationPath,
                    folder.RepositoryPath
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
        DateTimeOffset replacedByNewCloneCutoff,
        CancellationToken cancellationToken
    )
    {
        foreach (RepositoryFolder folder in EnumerateRepositoryFolders(cancellationToken))
        {
            if (!folder.IsLeftover(out RepositoryCleanupLeftoverKind kind, out DateTimeOffset renamedAt))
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
                    folder.DeveloperPath,
                    folder.OrganizationPath,
                    folder.RepositoryPath
                );
            }
        }
    }

    /// <summary>
    /// Walks <c>root/developer/organization/repository</c>. It skips the template cache, which keeps
    /// <c>owner/templateId</c> folders at the same depth, and other folders in the root whose names start with a dot,
    /// as no developer name does. It also skips developer and organization folders that are links, or whose kind it
    /// can't read, so that a path under the root never leads outside it.
    /// </summary>
    private IEnumerable<RepositoryFolder> EnumerateRepositoryFolders(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string developerPath in GetDirectories(_repositoryRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (
                Path.GetFileName(developerPath).StartsWith('.')
                || IsTemplateCache(developerPath)
                || IsLinkOrUnreadable(developerPath)
            )
            {
                continue;
            }

            foreach (string organizationPath in GetDirectories(developerPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsTemplateCache(organizationPath) || IsLinkOrUnreadable(organizationPath))
                {
                    continue;
                }

                foreach (string repositoryPath in GetDirectories(organizationPath))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return new RepositoryFolder(developerPath, organizationPath, repositoryPath);
                }
            }
        }
    }

    private bool IsTemplateCache(string path) =>
        string.Equals(NormalizePath(path), _templateCachePath, StringComparison.Ordinal);

    private static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private bool IsLinkOrUnreadable(string path)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            return directory.LinkTarget is not null || directory.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                exception,
                "Failed to check whether local repository directory {DirectoryPath} is a link.",
                path
            );
            return true;
        }
    }

    private sealed record RepositoryFolder(string DeveloperPath, string OrganizationPath, string RepositoryPath)
    {
        public string Developer => Path.GetFileName(DeveloperPath);
        public string Organization => Path.GetFileName(OrganizationPath);
        public string Repository => Path.GetFileName(RepositoryPath);

        public bool IsLeftover(out RepositoryCleanupLeftoverKind kind, out DateTimeOffset renamedAt) =>
            RepositoryCleanupLeftoverName.TryParseInFolders(
                Developer,
                Organization,
                Repository,
                out kind,
                out renamedAt
            );
    }

    private bool IsInactive(string repositoryPath, DateTimeOffset cutoff, CancellationToken cancellationToken) =>
        _timestampScanner.TryFindModificationSince(repositoryPath, cutoff, cancellationToken, out bool modified)
        && !modified;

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
