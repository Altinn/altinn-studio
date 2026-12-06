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
/// Reads the files the app model needs from Gitea at the release's commit, and decides the runtime version with it.
/// </summary>
public sealed class ReleaseAppReader(IGiteaClient giteaClient) : IReleaseAppReader
{
    // The files the app model reads are small and few. An app with more is not one the build can read either.
    private const long MaxFileSize = 4 << 20;
    private const int MaxFiles = 200;

    /// <inheritdoc />
    public async Task<ReleaseApp> ReadAsync(string org, string app, string commit, CancellationToken cancellationToken)
    {
        var description = new AppDescriptionReader();
        var spec = new AppSpecReader();
        IAppSourceReader[] readers = [description, spec];
        int read = 0;
        foreach (GiteaTreeEntry entry in await giteaClient.GetTreeAsync(org, app, commit, cancellationToken))
        {
            if (entry.Type != "blob" || !GiteaAppSource.TryPath(entry.Path, out AppFilePath? path))
            {
                continue;
            }

            IAppSourceReader[] accepting = [.. readers.Where(r => r.Accepts(path))];
            if (accepting.Length == 0)
            {
                continue;
            }

            // Skipping a file the app model needs would decide from the rest, as if the app did not have it.
            if (entry.Size > MaxFileSize)
            {
                throw new ReleaseAppException(
                    spec.Accepts(path) ? ReleaseErrorCodes.AppSpecInvalid : ReleaseErrorCodes.RuntimeVersionUnclear,
                    $"{path.Value} is larger than {MaxFileSize >> 20} MiB.",
                    []
                );
            }

            if (++read > MaxFiles)
            {
                throw new ReleaseAppException(
                    ReleaseErrorCodes.RuntimeVersionUnclear,
                    $"The app has more than {MaxFiles} project and settings files.",
                    []
                );
            }

            byte[] content = await ReadFile(org, app, path.Value, commit, cancellationToken);
            foreach (IAppSourceReader reader in accepting)
            {
                reader.Read(path, content);
            }
        }

        AppSpec? appSpec = spec.Build() switch
        {
            AppSpecReading.Read readSpec => readSpec.Spec,
            AppSpecReading.Invalid invalid => throw new ReleaseAppException(
                ReleaseErrorCodes.AppSpecInvalid,
                $"{AppSpec.FilePath} is not valid.",
                [.. invalid.Problems.Select(p => p.ToString())]
            ),
            _ => null,
        };
        AppDescription appDescription = description.Build();
        return RuntimeVersionDecision.Decide(appDescription, appSpec, AppContract.Embedded) switch
        {
            RuntimeVersionDecision.Stopped stopped => throw new ReleaseAppException(
                ReleaseErrorCodes.RuntimeVersionUnclear,
                stopped.Message,
                []
            ),
            RuntimeVersionDecision.Decided decided => new ReleaseApp(
                decided.Version,
                AltinnAppVersion(appDescription),
                AppSpecJson.Write(appSpec ?? AppSpec.Default)
            ),
            _ => new ReleaseApp(null, AltinnAppVersion(appDescription), null),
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
