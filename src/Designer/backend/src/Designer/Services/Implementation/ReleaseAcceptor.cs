using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Accepts a release from the archive of its commit in Gitea, read as it arrives, of which it reads only the files the
/// app's description needs and each <c>.gitattributes</c>.
/// </summary>
public sealed class ReleaseAcceptor(IGiteaClient giteaClient, AppContract contract) : IReleaseAcceptor
{
    // The files accepting reads are small and few. An app with more is not one the build can read either.
    private const long MaxFileSize = 4 << 20;
    private const int MaxFiles = 200;

    // The archive is a repository's whole content, which a service owner controls. The largest deployed apps have
    // about 1,700 files and 21 MiB, so these leave room for any app, and keep a hostile archive from exhausting Designer.
    private const int MaxEntries = 50_000;
    private const long MaxBytes = 1L << 30;

    private const string GitAttributesFile = ".gitattributes";

    // git archive leaves out a file marked export-ignore and rewrites one marked export-subst, where the build's clone
    // checks out the commit as it is. A .gitattributes that marks itself export-ignore is not in the archive, so this
    // check misses it.
    private static readonly string[] _exportAttributes = ["export-ignore", "export-subst"];

    /// <inheritdoc />
    public async Task<AcceptedRelease> Accept(
        string org,
        string app,
        string commit,
        CancellationToken cancellationToken
    )
    {
        var reader = new AppDescriptionReader();
        var problems = new List<ReleaseProblem>();
        Stream archive = await giteaClient.GetArchiveAsync(org, app, commit, cancellationToken);
        await using (archive)
        {
            await using var gzip = new GZipStream(archive, CompressionMode.Decompress);
            await using var tar = new TarReader(gzip);
            int entries = 0;
            int read = 0;
            long bytes = 0;
            while (await tar.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
            {
                if (++entries > MaxEntries)
                {
                    throw Refused([ReleaseProblem.TooManyFilesInRepository(MaxEntries)]);
                }

                bytes += entry.Length;
                if (bytes > MaxBytes)
                {
                    throw Refused([ReleaseProblem.RepositoryTooLarge(MaxBytes >> 20)]);
                }

                if (
                    entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                    || !GiteaAppSource.TryPath(WithoutTopFolder(entry.Name), out AppFilePath? path)
                )
                {
                    continue;
                }

                bool attributes = string.Equals(path.FileName, GitAttributesFile, StringComparison.Ordinal);
                bool needed = reader.Needs(path);
                if (!attributes && !needed)
                {
                    continue;
                }

                // Skipping a file that accepting needs would decide from the rest, as if the app did not have it.
                if (entry.Length > MaxFileSize)
                {
                    throw new ReleaseRefusedException(
                        string.Equals(path.Value, AppSpec.FilePath, StringComparison.Ordinal)
                            ? ReleaseErrorCodes.AppSpecInvalid
                            : ReleaseErrorCodes.RuntimeVersionUnclear,
                        [ReleaseProblem.FileTooLarge(path.Value, MaxFileSize >> 20)]
                    );
                }

                if (needed && ++read > MaxFiles)
                {
                    throw Refused([ReleaseProblem.TooManyFiles(MaxFiles)]);
                }

                byte[] content = await Content(entry, cancellationToken);
                if (attributes)
                {
                    string text = Encoding.UTF8.GetString(content);
                    problems.AddRange(
                        GitAttributes
                            .Sets(text, _exportAttributes)
                            .Select(attribute => ReleaseProblem.ExportAttribute(path.Value, attribute))
                    );
                }

                if (needed)
                {
                    reader.Read(path, content);
                }
            }
        }

        if (problems.Count > 0)
        {
            throw Refused(problems);
        }

        return reader.Build().AcceptRelease(contract) switch
        {
            ReleaseDecision.Accepted accepted => accepted.Release,
            ReleaseDecision.RefusedSpec refused => throw new ReleaseRefusedException(
                ReleaseErrorCodes.AppSpecInvalid,
                [.. refused.Problems.Select(ReleaseProblem.Of)]
            ),
            ReleaseDecision.RefusedRuntimeVersion refused => throw new ReleaseRefusedException(
                ReleaseErrorCodes.RuntimeVersionUnclear,
                [ReleaseProblem.Of(refused.Refusal)]
            ),
            _ => throw new InvalidOperationException("A release is accepted or refused."),
        };
    }

    private static ReleaseRefusedException Refused(IReadOnlyList<ReleaseProblem> problems) =>
        new(ReleaseErrorCodes.RuntimeVersionUnclear, problems);

    // Gitea's archive has the repository in a folder of its own name.
    private static string? WithoutTopFolder(string name)
    {
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 || slash == name.Length - 1 ? null : name.Substring(slash + 1);
    }

    private static async Task<byte[]> Content(TarEntry entry, CancellationToken cancellationToken)
    {
        byte[] content = new byte[entry.Length];
        if (entry.DataStream is { } data)
        {
            await data.ReadExactlyAsync(content, cancellationToken);
        }

        return content;
    }

    private sealed class GiteaAppSource : AppSource
    {
        public static bool TryPath(string? relativePath, [NotNullWhen(true)] out AppFilePath? path) =>
            TryCreatePath(relativePath, out path);
    }
}
