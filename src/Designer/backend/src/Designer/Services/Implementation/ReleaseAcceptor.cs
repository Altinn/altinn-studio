using System;
using System.Buffers.Binary;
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
/// <remarks>
/// It decides only from a whole archive of the commit: one folder of the repository's name, the commit's SHA in the
/// header git archive writes, each file it reads once, and the checksum and length in the gzip trailer.
/// </remarks>
public sealed class ReleaseAcceptor : IReleaseAcceptor
{
    // The files accepting reads are small and few. An app with more is not one the build can read either.
    private const long MaxFileSize = 4 << 20;
    private const int MaxFiles = 200;

    // The archive is a repository's whole content, which a service owner controls. The largest deployed apps have
    // about 1,700 files and 21 MiB, so these leave room for any app, and keep a hostile archive from exhausting Designer.
    private const int MaxEntries = 50_000;

    private const string GitAttributesFile = ".gitattributes";

    // git archive leaves out a file marked export-ignore and rewrites one marked export-subst, where the build's clone
    // checks out the commit as it is. A .gitattributes that marks itself export-ignore is not in the archive, so this
    // check misses it.
    private static readonly string[] _exportAttributes = ["export-ignore", "export-subst"];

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
            return new AcceptedCommit(commit, Decide(description));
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
        var attributeFiles = new List<(string Path, string Content)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? archivedCommit = null;
        bool hasRepository = false;
        Stream archive = await _giteaClient.GetArchiveAsync(org, app, commit, cancellationToken);
        await using (archive)
        {
            var trailer = new TrailerStream(archive);
            await using var gzip = new GZipStream(trailer, CompressionMode.Decompress);
            var checkedData = new CheckedStream(gzip, _maxBytes);
            await using var tar = new TarReader(checkedData);
            int entries = 0;
            int read = 0;
            while (await tar.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
            {
                if (++entries > MaxEntries)
                {
                    throw Refused([ReleaseProblem.TooManyFilesInRepository(MaxEntries)]);
                }

                // The data an entry says it has is checked before it is read, and what is read, with the headers and
                // the padding, as it is read.
                if (checkedData.Length + entry.Length > _maxBytes)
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

                if (
                    entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                    || !GiteaAppSource.TryPath(relativePath, out AppFilePath? path)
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

                if (!seen.Add(path.Value))
                {
                    throw new ReleaseArchiveException($"The archive of {commit} has {path.Value} twice.");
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

                if (++read > MaxFiles)
                {
                    throw Refused([ReleaseProblem.TooManyFiles(MaxFiles)]);
                }

                byte[] content = await Content(entry, cancellationToken);
                if (attributes)
                {
                    attributeFiles.Add((path.Value, Encoding.UTF8.GetString(content)));
                }

                if (needed)
                {
                    reader.Read(path, content);
                }
            }

            // git archive pads the archive with zeros after its end, and the gzip trailer follows the data.
            if (!await OnlyZeros(checkedData, cancellationToken))
            {
                throw new ReleaseArchiveException($"The archive of {commit} has data after its end.");
            }

            await trailer.CopyToAsync(Stream.Null, cancellationToken);
            if (!trailer.Matches(checkedData.Crc32, checkedData.Length))
            {
                throw new ReleaseArchiveException($"The archive of {commit} is not whole.");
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

        List<ReleaseProblem> problems =
        [
            .. GitAttributes
                .Sets(attributeFiles, _exportAttributes)
                .Select(found => ReleaseProblem.ExportAttribute(found.File, found.Attribute)),
        ];
        if (problems.Count > 0)
        {
            throw Refused(problems);
        }

        return reader.Build();
    }

    private AcceptedRelease Decide(AppDescription description) =>
        description.AcceptRelease(_contract) switch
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

    private static ReleaseRefusedException Refused(IReadOnlyList<ReleaseProblem> problems) =>
        new(ReleaseErrorCodes.RuntimeVersionUnclear, problems);

    // Gitea's archive has the repository in a folder of the repository's name, whose case Gitea keeps as the
    // repository was created. The path inside it, empty for the folder itself, or null for a name outside it.
    private static string? InRepository(string name, string app)
    {
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        return slash == app.Length && name.StartsWith(app, StringComparison.OrdinalIgnoreCase)
            ? name.Substring(slash + 1)
            : null;
    }

    private static async Task<bool> OnlyZeros(Stream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[8192];
        bool zeros = true;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            zeros &= Array.TrueForAll(buffer[..read], b => b == 0);
        }

        return zeros;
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

    // The decompressed data, with its CRC-32 and length, which it stops past the most it reads.
    private sealed class CheckedStream(Stream inner, long maxBytes) : ReadOnlyForwardStream
    {
        private uint _crc = 0xFFFFFFFF;

        public uint Crc32 => ~_crc;

        public override long Length => Position;

        public override int Read(Span<byte> buffer) => Count(buffer, inner.Read(buffer));

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            int read = await inner.ReadAsync(buffer, cancellationToken);
            return Count(buffer.Span, read);
        }

        private int Count(ReadOnlySpan<byte> buffer, int read)
        {
            Advance(read);
            if (Position > maxBytes)
            {
                throw Refused([ReleaseProblem.RepositoryTooLarge(maxBytes >> 20)]);
            }

            _crc = Crc32Of(_crc, buffer.Slice(0, read));
            return read;
        }
    }

    // The compressed data, of which it keeps the last eight bytes: the gzip trailer, with the CRC-32 and the length of
    // the data.
    private sealed class TrailerStream(Stream inner) : ReadOnlyForwardStream
    {
        private readonly byte[] _last = new byte[8];
        private int _kept;

        public override long Length => Position;

        public bool Matches(uint crc32, long length) =>
            _kept == _last.Length
            && BinaryPrimitives.ReadUInt32LittleEndian(_last) == crc32
            && BinaryPrimitives.ReadUInt32LittleEndian(_last.AsSpan(4)) == unchecked((uint)length);

        public override int Read(Span<byte> buffer) => Keep(buffer, inner.Read(buffer));

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            int read = await inner.ReadAsync(buffer, cancellationToken);
            return Keep(buffer.Span, read);
        }

        private int Keep(ReadOnlySpan<byte> buffer, int read)
        {
            Advance(read);
            ReadOnlySpan<byte> data = buffer.Slice(0, read);
            if (data.Length >= _last.Length)
            {
                data.Slice(data.Length - _last.Length).CopyTo(_last);
                _kept = _last.Length;
            }
            else if (data.Length > 0)
            {
                int keep = Math.Min(_kept, _last.Length - data.Length);
                _last.AsSpan(_kept - keep, keep).CopyTo(_last);
                data.CopyTo(_last.AsSpan(keep));
                _kept = keep + data.Length;
            }

            return read;
        }
    }

    // A stream read once from the start.
    private abstract class ReadOnlyForwardStream : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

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

        protected void Advance(int read) => _position += read;
    }

    private static readonly uint[] _crcTable = CrcTable();

    // CRC-32 as gzip has it.
    private static uint Crc32Of(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] CrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
