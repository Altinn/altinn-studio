using System.Security.Cryptography;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Only an explicit transition from a known revision can contribute to a plan. A tool writing to
/// the working copy cannot acquire ownership by making the file look different from the original.
/// </summary>
internal sealed class ChangeJournal(string root, IReadOnlyDictionary<string, string> source)
{
    private sealed record Requirement(string Owner, Func<ReadOnlySpan<byte>, bool> Accepts);

    private sealed class Revision(string? hash)
    {
        public int Sequence { get; set; }
        public string? Hash { get; set; } = hash;
        public List<string> Owners { get; } = [];
        public List<Requirement> Requirements { get; } = [];
    }

    private int _sequence;
    private readonly Dictionary<string, Revision> _written = new(StringComparer.Ordinal);

    private readonly HashSet<string> _retired = new(StringComparer.Ordinal);

    internal string Root => root;

    public CandidateWriter For(string owner) => new(edits => Apply(owner, edits));

    internal void Apply(string owner, MigrationResult proposal)
    {
        if (proposal.Edits.Count > 0)
            Apply(owner, proposal.Edits);
        foreach (var folder in proposal.Retirements)
        {
            var relative = Path.GetRelativePath(root, folder.Path).Replace(Path.DirectorySeparatorChar, '/');
            var path = SafePath.Resolve(root, relative);
            FileInstallation.Retire(
                folder with
                {
                    Path = path,
                },
                removed => _retired.Add(Path.GetRelativePath(root, removed).Replace(Path.DirectorySeparatorChar, '/'))
            );
        }
    }

    // Legacy importers move entire directories in the private tree. Remember only the
    // original folders under a declared source. A skipped move retires nothing.
    internal void TrackLegacyMove(string sourceDirectory)
    {
        var sourcePath = SafePath.Resolve(root, sourceDirectory);
        if (!Directory.Exists(sourcePath))
            return;

        _retired.Add(sourceDirectory);
        foreach (var child in Directory.EnumerateDirectories(sourcePath, "*", SearchOption.AllDirectories))
            _retired.Add(Path.GetRelativePath(root, child).Replace(Path.DirectorySeparatorChar, '/'));
    }

    // A later migration may have reused a folder. Apply only net retirements, deepest first.
    public IReadOnlyList<string> RetiredDirectories() =>
        [
            .. _retired
                .Where(path => !Directory.Exists(SafePath.Resolve(root, path)))
                .OrderByDescending(path => path.Length)
                .ThenBy(path => path, StringComparer.Ordinal),
        ];

    private void Apply(string owner, IReadOnlyList<DocumentEdit> edits)
    {
        var pending = new List<(string Path, string? Hash, Requirement? Requirement)>();
        foreach (var edit in edits)
        {
            var relative = Path.GetRelativePath(root, edit.Path).Replace(Path.DirectorySeparatorChar, '/');
            SafePath.Resolve(root, relative);
            var current = _written.TryGetValue(relative, out var prior)
                ? prior.Hash
                : source.GetValueOrDefault(relative);
            if (current != Digest(edit.Expected))
                throw new InvalidDataException($"Unexpected input for {owner} in {relative}.");
            var next = Digest(edit.Proposed);
            if (current == next)
                continue;
            if (prior is not null)
            {
                foreach (var requirement in prior.Requirements)
                    if (edit.Proposed is null || !requirement.Accepts(edit.Proposed))
                        throw new InvalidDataException(
                            $"The edit by {owner} invalidates the result of {requirement.Owner} in {relative}."
                        );
            }

            var guard = edit.AcceptsLaterRevision is { } check ? new Requirement(owner, check) : null;
            pending.Add((relative, next, guard));
        }

        FileInstallation.ApplyAll(edits);
        foreach (var (path, hash, guard) in pending)
        {
            if (!_written.TryGetValue(path, out var revision))
            {
                revision = new Revision(hash);
                _written.Add(path, revision);
            }
            revision.Hash = hash;
            revision.Sequence = ++_sequence;
            if (guard is not null)
                revision.Requirements.Add(guard);
            if (!revision.Owners.Contains(owner, StringComparer.Ordinal))
                revision.Owners.Add(owner);
        }
    }

    public IReadOnlyList<UpgradeChange> Verify(IReadOnlyDictionary<string, string> candidate)
    {
        var changes = new List<UpgradeChange>();
        // Publication installs replacements first and retains the proposal order within each
        // group. A layout mapping can be retired only after the last source page is gone.
        foreach (var (path, revision) in _written.OrderBy(entry => entry.Value.Sequence))
        {
            if (candidate.GetValueOrDefault(path) != revision.Hash)
                throw new InvalidDataException($"The proposed content changed outside its migration in {path}.");
            var before = source.GetValueOrDefault(path);
            if (before != revision.Hash)
                changes.Add(new UpgradeChange(path, before, revision.Hash) { Owners = revision.Owners.ToArray() });
        }
        foreach (var path in source.Keys.Union(candidate.Keys))
        {
            if (!_written.ContainsKey(path) && source.GetValueOrDefault(path) != candidate.GetValueOrDefault(path))
                throw new InvalidDataException(
                    $"An external tool or undeclared write changed {path}. No changes can be applied."
                );
        }
        return changes;
    }

    private static string? Digest(byte[]? content) =>
        content is null ? null : Convert.ToHexStringLower(SHA256.HashData(content));
}

internal static class SafePath
{
    public static string Resolve(string root, string relative)
    {
        var path = root;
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
}
