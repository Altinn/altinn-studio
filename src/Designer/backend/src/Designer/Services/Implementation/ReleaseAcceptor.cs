using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Accepts a release from the archive of its commit in Gitea, read as it arrives, of which it reads only the files the
/// app's description needs.
/// </summary>
/// <remarks>
/// It decides only from an archive of the commit: the commit's SHA in the header git archive writes, one folder of the
/// repository's name, and each file it reads once.
/// </remarks>
public sealed class ReleaseAcceptor : IReleaseAcceptor
{
    // The files accepting reads are small and few. An app with more is not one the build can read either.
    private const long MaxFileSize = 4 << 20;
    private const int MaxFiles = 200;

    // The archive is a repository's whole content, which a service owner controls. The largest deployed apps have
    // about 1,700 files and 21 MiB, so these leave room for any app, and keep a hostile archive from exhausting Designer.
    private const int MaxEntries = 50_000;

    private readonly IGiteaClient _giteaClient;
    private readonly AppContract _contract;
    private readonly TimeSpan _archiveTimeout;
    private readonly long _maxBytes;

    /// <summary>Accepts releases, giving Gitea two minutes to send an archive of at most 1 GiB.</summary>
    public ReleaseAcceptor(IGiteaClient giteaClient, AppContract contract)
        : this(giteaClient, contract, TimeSpan.FromMinutes(2), 1L << 30) { }

    internal ReleaseAcceptor(IGiteaClient giteaClient, AppContract contract, TimeSpan archiveTimeout, long maxBytes)
    {
        _giteaClient = giteaClient;
        _contract = contract;
        _archiveTimeout = archiveTimeout;
        _maxBytes = maxBytes;
    }

    /// <inheritdoc />
    public async Task<AcceptedCommit> Accept(
        string org,
        string app,
        string targetCommitish,
        CancellationToken cancellationToken
    )
    {
        // The build gets the same SHA, so a branch that moves cannot give it another commit.
        string? commit = await _giteaClient.GetLatestCommitOnBranch(org, app, targetCommitish, cancellationToken);
        if (commit is null || !CommitSha.TryParse(commit, out _))
        {
            throw new ReleaseArchiveException($"Gitea names no commit for '{targetCommitish}' in {org}/{app}.");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_archiveTimeout);
        try
        {
            AppDescription description = await Read(org, app, commit, deadline.Token);
            return new AcceptedCommit(commit, Decide(description, org));
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ReleaseArchiveException($"Gitea sent no whole archive of {commit} within {_archiveTimeout}.", e);
        }
        catch (Exception e)
            when (e is EndOfStreamException or InvalidDataException or FormatException or NotSupportedException)
        {
            throw new ReleaseArchiveException($"Gitea's archive of {commit} cannot be read.", e);
        }
    }

    private async Task<AppDescription> Read(string org, string app, string commit, CancellationToken cancellationToken)
    {
        var reader = new AppDescriptionReader();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? archivedCommit = null;
        bool hasRepository = false;
        Stream archive = await _giteaClient.GetArchiveAsync(org, app, commit, cancellationToken);
        await using (archive)
        {
            await using var gzip = new GZipStream(archive, CompressionMode.Decompress);
            var counted = new CountingStream(gzip, _maxBytes);
            await using var tar = new TarReader(counted);
            int entries = 0;
            int read = 0;
            while (await NextEntry(tar, cancellationToken) is { } entry)
            {
                if (++entries > MaxEntries)
                {
                    throw Refused([ReleaseProblem.TooManyFilesInRepository(MaxEntries)]);
                }

                // What an entry says it has is checked before it is read, and what is read, headers too, as it is read.
                if (counted.BytesRead + entry.Length > _maxBytes)
                {
                    throw Refused([ReleaseProblem.RepositoryTooLarge(_maxBytes >> 20)]);
                }

                if (entry is PaxGlobalExtendedAttributesTarEntry header)
                {
                    archivedCommit = header.GlobalExtendedAttributes.GetValueOrDefault("comment");
                    continue;
                }

                if (InRepository(entry.Name, app) is not { } relativePath)
                {
                    throw new ReleaseArchiveException($"The archive of {commit} has {entry.Name} outside {app}/.");
                }

                hasRepository = true;
                if (!AppPath.TryParse(relativePath, out AppPath? path) || !reader.Needs(path))
                {
                    continue;
                }

                // Skipping a file that accepting needs would decide from the rest, as if the app did not have it.
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                {
                    throw new ReleaseRefusedException(CodeFor(path), [ReleaseProblem.NotAFile(path.Value)]);
                }

                if (!seen.Add(path.Value))
                {
                    throw new ReleaseArchiveException($"The archive of {commit} has {path.Value} twice.");
                }

                if (entry.Length > MaxFileSize)
                {
                    throw new ReleaseRefusedException(
                        CodeFor(path),
                        [ReleaseProblem.FileTooLarge(path.Value, MaxFileSize >> 20)]
                    );
                }

                if (++read > MaxFiles)
                {
                    throw Refused([ReleaseProblem.TooManyFiles(MaxFiles)]);
                }

                reader.Read(path, await Content(entry, cancellationToken));
            }
        }

        // An empty archive has no header either, and git archive puts the repository's folder after the header.
        if (!hasRepository)
        {
            throw new ReleaseArchiveException($"The archive of {commit} has no {app}/.");
        }

        if (!string.Equals(archivedCommit, commit, StringComparison.OrdinalIgnoreCase))
        {
            throw new ReleaseArchiveException(
                $"The archive Gitea sent for {commit} is of {archivedCommit ?? "no commit"}."
            );
        }

        return reader.Build();
    }

    // An owner without the form of a service owner's code has no host on which its apps answer under /<org>/.
    private AcceptedRelease Decide(AppDescription description, string org) =>
        description.AcceptRelease(
            _contract,
            ServiceOwnerCode.TryParse(org, out ServiceOwnerCode code) ? code : null
        ) switch
        {
            ReleaseDecision.Accepted accepted => accepted.Release,
            ReleaseDecision.RefusedExportAttributes refused => throw Refused([
                .. refused.Uses.Select(use => ReleaseProblem.ExportAttribute(use.File.Value, use.Name)),
            ]),
            ReleaseDecision.RefusedSpec refused => throw new ReleaseRefusedException(
                ReleaseErrorCodes.AppSpecInvalid,
                [.. refused.Problems.Select(ReleaseProblem.Of)]
            ),
            ReleaseDecision.RefusedRoutePaths refused => throw new ReleaseRefusedException(
                ReleaseErrorCodes.AppSpecInvalid,
                [.. refused.Paths.Select(path => ReleaseProblem.RoutePathOfApps(path, refused.AppsPath))]
            ),
            ReleaseDecision.RefusedRuntimeVersion refused => throw Refused([ReleaseProblem.Of(refused.Refusal)]),
            ReleaseDecision.RefusedDockerfile refused => throw new ReleaseRefusedException(
                ReleaseErrorCodes.DockerfileMissing,
                [ReleaseProblem.Of(refused.Refusal)]
            ),
            _ => throw new InvalidOperationException("A release is accepted or refused."),
        };

    private static ReleaseRefusedException Refused(IReadOnlyList<ReleaseProblem> problems) =>
        new(ReleaseErrorCodes.RuntimeVersionUnclear, problems);

    // A file that cannot be read leaves unclear what the file decides: the app spec, or the runtime version.
    private static string CodeFor(AppPath path) =>
        string.Equals(path.Value, AppSpec.FilePath, StringComparison.Ordinal)
            ? ReleaseErrorCodes.AppSpecInvalid
            : ReleaseErrorCodes.RuntimeVersionUnclear;

    // Gitea's archive has the repository in a folder of the repository's name, whose case Gitea keeps as the
    // repository was created. The path inside it, empty for the folder itself, or null for a name outside it.
    private static string? InRepository(string name, string app)
    {
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        return slash == app.Length && name.StartsWith(app, StringComparison.OrdinalIgnoreCase)
            ? name.Substring(slash + 1)
            : null;
    }

    // From .NET 11 the tar reader refuses a PAX or GNU header of more than 1 MiB before it reads one, and says so with
    // an InvalidOperationException, which is an archive that cannot be read as any other.
    private static async ValueTask<TarEntry?> NextEntry(TarReader tar, CancellationToken cancellationToken)
    {
        try
        {
            return await tar.GetNextEntryAsync(copyData: false, cancellationToken);
        }
        catch (InvalidOperationException e)
        {
            throw new InvalidDataException(e.Message, e);
        }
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

    // The decompressed archive, which counts what is read and stops past the most it reads, so that one large header
    // is not read whole.
    private sealed class CountingStream(Stream inner, long maxBytes) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => BytesRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        ) => Count(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        ) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            BytesRead += read;
            return BytesRead > maxBytes ? throw Refused([ReleaseProblem.RepositoryTooLarge(maxBytes >> 20)]) : read;
        }
    }
}
