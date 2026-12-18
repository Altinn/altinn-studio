using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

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
/// A derived view cached on an <see cref="AppSnapshot"/> that knows which file paths affect it and can carry over
/// across unchanged snapshots or update incrementally.
/// </summary>
internal interface ISnapshotView
{
    bool AffectedBy(AppPath path, bool ignoreCase);
    ISnapshotView? Update(IReadOnlyList<(AppPath Path, SnapshotFile? Updated)> changes, bool ignoreCase) => null;
}

/// <summary>
/// An app as its files, at one point of an upgrade. It never changes: a change gives the next snapshot. The app before
/// the upgrade is the first one.
/// </summary>
internal sealed class AppSnapshot
{
    private readonly ImmutableDictionary<string, SnapshotFile> _files;
    private readonly ImmutableDictionary<IDerived, object?> _given;
    private readonly ConcurrentDictionary<object, Lazy<object>> _views;
    private readonly Lazy<AppDescription> _description;
    private readonly bool _ignoreCase;
    private readonly EnclosingCheckout? _checkout;

    private AppSnapshot(
        ImmutableDictionary<string, SnapshotFile> files,
        EnclosingCheckout? checkout,
        ImmutableDictionary<IDerived, object?>? given = null,
        ConcurrentDictionary<object, Lazy<object>>? views = null
    )
    {
        _files = files;
        _checkout = checkout;
        _given = given ?? ImmutableDictionary<IDerived, object?>.Empty;
        _views = views ?? new();
        _ignoreCase = ReferenceEquals(files.KeyComparer, StringComparer.OrdinalIgnoreCase);
        _description = new Lazy<AppDescription>(Describe);
    }

    /// <summary>
    /// A snapshot of the files given. Paths that differ only in case name one file when the app is on a file system
    /// that ignores case. The files of the checkout that holds the app, outside its folder, are what the app's project
    /// imports and references there, which no upgrade changes.
    /// </summary>
    public static AppSnapshot Create(
        IEnumerable<KeyValuePair<AppPath, AppFileContent>> files,
        bool ignoreCase = false,
        EnclosingCheckout? checkout = null
    )
    {
        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var builder = ImmutableDictionary.CreateBuilder<string, SnapshotFile>(comparer);
        foreach (var (path, content) in files)
            builder.Add(path.Value, new SnapshotFile(path, content));
        return new AppSnapshot(builder.ToImmutable(), checkout);
    }

    internal bool IgnoreCase => _ignoreCase;

    /// <summary>The path of every file, in order.</summary>
    public IEnumerable<AppPath> Paths => _files.Values.Select(file => file.Path).Order();

    /// <summary>What the files say about the app.</summary>
    public AppDescription Description => _description.Value;

    /// <summary>The file at a path, or <c>null</c> when the app has none.</summary>
    public SnapshotFile? Find(AppPath path) => _files.GetValueOrDefault(path.Value);

    /// <summary>The files at the paths of a pattern, in the order of their paths.</summary>
    public ValueList<SnapshotFile> Find(FilePattern pattern)
    {
        if (pattern.IsLiteral)
            return _files.TryGetValue(pattern.Value, out var file) ? [file] : [];

        var ignoreCase = _ignoreCase;
        return [.. _files.Values.Where(file => pattern.Matches(file.Path, ignoreCase)).OrderBy(file => file.Path)];
    }

    /// <summary>The snapshot with one file written. A file that is there keeps the path it has.</summary>
    public AppSnapshot With(AppPath path, AppFileContent content)
    {
        var updated = new SnapshotFile(Find(path)?.Path ?? path, content);
        return new(_files.SetItem(path.Value, updated), _checkout, _given, NextViews([(updated.Path, updated)]));
    }

    /// <summary>The snapshot without the file at a path.</summary>
    public AppSnapshot Without(AppPath path) =>
        new(_files.Remove(path.Value), _checkout, _given, NextViews([(path, null)]));

    /// <summary>The snapshot with a batch of writes applied together.</summary>
    internal AppSnapshot Apply(IReadOnlyList<FileWrite> writes)
    {
        if (writes.Count == 0)
            return this;
        if (writes.Count == 1)
        {
            var single = writes[0];
            return single.After is null ? Without(single.Path) : With(single.Path, single.After);
        }

        var builder = _files.ToBuilder();
        var changes = new List<(AppPath Path, SnapshotFile? Updated)>(writes.Count);
        foreach (var write in writes)
        {
            if (write.After is null)
            {
                builder.Remove(write.Path.Value);
                changes.Add((write.Path, null));
            }
            else
            {
                var spelled = builder.TryGetValue(write.Path.Value, out var existing) ? existing.Path : write.Path;
                var updated = new SnapshotFile(spelled, write.After);
                builder[write.Path.Value] = updated;
                changes.Add((spelled, updated));
            }
        }
        return new(builder.ToImmutable(), _checkout, _given, NextViews(changes));
    }

    private ConcurrentDictionary<object, Lazy<object>>? NextViews(
        IReadOnlyList<(AppPath Path, SnapshotFile? Updated)> changes
    )
    {
        if (_views.IsEmpty)
            return null;

        ConcurrentDictionary<object, Lazy<object>>? next = null;
        foreach (var (key, lazy) in _views)
        {
            if (!lazy.IsValueCreated || lazy.Value is not ISnapshotView view)
                continue;

            List<(AppPath Path, SnapshotFile? Updated)>? relevant = null;
            for (var i = 0; i < changes.Count; i++)
            {
                if (view.AffectedBy(changes[i].Path, _ignoreCase))
                {
                    relevant ??= [];
                    relevant.Add(changes[i]);
                }
            }

            if (relevant is null)
            {
                next ??= new();
                next[key] = lazy;
            }
            else if (view.Update(relevant, _ignoreCase) is { } updatedView)
            {
                next ??= new();
                next[key] = new Lazy<object>(updatedView);
            }
        }
        return next;
    }

    /// <summary>
    /// The snapshot with a derived value at hand, so that it is not worked out from the app. An app that exists only
    /// in memory has no project to restore, for one.
    /// </summary>
    public AppSnapshot Given<T>(Derived<T> derived, T? value)
        where T : class => new(_files, _checkout, _given.SetItem(derived, value));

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
        var reader = new AppDescriptionReader(_checkout?.FoldersAbove ?? 0);
        foreach (var path in Paths)
        {
            if (reader.Needs(path))
                reader.Read(path, _files[path.Value].Content.Bytes);
        }
        if (_checkout is not null)
            reader.ReadOutside(_checkout.Read);
        return reader.Build();
    }
}
