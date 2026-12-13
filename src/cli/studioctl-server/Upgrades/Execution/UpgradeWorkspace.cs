using System.Security.Cryptography;
using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// A candidate tree for the existing file-based migrations. Only the application step can write
/// back to the checkout. A snapshot describes working files, including uncommitted edits.
/// </summary>
internal sealed class UpgradeWorkspace : AppSource, IDisposable
{
    private readonly DirectoryInfo _scratch;
    private readonly string _sourceRoot;

    private UpgradeWorkspace(DirectoryInfo scratch, string sourceRoot, UpgradeSnapshot source)
    {
        _scratch = scratch;
        _sourceRoot = sourceRoot;
        Paths = new CheckoutPaths(scratch.FullName, sourceRoot);
        Source = source;
        Journal = new ChangeJournal(scratch.FullName, source.Files);
    }

    public ChangeJournal Journal { get; }
    public UpgradeSnapshot Source { get; }
    public string Root => _scratch.FullName;

    internal CheckoutPaths Paths { get; }

    public static UpgradeWorkspace Create(string root, CancellationToken cancellationToken)
    {
        var scratch = Directory.CreateTempSubdirectory("studioctl-upgrade-");
        try
        {
            var relative = Path.GetRelativePath(root, scratch.FullName);
            if (
                !Path.IsPathRooted(relative)
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            )
                throw new IOException("Choose a temporary directory outside the app before upgrading.");
            var source = Capture(root, scratch.FullName, cancellationToken);
            return new UpgradeWorkspace(scratch, root, source);
        }
        catch
        {
            scratch.Delete(recursive: true);
            throw;
        }
    }

    public UpgradeCandidate InspectCandidate(CancellationToken cancellationToken, UpgradeMigrations? migrations = null)
    {
        var proposed = Capture(Root, null, cancellationToken);
        if (
            Source.Description.AppProject is ProjectDescription.WellFormed
            && proposed.Description.AppProject is not ProjectDescription.WellFormed
        )
            throw new InvalidDataException("The upgrade removed the app project or made it unreadable.");

        // Every rule must account for its writes. Only the legacy adapter predates the journal.
        var changes = migrations is LegacyImport ? LegacyChanges(proposed) : Journal.Verify(proposed.Files);
        return new UpgradeCandidate(proposed.Description, proposed.Digest, changes)
        {
            TargetVersion = migrations?.ReadTargetVersion(proposed.Description),
            RetiredDirectories = Journal.RetiredDirectories(),
        };
    }

    private List<UpgradeChange> LegacyChanges(UpgradeSnapshot proposed)
    {
        var changes = new List<UpgradeChange>();
        foreach (var path in Source.Files.Keys.Union(proposed.Files.Keys).Order(StringComparer.Ordinal))
        {
            var before = Source.Files.GetValueOrDefault(path);
            var after = proposed.Files.GetValueOrDefault(path);
            if (before != after)
                changes.Add(new UpgradeChange(path, before, after));
        }
        return changes;
    }

    internal static Dictionary<string, string> HashFiles(string root, CancellationToken cancellationToken) =>
        Enumerate(root, null, cancellationToken)
            .ToDictionary(
                file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'),
                file => Hash(file) ?? throw new IOException($"App file disappeared: {file}"),
                StringComparer.Ordinal
            );

    // A blocked plan never reaches InspectCandidate. Recheck the journal before reading anything
    // else from a workspace where an external tool or a failed rule may have left partial changes.
    internal static void VerifyRecovery(ChangeJournal journal, string failedRule, CancellationToken cancellationToken)
    {
        var changes = journal.Verify(HashFiles(journal.Root, cancellationToken));
        if (changes.Any(change => change.Owners.Contains(failedRule, StringComparer.Ordinal)))
            throw new InvalidDataException($"Migration '{failedRule}' left partial changes in the working copy.");
    }

    // Compare the original manifest directly, without materializing another copy or app model.
    public void EnsureSourceUnchanged(CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var file in Enumerate(_sourceRoot, null, cancellationToken))
        {
            var path = Path.GetRelativePath(_sourceRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!Source.Files.TryGetValue(path, out var expected) || Hash(file) != expected)
                throw new IOException($"The source changed since planning: {path}. Create a new upgrade plan.");
            count++;
        }
        if (count != Source.Files.Count)
            throw new IOException("A source file was removed since planning. Create a new upgrade plan.");
    }

    /// <summary>
    /// Check the entire write set before touching the first file. Install replacements before
    /// retiring inputs. The per-file receipt also describes partial application after an I/O error.
    /// </summary>
    public void Apply(UpgradeCandidate candidate, CancellationToken cancellationToken, Action<string>? applied = null)
    {
        foreach (var change in candidate.Changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureExpected(change);
            if (!change.MatchesProposedContent(Root))
                throw new IOException($"Proposed file changed during verification: {change.Path}");
        }

        foreach (var change in candidate.Changes.OrderBy(change => change.AfterHash is null))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = EnsureExpected(change);
            if (change.AfterHash is null)
                File.Delete(path);
            else
                Install(change, path);
            applied?.Invoke(change.Path);
        }

        // Never walk the checkout recursively to prune folders. Only retire the exact empty
        // directories removed by the plan. A newly created child belongs to the developer.
        foreach (var relative in candidate.RetiredDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = SafePath.Resolve(_sourceRoot, relative);
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
    }

    private void Install(UpgradeChange change, string path) =>
        FileInstallation.Install(
            path,
            change.BeforeHash is not null,
            temporary =>
            {
                File.Copy(Path.Combine(Root, change.Path), temporary);
                if (Hash(temporary) != change.AfterHash)
                    throw new IOException($"The proposed content changed for {change.Path}.");
            },
            () => EnsureExpected(change)
        );

    private string EnsureExpected(UpgradeChange change)
    {
        var path = SafePath.Resolve(_sourceRoot, change.Path);
        FileInstallation.EnsureWritable(path);
        if (Hash(path) != change.BeforeHash || Directory.Exists(path))
            throw new IOException($"The file changed during the upgrade: {change.Path}. Review it before retrying.");
        return path;
    }

    private static UpgradeSnapshot Capture(string root, string? destination, CancellationToken cancellationToken)
    {
        var reader = new AppDescriptionReader();
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Enumerate(root, destination, cancellationToken))
        {
            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!TryCreatePath(relative, out var path))
                throw new IOException($"Unsupported app path: {relative}");
            var readFrom = file;
            if (destination is not null)
            {
                readFrom = Path.Combine(destination, relative);
                File.Copy(file, readFrom);
            }

            if (reader.Needs(path))
            {
                var bytes = File.ReadAllBytes(readFrom);
                reader.Read(path, bytes);
                files.Add(relative, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            }
            else
                files.Add(relative, Hash(readFrom) ?? throw new IOException($"App file disappeared: {relative}"));
        }

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, hash) in files)
        {
            digest.AppendData(Encoding.UTF8.GetBytes(path));
            digest.AppendData([0]);
            digest.AppendData(Convert.FromHexString(hash));
        }
        return new UpgradeSnapshot(
            reader.Build(),
            Convert.ToHexStringLower(digest.GetHashAndReset()),
            files.AsReadOnly()
        );
    }

    private static IEnumerable<string> Enumerate(string directory, string? copyTo, CancellationToken cancellationToken)
    {
        bool? hasProject = null;
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (
                item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)
                || item is DirectoryInfo && item.Name == ".vs"
                // Any task ID, including "bin" or "obj", can be a directory under App/ui.
                || item is DirectoryInfo
                    && item.Name is "bin" or "obj"
                    && (hasProject ??= Directory.EnumerateFiles(directory, "*.csproj").Any())
            )
                continue;
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"App upgrades do not follow symbolic links: {item.Name}");
            if (item is DirectoryInfo)
            {
                var target = copyTo is null
                    ? null
                    : Directory.CreateDirectory(Path.Combine(copyTo, item.Name)).FullName;
                foreach (var child in Enumerate(item.FullName, target, cancellationToken))
                    yield return child;
            }
            else
                yield return item.FullName;
        }
    }

    internal static string? Hash(string file)
    {
        if (!File.Exists(file))
            return null;
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public void Dispose() => _scratch.Delete(recursive: true);
}

/// <summary>One observed revision. The manifest contains file hashes, never a live handle to the checkout.</summary>
internal sealed record UpgradeSnapshot(
    AppDescription Description,
    string Digest,
    IReadOnlyDictionary<string, string> Files
);

internal sealed record UpgradeCandidate(AppDescription Description, string Digest, IReadOnlyList<UpgradeChange> Changes)
{
    internal string? TargetVersion { get; init; }
    internal IReadOnlyList<string> RetiredDirectories { get; init; } = [];
}

/// <summary>Translate tool diagnostics after rendering, without retaining the working copy or its contents.</summary>
internal sealed record CheckoutPaths(string Workspace, string Source)
{
    internal string Local(string text) =>
        text.Replace(
            Workspace + Path.DirectorySeparatorChar,
            Path.TrimEndingDirectorySeparator(Source) + Path.DirectorySeparatorChar,
            StringComparison.Ordinal
        );
}
