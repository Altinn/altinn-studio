using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Accepts a release from the files at its commit in Gitea, of which it fetches only those the app's description needs.
/// </summary>
public sealed class ReleaseAcceptor(IGiteaClient giteaClient, AppContract contract) : IReleaseAcceptor
{
    // The files accepting reads are small and few. An app with more is not one the build can read either.
    private const long MaxFileSize = 4 << 20;
    private const int MaxFiles = 200;

    /// <inheritdoc />
    public async Task<AcceptedRelease> Accept(
        string org,
        string app,
        string commit,
        CancellationToken cancellationToken
    )
    {
        var reader = new AppDescriptionReader();
        int read = 0;
        foreach (GiteaTreeEntry entry in await giteaClient.GetTreeAsync(org, app, commit, cancellationToken))
        {
            if (
                entry.Type != "blob"
                || !GiteaAppSource.TryPath(entry.Path, out AppFilePath? path)
                || !reader.Needs(path)
            )
            {
                continue;
            }

            // Skipping a file that accepting needs would decide from the rest, as if the app did not have it.
            if (entry.Size > MaxFileSize)
            {
                throw new ReleaseRefusedException(
                    string.Equals(path.Value, AppSpec.FilePath, StringComparison.Ordinal)
                        ? ReleaseErrorCodes.AppSpecInvalid
                        : ReleaseErrorCodes.RuntimeVersionUnclear,
                    $"{path.Value} is larger than {MaxFileSize >> 20} MiB.",
                    []
                );
            }

            if (++read > MaxFiles)
            {
                throw new ReleaseRefusedException(
                    ReleaseErrorCodes.RuntimeVersionUnclear,
                    $"The app has more than {MaxFiles} project and settings files.",
                    []
                );
            }

            reader.Read(path, await ReadFile(org, app, path.Value, commit, cancellationToken));
        }

        return reader.Build().AcceptRelease(contract) switch
        {
            ReleaseDecision.Accepted accepted => accepted.Release,
            ReleaseDecision.RefusedSpec refused => throw new ReleaseRefusedException(
                ReleaseErrorCodes.AppSpecInvalid,
                $"{AppSpec.FilePath} is not valid.",
                [.. refused.Problems.Select(p => p.ToString())]
            ),
            ReleaseDecision.RefusedRuntimeVersion refused => throw new ReleaseRefusedException(
                ReleaseErrorCodes.RuntimeVersionUnclear,
                refused.Message,
                []
            ),
            _ => throw new InvalidOperationException("A release is accepted or refused."),
        };
    }

    private async Task<byte[]> ReadFile(
        string org,
        string app,
        string path,
        string commit,
        CancellationToken cancellationToken
    )
    {
        // GetFileAsync puts the path into the URL as it is, where a # or a ? in a file name would end the path.
        string escaped = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        FileSystemObject? file = await giteaClient.GetFileAsync(org, app, escaped, commit, cancellationToken);
        return file?.Content is { } content
            ? Convert.FromBase64String(content)
            : throw new InvalidOperationException($"Gitea did not give {path} of {org}/{app} at {commit}.");
    }

    private sealed class GiteaAppSource : AppSource
    {
        public static bool TryPath(string? relativePath, [NotNullWhen(true)] out AppFilePath? path) =>
            TryCreatePath(relativePath, out path);
    }
}
