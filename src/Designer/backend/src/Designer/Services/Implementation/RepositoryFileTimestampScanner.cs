using System;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Services.Implementation;

internal sealed class RepositoryFileTimestampScanner
{
    private readonly ILogger<RepositoryFileTimestampScanner> _logger;

    public RepositoryFileTimestampScanner(ILogger<RepositoryFileTimestampScanner> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Finds whether any file in the repository was modified at or after <paramref name="since"/>. Most repositories
    /// it checks are in use, so it stops at the first such file rather than read the time of every file in them.
    /// </summary>
    public bool TryFindModificationSince(
        string repositoryPath,
        DateTimeOffset since,
        CancellationToken cancellationToken,
        out bool modified
    )
    {
        modified = false;
        try
        {
            var enumerationOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            foreach (string filePath in Directory.EnumerateFiles(repositoryPath, "*", enumerationOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.GetLastWriteTimeUtc(filePath) >= since)
                {
                    modified = true;
                    return true;
                }
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                exception,
                "Failed to inspect files in local repository {RepositoryPath}.",
                repositoryPath
            );
            return false;
        }
    }
}
