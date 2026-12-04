using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.AppContract;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Services.Implementation.AppContract;

/// <summary>
/// Reads the files the app model needs from Gitea, at the release's commit, so the build and the deploy never infer the
/// runtime version again.
/// </summary>
public sealed class AppRuntimeVersionReader(IGiteaClient giteaClient) : IAppRuntimeVersionReader
{
    // The files the app model reads are small and few. An app with more is not one the build can read either.
    private const long MaxFileSize = 4 << 20;
    private const int MaxFiles = 200;

    /// <inheritdoc />
    public async Task<AppRuntimeVersion> ReadAsync(
        string org,
        string app,
        string commit,
        CancellationToken cancellationToken
    )
    {
        List<GiteaTreeEntry> tree = await giteaClient.GetTreeAsync(org, app, commit, cancellationToken);
        var reader = new AppDescriptionReader();
        DeploymentFile? deploymentFile = null;
        int read = 0;
        foreach (GiteaTreeEntry entry in tree)
        {
            if (entry.Type != "blob" || !GiteaAppSource.TryPath(entry.Path, out AppFilePath? path))
            {
                continue;
            }

            bool isDeploymentFile = path.Value == DeploymentFile.Path;
            if (!isDeploymentFile && !reader.Accepts(path) || entry.Size > MaxFileSize)
            {
                continue;
            }

            if (++read > MaxFiles)
            {
                throw new AppRuntimeVersionException(
                    $"The app has more than {MaxFiles} project and settings files.",
                    []
                );
            }

            byte[] content = await ReadFile(org, app, path.Value, commit, cancellationToken);
            if (isDeploymentFile)
            {
                deploymentFile = ReadDeploymentFile(content);
            }
            else
            {
                reader.Read(path, content);
            }
        }

        AppDescription description = reader.Build();
        RuntimeVersionDecision decision = RuntimeVersionDecision.Decide(
            description,
            deploymentFile is not null,
            deploymentFile?.DeclaredRuntimeVersion,
            AppContractFile.Embedded.RuntimeVersions
        );
        return decision switch
        {
            RuntimeVersionDecision.Stopped stopped => throw new AppRuntimeVersionException(stopped.Reason, []),
            RuntimeVersionDecision.Decided decided => new AppRuntimeVersion(
                decided.Version,
                AltinnAppVersion(description)
            ),
            _ => new AppRuntimeVersion(null, AltinnAppVersion(description)),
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
        FileSystemObject? file = await giteaClient.GetFileAsync(org, app, path, commit, cancellationToken);
        return file?.Content is { } content
            ? Convert.FromBase64String(content)
            : throw new InvalidOperationException($"Gitea did not give {path} of {org}/{app} at {commit}.");
    }

    private static DeploymentFile ReadDeploymentFile(byte[] content) =>
        DeploymentFile.Read(System.Text.Encoding.UTF8.GetString(content)) switch
        {
            DeploymentFileResult.Valid valid => valid.File,
            DeploymentFileResult.Invalid invalid => throw new AppRuntimeVersionException(
                $"{DeploymentFile.Path} is not valid.",
                invalid.Errors
            ),
            _ => throw new InvalidOperationException(),
        };

    // A floating version says nothing about what the image holds.
    private static string? AltinnAppVersion(AppDescription description) =>
        description switch
        {
            AppDescription.FormApp.V8OrEarlier { AltinnApp.SemanticVersion: { } version } => version.Value,
            AppDescription.FormApp.V9OrLater { AltinnApp.SemanticVersion: { } version } => version.Value,
            AppDescription.FormApp.Inconsistent { AltinnApp.SemanticVersion: { } version } => version.Value,
            _ => null,
        };

    private sealed class GiteaAppSource : AppSource
    {
        public static bool TryPath(string? relativePath, [NotNullWhen(true)] out AppFilePath? path) =>
            TryCreatePath(relativePath, out path);
    }
}
