using System.Security.AccessControl;
using System.Security.Cryptography;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Owns an isolated copy of the app working tree, safe case-aware path resolution, atomic
/// revision-checked edits, ownership tracking, integrity verification, and publication back
/// to the user's checkout. Disposing discards an unapplied workspace.
/// </summary>
internal sealed class UpgradeWorkspace : IDisposable
{
    private sealed record Requirement(string Owner, Func<ReadOnlySpan<byte>, bool> Accepts);

    private sealed class Revision(string? contentHash)
    {
        public int Sequence { get; set; }
        public string? ContentHash { get; set; } = contentHash;
        public List<string> Owners { get; } = [];
        public List<Requirement> Requirements { get; } = [];
    }

    private readonly DirectoryInfo _scratch;
    private readonly bool _ownsDirectory;
    private readonly string _sourceRoot;
    private readonly IReadOnlyDictionary<string, string> _sourceFiles;
    private readonly bool _caseInsensitive;
    private readonly Dictionary<string, string> _canonical = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Revision> _written = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletedDirectories = new(StringComparer.Ordinal);
    private int _sequence;

    private UpgradeWorkspace(
        DirectoryInfo scratch,
        bool ownsDirectory,
        string sourceRoot,
        UpgradeSnapshot source,
        bool? caseInsensitive = null
    )
    {
        _scratch = scratch;
        _ownsDirectory = ownsDirectory;
        _sourceRoot = sourceRoot;
        _sourceFiles = source.Files;
        _caseInsensitive = caseInsensitive ?? IsCaseInsensitive(scratch.FullName);
        if (_caseInsensitive)
        {
            foreach (var key in source.Files.Keys)
                _canonical[key] = key;
        }
        Paths = new CheckoutPaths(scratch.FullName, sourceRoot);
        Source = source;
    }

    public UpgradeSnapshot Source { get; }
    public string Root => _scratch.FullName;
    internal bool CaseInsensitive => _caseInsensitive;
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
            return new UpgradeWorkspace(scratch, ownsDirectory: true, root, source);
        }
        catch
        {
            DeleteScratch(scratch);
            throw;
        }
    }

    /// <summary>Binds a workspace directly to an existing directory (for isolated rule and workspace tests).</summary>
    internal static UpgradeWorkspace ForDirectory(
        string root,
        IReadOnlyDictionary<string, string> sourceFiles,
        bool? caseInsensitive = null
    ) =>
        new(
            new DirectoryInfo(root),
            ownsDirectory: false,
            root,
            new UpgradeSnapshot(ReadDescription(root), sourceFiles),
            caseInsensitive
        );

    internal void ApplyEdits(string owner, IReadOnlyList<WorkspaceEdit> edits)
    {
        if (edits.Count == 0)
            return;

        var seen = new HashSet<string>(_caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var fileEdits = new List<(WorkspaceEdit Edit, string FullPath)>();
        var directoryEdits = new List<WorkspaceEdit.DeleteEmptyDirectory>();
        var pending = new List<(string Path, string? Hash, Requirement? Requirement)>();

        foreach (var edit in edits)
        {
            if (edit is WorkspaceEdit.DeleteEmptyDirectory directory)
            {
                directoryEdits.Add(directory);
                continue;
            }

            var relative = CanonicalPath(edit.Path.Value);
            var fullPath = ResolvePath(Root, relative);
            if (!seen.Add(relative))
                throw new InvalidDataException($"Multiple edits target {relative} in the same operation.");

            var (expected, proposed, acceptsLater) = edit switch
            {
                WorkspaceEdit.WriteFile write => (write.Expected, write.Proposed, write.AcceptsLaterRevision),
                WorkspaceEdit.DeleteFile delete => (delete.Expected, (byte[]?)null, null),
                _ => throw new InvalidOperationException($"Unsupported edit: {edit.GetType().Name}"),
            };

            var current = _written.TryGetValue(relative, out var prior)
                ? prior.ContentHash
                : _sourceFiles.GetValueOrDefault(relative);
            if (current != Digest(expected))
                throw new InvalidDataException($"Unexpected input for {owner} in {relative}.");

            var next = Digest(proposed);
            if (current == next)
                continue;

            if (prior is not null)
            {
                foreach (var requirement in prior.Requirements)
                {
                    if (proposed is null || !requirement.Accepts(proposed))
                        throw new InvalidDataException(
                            $"The edit by {owner} invalidates the result of {requirement.Owner} in {relative}."
                        );
                }
            }

            EnsureWritable(fullPath);
            fileEdits.Add((edit, fullPath));
            var guard = acceptsLater is { } check ? new Requirement(owner, check) : null;
            pending.Add((relative, next, guard));
        }

        ExecuteFileEdits(fileEdits, atomic: false);

        foreach (var (path, hash, guard) in pending)
            RecordRevision(path, hash, owner, guard);

        foreach (var directory in directoryEdits)
        {
            var path = ResolvePath(Root, directory.Path.Value);
            DeleteEmptyDirectoryOnDisk(
                path,
                directory.Recursive,
                removed =>
                    _deletedDirectories.Add(
                        Path.GetRelativePath(Root, removed).Replace(Path.DirectorySeparatorChar, '/')
                    )
            );
        }
    }

    /// <summary>
    /// Records a file already written in the private workspace by an external SDK tool (such as
    /// <c>dotnet restore</c> updating <c>packages.lock.json</c>) without touching disk again.
    /// </summary>
    internal void RecordExternalWrite(string owner, AppPath path, byte[]? before, byte[] after)
    {
        var relative = CanonicalPath(path.Value);
        var current = _written.TryGetValue(relative, out var prior)
            ? prior.ContentHash
            : _sourceFiles.GetValueOrDefault(relative);
        if (current != Digest(before))
            throw new InvalidDataException($"Unexpected input for {owner} in {relative}.");

        var next = Digest(after);
        if (current == next)
            return;

        if (prior is not null)
        {
            foreach (var requirement in prior.Requirements)
            {
                if (!requirement.Accepts(after))
                    throw new InvalidDataException(
                        $"The edit by {owner} invalidates the result of {requirement.Owner} in {relative}."
                    );
            }
        }

        RecordRevision(relative, next, owner, guard: null);
    }

    private void RecordRevision(string path, string? hash, string owner, Requirement? guard)
    {
        if (!_written.TryGetValue(path, out var revision))
        {
            revision = new Revision(hash);
            _written.Add(path, revision);
        }
        if (_caseInsensitive)
            _canonical[path] = path;
        revision.ContentHash = hash;
        revision.Sequence = ++_sequence;
        if (guard is not null)
            revision.Requirements.Add(guard);
        if (!revision.Owners.Contains(owner, StringComparer.Ordinal))
            revision.Owners.Add(owner);
    }

    // A later migration may have reused a directory. Return only net deletions, deepest first.
    internal IReadOnlyList<string> DeletedDirectories() =>
        [
            .. _deletedDirectories
                .Where(path => !Directory.Exists(ResolvePath(Root, path)))
                .OrderByDescending(path => path.Length)
                .ThenBy(path => path, StringComparer.Ordinal),
        ];

    internal IReadOnlyList<UpgradeChange> VerifyChanges(IReadOnlyDictionary<string, string> candidate)
    {
        var changes = new List<UpgradeChange>();
        // Publication installs replacements first and retains the proposal order within each
        // group. A layout mapping can be deleted only after the last source page is gone.
        foreach (var (path, revision) in _written.OrderBy(entry => entry.Value.Sequence))
        {
            if (candidate.GetValueOrDefault(path) != revision.ContentHash)
                throw new InvalidDataException($"The proposed content changed outside its migration in {path}.");
            var before = _sourceFiles.GetValueOrDefault(path);
            if (before != revision.ContentHash)
                changes.Add(
                    new UpgradeChange(path, before, revision.ContentHash) { Owners = revision.Owners.ToArray() }
                );
        }

        foreach (var path in _sourceFiles.Keys.Union(candidate.Keys))
        {
            if (
                !_written.ContainsKey(path)
                && _sourceFiles.GetValueOrDefault(path) != candidate.GetValueOrDefault(path)
            )
                throw new InvalidDataException(
                    $"An external tool or undeclared write changed {path}. No changes can be applied."
                );
        }

        return changes;
    }

    public UpgradeCandidate InspectCandidate(CancellationToken cancellationToken)
    {
        var proposed = CaptureCandidate(cancellationToken);
        return new UpgradeCandidate(proposed.Description, proposed.Files, VerifyChanges(proposed.Files))
        {
            DeletedDirectories = DeletedDirectories(),
        };
    }

    internal UpgradeCandidate InspectLegacyCandidate(
        IReadOnlyList<string> deletedDirectories,
        CancellationToken cancellationToken
    )
    {
        var proposed = CaptureCandidate(cancellationToken);
        return new UpgradeCandidate(proposed.Description, proposed.Files, LegacyChanges(proposed))
        {
            DeletedDirectories = deletedDirectories,
        };
    }

    private UpgradeSnapshot CaptureCandidate(CancellationToken cancellationToken)
    {
        var proposed = Capture(Root, null, cancellationToken);
        if (
            Source.Description.AppProject is ProjectDescription.WellFormed
            && proposed.Description.AppProject is not ProjectDescription.WellFormed
        )
            throw new InvalidDataException("The upgrade removed the app project or made it unreadable.");
        return proposed;
    }

    /// <summary>
    /// Checks write permissions across the write set before touching the first file, then publishes
    /// replacements atomically before deleting inputs.
    /// </summary>
    public void Apply(UpgradeCandidate candidate, CancellationToken cancellationToken, Action<string>? applied = null)
    {
        foreach (var change in candidate.Changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = ResolvePath(_sourceRoot, change.Path);
            if (Directory.Exists(path))
                throw new IOException($"Cannot replace directory with file: {change.Path}");
            if (Hash(path) != change.BeforeHash)
                throw new IOException($"File changed since the upgrade was planned: {change.Path}");
            EnsureWritable(path);
            if (OperatingSystem.IsWindows() && change.BeforeHash is not null)
            {
                // File.Delete can coexist with readers that share delete access. File.Move with
                // overwrite needs the destination closed even when those readers share deletion.
                using var probe = new FileInfo(path).Create(
                    FileMode.Open,
                    FileSystemRights.Delete,
                    change.AfterHash is null ? FileShare.ReadWrite | FileShare.Delete : FileShare.None,
                    bufferSize: 1,
                    FileOptions.None,
                    fileSecurity: null
                );
            }
        }

        foreach (var change in candidate.Changes.OrderBy(change => change.AfterHash is null))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = ResolvePath(_sourceRoot, change.Path);
            if (change.AfterHash is null)
                File.Delete(path);
            else
                InstallFile(
                    path,
                    change.BeforeHash is not null,
                    temporary => File.Copy(ResolvePath(Root, change.Path), temporary)
                );
            applied?.Invoke(change.Path);
        }

        // Never walk the checkout recursively to prune folders. Only delete the exact empty
        // directories removed by the plan. A newly created child belongs to the developer.
        foreach (var relative in candidate.DeletedDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = ResolvePath(_sourceRoot, relative);
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
    }

    /// <summary>
    /// Applies filesystem edits directly to disk with atomic replacement and duplicate detection.
    /// Used by standalone legacy adapters, lockfile rollback, and unit-test fixtures.
    /// </summary>
    internal static void ApplyDirect(string root, IReadOnlyList<WorkspaceEdit> edits, bool? caseInsensitive = null)
    {
        if (edits.Count == 0)
            return;

        var ignoreCase = caseInsensitive ?? IsCaseInsensitive(root);
        var paths = new HashSet<string>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var fileEdits = new List<(WorkspaceEdit Edit, string FullPath)>();
        var directoryEdits = new List<(WorkspaceEdit.DeleteEmptyDirectory Edit, string FullPath)>();

        foreach (var edit in edits)
        {
            var fullPath = ResolvePath(root, edit.Path);
            if (edit is WorkspaceEdit.DeleteEmptyDirectory directory)
            {
                directoryEdits.Add((directory, fullPath));
                continue;
            }

            if (!paths.Add(edit.Path.Value))
                throw new InvalidDataException($"Multiple edits target {edit.Path.Value} in the same operation.");

            var expected = edit switch
            {
                WorkspaceEdit.WriteFile write => write.Expected,
                WorkspaceEdit.DeleteFile delete => delete.Expected,
                _ => throw new InvalidOperationException($"Unsupported edit: {edit.GetType().Name}"),
            };
            CheckOnDisk(fullPath, expected);
            EnsureWritable(fullPath);
            fileEdits.Add((edit, fullPath));
        }

        ExecuteFileEdits(fileEdits, atomic: true);

        foreach (var (directory, fullPath) in directoryEdits)
            DeleteEmptyDirectoryOnDisk(fullPath, directory.Recursive);
    }

    internal static string ResolvePath(string root, AppPath path) => ResolvePath(root, path.Value);

    internal static string ResolvePath(string root, string relative)
    {
        var path = Path.GetFullPath(root);
        if (Path.IsPathRooted(relative) || relative.Contains('\\'))
            throw new InvalidDataException($"Invalid repository path: {relative}");
        foreach (var part in relative.Split('/'))
        {
            if (part is "" or "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Invalid repository path: {relative}");
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget is not null)
                throw new IOException($"Cannot apply changes through a link: {relative}");
        }
        return path;
    }

    internal static (string FullPath, AppPath ObservedPath)? ResolveExistingFile(
        string root,
        AppPath relative,
        bool? caseInsensitive = null
    )
    {
        var fullRoot = Path.GetFullPath(root);
        var ignoreCase = caseInsensitive ?? IsCaseInsensitive(fullRoot);
        if (!ignoreCase)
        {
            var exact = ResolvePath(fullRoot, relative);
            return File.Exists(exact) ? (exact, relative) : null;
        }

        if (!Directory.Exists(fullRoot))
            return null;

        var current = fullRoot;
        var observedSegments = new List<string>();
        foreach (var part in relative.Value.Split('/'))
        {
            if (part is "" or "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Invalid repository path: {relative.Value}");
            if (!Directory.Exists(current))
                return null;
            var matches = Directory
                .EnumerateFileSystemEntries(
                    current,
                    part,
                    new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }
                )
                .ToArray();
            var match =
                matches.FirstOrDefault(entry => string.Equals(Path.GetFileName(entry), part, StringComparison.Ordinal))
                ?? (matches.Length == 1 ? matches[0] : null);
            if (match is null)
                return null;
            if (new FileInfo(match).LinkTarget is not null)
                throw new IOException($"Cannot apply changes through a link: {relative.Value}");
            current = match;
            observedSegments.Add(Path.GetFileName(match));
        }

        return File.Exists(current) ? (current, AppPath.Parse(string.Join('/', observedSegments))) : null;
    }

    internal static string? ResolveExistingDirectory(string root, AppPath? directory)
    {
        var full = directory is null ? Path.GetFullPath(root) : ResolvePath(root, directory);
        return Directory.Exists(full) ? full : null;
    }

    internal static AppPath? TryToAppPath(string root, string osPath, bool caseInsensitive)
    {
        if (string.IsNullOrWhiteSpace(osPath))
            return null;
        string fullRoot;
        string fullTarget;
        try
        {
            fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(osPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (
            fullTarget.Length <= fullRoot.Length
            || !fullTarget.StartsWith(fullRoot, comparison)
            || fullTarget[fullRoot.Length] != Path.DirectorySeparatorChar
        )
            return null;

        var relative = fullTarget[(fullRoot.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        if (!AppPath.TryParse(relative, out var parsed))
            return null;

        if (caseInsensitive && ResolveExistingFile(fullRoot, parsed, caseInsensitive: true) is { } existing)
            return existing.ObservedPath;

        return parsed;
    }

    internal static bool IsCaseInsensitive(string directory)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var name = Path.GetFileName(trimmed);
        var parent = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(parent))
            return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        var swapped = new string(name.Select(SwapCase).ToArray());
        return swapped == name
            ? OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            : Directory.Exists(Path.Combine(parent, swapped));
    }

    internal static Dictionary<string, string> HashFiles(string root, CancellationToken cancellationToken) =>
        Enumerate(root, null, cancellationToken)
            .ToDictionary(
                file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'),
                file => Hash(file) ?? throw new IOException($"App file disappeared: {file}"),
                StringComparer.Ordinal
            );

    internal static AppDescription ReadDescription(string root)
    {
        var reader = new AppDescriptionReader();
        if (!Directory.Exists(root))
            return reader.Build();
        foreach (var file in Enumerate(root, null, CancellationToken.None))
        {
            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (AppPath.TryParse(relative, out var path) && reader.Needs(path))
                reader.Read(path, File.ReadAllBytes(file));
        }
        return reader.Build();
    }

    internal static string? Hash(string file)
    {
        if (!File.Exists(file))
            return null;
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public void Dispose()
    {
        if (_ownsDirectory)
            DeleteScratch(_scratch);
    }

    private static void DeleteScratch(DirectoryInfo scratch)
    {
        if (!scratch.Exists)
            return;
        ClearReadOnly(scratch);
        scratch.Delete(recursive: true);
    }

    private static void ClearReadOnly(DirectoryInfo directory)
    {
        if (directory.Attributes.HasFlag(FileAttributes.ReadOnly))
            directory.Attributes &= ~FileAttributes.ReadOnly;

        foreach (
            var entry in directory.EnumerateFileSystemInfos(
                "*",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }
            )
        )
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    private string CanonicalPath(string relative) =>
        _caseInsensitive && _canonical.TryGetValue(relative, out var actual) ? actual : relative;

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

    private static void ExecuteFileEdits(List<(WorkspaceEdit Edit, string FullPath)> fileEdits, bool atomic)
    {
        foreach (var (edit, fullPath) in fileEdits.OrderBy(e => e.Edit is WorkspaceEdit.DeleteFile))
        {
            switch (edit)
            {
                case WorkspaceEdit.DeleteFile:
                    File.Delete(fullPath);
                    break;
                case WorkspaceEdit.WriteFile write when atomic:
                    InstallFile(
                        fullPath,
                        write.Expected is not null,
                        temporary => File.WriteAllBytes(temporary, write.Proposed)
                    );
                    break;
                case WorkspaceEdit.WriteFile write:
                    Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? throw new InvalidDataException());
                    File.WriteAllBytes(fullPath, write.Proposed);
                    break;
            }
        }
    }

    private static void CheckOnDisk(string path, byte[]? expected)
    {
        if (
            Directory.Exists(path)
            || (
                expected is null
                    ? File.Exists(path)
                    : !File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(expected)
            )
        )
            throw new IOException($"Content differs from the planned revision of {path}.");
    }

    // A rename on Unix can replace a read-only file in a writable directory.
    private static void EnsureWritable(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException($"Cannot replace the read-only file {path}.");
    }

    private static void InstallFile(string path, bool replace, Action<string> prepare)
    {
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidDataException());
        var temporary = Path.Combine(directory.FullName, Path.GetRandomFileName());
        try
        {
            prepare(temporary);
            if (!OperatingSystem.IsWindows() && replace)
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
            File.Move(temporary, path, overwrite: replace);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void DeleteEmptyDirectoryOnDisk(string path, bool recursive, Action<string>? removed = null)
    {
        if (!Directory.Exists(path) || new DirectoryInfo(path).LinkTarget is not null)
            return;
        if (recursive)
        {
            foreach (var child in Directory.EnumerateDirectories(path))
                DeleteEmptyDirectoryOnDisk(child, recursive: true, removed);
        }
        if (Directory.EnumerateFileSystemEntries(path).Any())
            return;
        Directory.Delete(path);
        removed?.Invoke(path);
    }

    private static UpgradeSnapshot Capture(string root, string? destination, CancellationToken cancellationToken)
    {
        var reader = new AppDescriptionReader();
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Enumerate(root, destination, cancellationToken))
        {
            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!AppPath.TryParse(relative, out var path))
                throw new IOException($"Unsupported app path: {relative}");
            var readFrom = file;
            if (destination is not null)
            {
                readFrom = ResolvePath(destination, path);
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

        return new UpgradeSnapshot(reader.Build(), files.AsReadOnly());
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

    private static string? Digest(byte[]? content) =>
        content is null ? null : Convert.ToHexStringLower(SHA256.HashData(content));

    private static char SwapCase(char c)
    {
        if (!char.IsLetter(c))
            return c;
        return char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c);
    }
}

/// <summary>One observed revision. The manifest contains file hashes, never a live handle to the checkout.</summary>
internal sealed record UpgradeSnapshot(AppDescription Description, IReadOnlyDictionary<string, string> Files);

internal sealed record UpgradeCandidate(
    AppDescription Description,
    IReadOnlyDictionary<string, string> Files,
    IReadOnlyList<UpgradeChange> Changes
)
{
    internal IReadOnlyList<string> DeletedDirectories { get; init; } = [];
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
