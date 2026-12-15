using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// The bytes of one file, which never change. A snapshot that leaves a file as it is shares its content with the
/// snapshot before it, so the documents opened from it are opened once.
/// </summary>
internal sealed class AppFileContent
{
    private readonly Lazy<byte[]> _bytes;
    private readonly Lazy<string> _hash;
    private readonly ConcurrentDictionary<AppFileKind, object> _opened = new();

    /// <summary>Content that is read when it is first asked for, and then kept.</summary>
    public AppFileContent(Func<byte[]> read)
    {
        _bytes = new Lazy<byte[]>(read);
        _hash = new Lazy<string>(() => Convert.ToHexStringLower(SHA256.HashData(_bytes.Value)));
    }

    public AppFileContent(TextContent text)
        : this(text.Encode) { }

    /// <summary>Content whose document of a kind is at hand, so that it is not opened from the bytes again.</summary>
    public AppFileContent(byte[] bytes, AppFileKind kind, object document)
        : this(() => bytes)
    {
        _opened[kind.OpenedAs] = document;
    }

    public ReadOnlyMemory<byte> Bytes => _bytes.Value;

    /// <summary>Names the bytes, to tell whether a file on disk still has them.</summary>
    public string Hash => _hash.Value;

    // The document of that kind, or the AppFileError that says why there is none.
    internal object Open(AppFileKind file) =>
        _opened.GetOrAdd(file.OpenedAs, static (kind, bytes) => kind.Open(bytes), _bytes.Value);
}

/// <summary>A file of a snapshot: its path as the app spells it, and its content.</summary>
internal sealed record SnapshotFile(AppPath Path, AppFileContent Content);

/// <summary>
/// An app as its files, at one point of an upgrade. It never changes: a change gives the next snapshot. The app before
/// the upgrade is the first one.
/// </summary>
internal sealed class AppSnapshot
{
    private readonly ImmutableDictionary<string, SnapshotFile> _files;
    private readonly ImmutableDictionary<IDerived, object?> _given;
    private readonly ConcurrentDictionary<object, Lazy<object>> _views = new();
    private readonly Lazy<AppDescription> _description;
    private readonly bool _ignoreCase;

    private AppSnapshot(
        ImmutableDictionary<string, SnapshotFile> files,
        ImmutableDictionary<IDerived, object?>? given = null
    )
    {
        _files = files;
        _given = given ?? ImmutableDictionary<IDerived, object?>.Empty;
        _ignoreCase = ReferenceEquals(files.KeyComparer, StringComparer.OrdinalIgnoreCase);
        _description = new Lazy<AppDescription>(Describe);
    }

    /// <summary>
    /// A snapshot of the files given. Paths that differ only in case name one file when the app is on a file system
    /// that ignores case.
    /// </summary>
    public static AppSnapshot Create(IEnumerable<KeyValuePair<AppPath, AppFileContent>> files, bool ignoreCase = false)
    {
        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var builder = ImmutableDictionary.CreateBuilder<string, SnapshotFile>(comparer);
        foreach (var (path, content) in files)
            builder.Add(path.Value, new SnapshotFile(path, content));
        return new AppSnapshot(builder.ToImmutable());
    }

    /// <summary>The path of every file, in order.</summary>
    public IEnumerable<AppPath> Paths => _files.Values.Select(file => file.Path).Order();

    /// <summary>What the files say about the app.</summary>
    public AppDescription Description => _description.Value;

    /// <summary>The file at a path, or <c>null</c> when the app has none.</summary>
    public SnapshotFile? Find(AppPath path) => _files.GetValueOrDefault(path.Value);

    /// <summary>The files at the paths of a pattern, in the order of their paths.</summary>
    public ValueList<SnapshotFile> Find(FilePattern pattern)
    {
        if (!pattern.Value.Contains('*'))
            return _files.TryGetValue(pattern.Value, out var file) ? [file] : [];

        var ignoreCase = _ignoreCase;
        return [.. _files.Values.Where(file => pattern.Matches(file.Path, ignoreCase)).OrderBy(file => file.Path)];
    }

    /// <summary>The snapshot with one file written. A file that is there keeps the path it has.</summary>
    public AppSnapshot With(AppPath path, AppFileContent content) =>
        new(_files.SetItem(path.Value, new SnapshotFile(Find(path)?.Path ?? path, content)), _given);

    /// <summary>The snapshot without the file at a path.</summary>
    public AppSnapshot Without(AppPath path) => new(_files.Remove(path.Value), _given);

    /// <summary>
    /// The snapshot with a derived value at hand, so that it is not worked out from the app. An app that exists only
    /// in memory has no project to restore, for one.
    /// </summary>
    public AppSnapshot Given<T>(Derived<T> derived, T? value)
        where T : class => new(_files, _given.SetItem(derived, value));

    /// <summary>Whether a derived value is at hand, and the value.</summary>
    internal bool TryGiven(IDerived derived, out object? value) => _given.TryGetValue(derived, out value);

    /// <summary>
    /// What is made of the files of this snapshot under a key, made the first time it is asked for and kept with the
    /// snapshot.
    /// </summary>
    internal T View<T>(object key, Func<AppSnapshot, T> make)
        where T : class =>
        (T)
            _views
                .GetOrAdd(key, static (_, state) => new Lazy<object>(() => state.make(state.app)), (make, app: this))
                .Value;

    private AppDescription Describe()
    {
        var reader = new AppDescriptionReader();
        foreach (var path in Paths)
        {
            if (reader.Needs(path))
                reader.Read(path, _files[path.Value].Content.Bytes);
        }
        return reader.Build();
    }
}
