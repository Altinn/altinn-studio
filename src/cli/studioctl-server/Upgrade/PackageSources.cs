using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Altinn.Studio.Common.Domain;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Reads what package sources say about a package: the versions they publish and what each needs. It asks the
/// sources themselves, the way NuGet does, and downloads no package.
/// </summary>
/// <remarks>
/// Only sources that speak NuGet's protocol over HTTP and need no sign-in are read. A folder of packages, or a
/// source that asks who is calling, is given back as not read.
/// </remarks>
internal sealed class PackageSources
{
    private static readonly HttpClient _shared = new(
        new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, MaxConnectionsPerServer = 16 }
    )
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    // Service index -> RegistrationsBaseUrl rarely changes for a feed during a server's lifetime.
    // Only cached when using the shared HTTP client so test fakes are never bypassed.
    private static readonly ConcurrentDictionary<string, string> _sharedRegistrations = new(StringComparer.Ordinal);

    private readonly HttpMessageInvoker _http;
    private readonly ValueList<string> _sources;
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _registrations = new(StringComparer.Ordinal);

    /// <param name="sources">The sources, as NuGet lists them: an address or a folder each.</param>
    public PackageSources(ValueList<string> sources)
        : this(sources, _shared) { }

    internal PackageSources(ValueList<string> sources, HttpMessageInvoker http) => (_sources, _http) = (sources, http);

    /// <summary>
    /// The versions of a package that the sources publish, lowest first, and the sources that could not be read.
    /// The package is <c>null</c> when no source that was read has it.
    /// </summary>
    public Task<(PublishedPackage? Package, ValueList<string> Unread)> Read(string id, CancellationToken token) =>
        ReadCore(id, minVersion: null, currentVersion: null, needsUpgrade: null, token);

    /// <summary>
    /// Reads only registration pages whose versions can be at least <paramref name="minVersion"/>.
    /// Returns a non-null package with empty versions when a source lists the package exclusively below
    /// <paramref name="minVersion"/>, matching full read presence semantics.
    /// </summary>
    public Task<(PublishedPackage? Package, ValueList<string> Unread)> ReadFromVersion(
        string id,
        NuGetVersion minVersion,
        CancellationToken token
    ) => ReadCore(id, minVersion, currentVersion: null, needsUpgrade: null, token);

    /// <summary>
    /// Reads only the registration pages needed to decide whether <paramref name="currentVersion"/> requires a v9
    /// upgrade and, if so, find the lowest compatible replacement at or above <paramref name="currentVersion"/>.
    /// </summary>
    public Task<(PublishedPackage? Package, ValueList<string> Unread)> ReadForChoice(
        string id,
        NuGetVersion? currentVersion,
        Func<PublishedVersion, bool> needsUpgrade,
        CancellationToken token
    ) => currentVersion is null ? Read(id, token) : ReadCore(id, minVersion: null, currentVersion, needsUpgrade, token);

    private async Task<(PublishedPackage? Package, ValueList<string> Unread)> ReadCore(
        string id,
        NuGetVersion? minVersion,
        NuGetVersion? currentVersion,
        Func<PublishedVersion, bool>? needsUpgrade,
        CancellationToken token
    )
    {
        var sourceTasks = new Task<SourceIndex>[_sources.Count];
        for (var i = 0; i < _sources.Count; i++)
            sourceTasks[i] = ReadIndex(_sources[i], id, token);
        var indices = await Task.WhenAll(sourceTasks);

        var unread = new string?[_sources.Count];

        // Pass 1: inline items + initial page selection (all pages for full read, upper >= minVersion for ReadFromVersion,
        // or only the page(s) covering currentVersion for ReadForChoice).
        var initialFetches = new Task<string?>[_sources.Count];
        for (var i = 0; i < indices.Length; i++)
        {
            var index = indices[i];
            if (index.Error is not null)
            {
                unread[i] = index.Error;
                initialFetches[i] = Task.FromResult<string?>(null);
                continue;
            }
            if (!index.Found)
            {
                initialFetches[i] = Task.FromResult<string?>(null);
                continue;
            }

            var toFetch = new List<PageEntry>();
            foreach (var page in index.Pages)
            {
                if (page.Inline is not null)
                {
                    page.Fetched = true;
                    continue;
                }
                if (ShouldFetchInitialPage(page, minVersion, currentVersion))
                    toFetch.Add(page);
            }
            initialFetches[i] = FetchPages(index.Source, toFetch, token);
        }

        var initialErrors = await Task.WhenAll(initialFetches);
        for (var i = 0; i < indices.Length; i++)
        {
            if (initialErrors[i] is { } error)
                unread[i] ??= error;
        }

        // Pass 2 (ReadForChoice only): if currentVersion was found and doesn't need upgrading, we are done.
        // If it needs upgrading, fetch remaining pages >= currentVersion. If it wasn't found at all, fetch remaining pages.
        if (currentVersion is not null && needsUpgrade is not null)
        {
            var current = FindVersion(indices, unread, currentVersion);
            if (current is null || needsUpgrade(current))
            {
                var minRemaining = current is not null ? currentVersion : null;
                var followUpFetches = new Task<string?>[_sources.Count];
                for (var i = 0; i < indices.Length; i++)
                {
                    if (unread[i] is not null || !indices[i].Found)
                    {
                        followUpFetches[i] = Task.FromResult<string?>(null);
                        continue;
                    }
                    var remaining = new List<PageEntry>();
                    foreach (var page in indices[i].Pages)
                    {
                        if (page.Fetched)
                            continue;
                        if (minRemaining is null || page.Upper is null || page.Upper >= minRemaining)
                            remaining.Add(page);
                    }
                    followUpFetches[i] = FetchPages(indices[i].Source, remaining, token);
                }

                var followUpErrors = await Task.WhenAll(followUpFetches);
                for (var i = 0; i < indices.Length; i++)
                {
                    if (followUpErrors[i] is { } error)
                        unread[i] ??= error;
                }
            }
        }

        var versions = new Dictionary<NuGetVersion, PublishedVersion>();
        var succeededWithPackage = false;
        for (var i = 0; i < indices.Length; i++)
        {
            if (unread[i] is not null || !indices[i].Found)
                continue;
            succeededWithPackage = true;
            MergeFetched(versions, indices[i]);
        }

        var unreadList = new List<string>();
        foreach (var item in unread)
        {
            if (item is not null)
                unreadList.Add(item);
        }

        PublishedPackage? package = null;
        if (versions.Count > 0)
            package = new PublishedPackage(id, [.. versions.Values.OrderBy(v => v.Version)]);
        else if (succeededWithPackage && minVersion is not null)
            package = new PublishedPackage(id, []);
        return (package, [.. unreadList]);
    }

    private static bool ShouldFetchInitialPage(PageEntry page, NuGetVersion? minVersion, NuGetVersion? currentVersion)
    {
        if (minVersion is not null)
            return page.Upper is null || page.Upper >= minVersion;
        if (currentVersion is not null)
            return page.Lower is null
                || page.Upper is null
                || (currentVersion >= page.Lower && currentVersion <= page.Upper);
        return true;
    }

    private static PublishedVersion? FindVersion(SourceIndex[] indices, string?[] unread, NuGetVersion target)
    {
        PublishedVersion? found = null;
        for (var i = 0; i < indices.Length; i++)
        {
            if (unread[i] is not null || !indices[i].Found)
                continue;
            foreach (var page in indices[i].Pages)
            {
                var items = page.Inline ?? page.Loaded;
                if (items is null)
                    continue;
                foreach (var version in items)
                {
                    if (version.Version != target)
                        continue;
                    if (found is null || (version.Listed && !found.Listed))
                        found = version;
                }
            }
        }
        return found;
    }

    private static void MergeFetched(Dictionary<NuGetVersion, PublishedVersion> target, SourceIndex index)
    {
        foreach (var page in index.Pages)
        {
            var items = page.Inline ?? page.Loaded;
            if (items is null)
                continue;
            foreach (var version in items)
            {
                if (!target.TryAdd(version.Version, version) && version.Listed && !target[version.Version].Listed)
                    target[version.Version] = version;
            }
        }
    }

    private async Task<SourceIndex> ReadIndex(string source, string id, CancellationToken token)
    {
        try
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
                throw new NotSupportedException("it is not a source on the web");

            var registrations =
                await GetRegistrationUrl(address, token)
                ?? throw new NotSupportedException("it does not say where its package versions are");

            // A source that does not have the package answers that there is nothing there.
            var indexUrl = new Uri($"{registrations.TrimEnd('/')}/{id.ToLowerInvariant()}/index.json");
            using var document = await Find(indexUrl, token);
            if (document is null)
                return new SourceIndex(source, Found: false, [], null);

            var pages = new List<PageEntry>();
            foreach (var page in document.RootElement.GetProperty("items").EnumerateArray())
            {
                if (page.TryGetProperty("items", out var inline))
                {
                    var leaves = new List<PublishedVersion>();
                    Add(leaves, inline);
                    pages.Add(new PageEntry(null, null, null, leaves));
                    continue;
                }

                var lower =
                    page.TryGetProperty("lower", out var lowerEl)
                    && NuGetVersion.TryParse(lowerEl.GetString(), out var parsedLower)
                        ? parsedLower
                        : null;
                var upper =
                    page.TryGetProperty("upper", out var upperEl)
                    && NuGetVersion.TryParse(upperEl.GetString(), out var parsedUpper)
                        ? parsedUpper
                        : null;
                var url = page.GetProperty("@id").GetString() ?? "";
                pages.Add(new PageEntry(url, lower, upper, null));
            }
            return new SourceIndex(source, Found: pages.Count > 0, pages, null);
        }
        catch (Exception error) when (IsReadableError(error, token))
        {
            return new SourceIndex(source, Found: false, [], $"{source}: {error.Message}");
        }
    }

    private async Task<string?> FetchPages(string source, List<PageEntry> pages, CancellationToken token)
    {
        if (pages.Count == 0)
            return null;

        try
        {
            var tasks = new Task[pages.Count];
            for (var i = 0; i < pages.Count; i++)
                tasks[i] = FetchPage(pages[i], token);
            await Task.WhenAll(tasks);
            return null;
        }
        catch (Exception error) when (IsReadableError(error, token))
        {
            return $"{source}: {error.Message}";
        }
    }

    private async Task FetchPage(PageEntry page, CancellationToken token)
    {
        using var paged = await Get(new Uri(page.Url ?? ""), token);
        var leaves = new List<PublishedVersion>();
        Add(leaves, paged.RootElement.GetProperty("items"));
        page.Loaded = leaves;
        page.Fetched = true;
    }

    private Task<string?> GetRegistrationUrl(Uri source, CancellationToken token)
    {
        if (ReferenceEquals(_http, _shared) && _sharedRegistrations.TryGetValue(source.AbsoluteUri, out var cached))
            return Task.FromResult<string?>(cached);

        var entry = _registrations.GetOrAdd(
            source.AbsoluteUri,
            _ => new Lazy<Task<string?>>(() => Registration(source, token))
        );
        return entry.Value;
    }

    // Where a source keeps what it knows of each package, by the newest form of it that the source has.
    private async Task<string?> Registration(Uri source, CancellationToken token)
    {
        using var document = await Get(source, token);
        string? found = null;
        foreach (var resource in document.RootElement.GetProperty("resources").EnumerateArray())
        {
            var type = resource.GetProperty("@type").GetString() ?? "";
            var address = resource.GetProperty("@id").GetString();
            if (type is "RegistrationsBaseUrl/3.6.0" or "RegistrationsBaseUrl/Versioned")
            {
                found = address;
                break;
            }
            if (type.StartsWith("RegistrationsBaseUrl", StringComparison.Ordinal))
                found ??= address;
        }
        if (found is not null && ReferenceEquals(_http, _shared))
            _sharedRegistrations.TryAdd(source.AbsoluteUri, found);
        return found;
    }

    private static bool IsReadableError(Exception error, CancellationToken token) =>
        error
            is HttpRequestException
                or JsonException
                or NotSupportedException
                or KeyNotFoundException
                or InvalidOperationException
                or UriFormatException
        || (error is OperationCanceledException && !token.IsCancellationRequested);

    private static void Add(List<PublishedVersion> versions, JsonElement leaves)
    {
        foreach (var leaf in leaves.EnumerateArray())
        {
            var entry = leaf.GetProperty("catalogEntry");
            var listed = !entry.TryGetProperty("listed", out var flag) || flag.ValueKind != JsonValueKind.False;
            if (!NuGetVersion.TryParse(entry.GetProperty("version").GetString(), out var version))
                continue;
            var needs = new List<PackageNeeds>();
            if (entry.TryGetProperty("dependencyGroups", out var groups))
            {
                foreach (var group in groups.EnumerateArray())
                    needs.Add(Needs(group));
            }
            versions.Add(new PublishedVersion(version, [.. needs], listed));
        }
    }

    private static PackageNeeds Needs(JsonElement group)
    {
        var framework = group.TryGetProperty("targetFramework", out var named) ? named.GetString() ?? "" : "";
        var packages = new List<NeededPackage>();
        if (group.TryGetProperty("dependencies", out var dependencies))
        {
            foreach (var dependency in dependencies.EnumerateArray())
            {
                var range = dependency.TryGetProperty("range", out var written) ? written.GetString() : null;
                packages.Add(
                    new NeededPackage(
                        dependency.GetProperty("id").GetString() ?? "",
                        VersionRange.TryParse(range ?? "", out var versions) ? versions : VersionRange.All
                    )
                );
            }
        }
        return new PackageNeeds(framework, [.. packages]);
    }

    private async Task<JsonDocument> Get(Uri address, CancellationToken token) =>
        await Find(address, token) ?? throw new HttpRequestException($"{address} is not there.");

    // What is at an address, or null when the source answers that nothing is.
    private async Task<JsonDocument?> Find(Uri address, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        using var response = await _http.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(token);
        return await JsonDocument.ParseAsync(content, cancellationToken: token);
    }

    private sealed record SourceIndex(string Source, bool Found, List<PageEntry> Pages, string? Error);

    private sealed class PageEntry(
        string? url,
        NuGetVersion? lower,
        NuGetVersion? upper,
        List<PublishedVersion>? inline
    )
    {
        public string? Url { get; } = url;
        public NuGetVersion? Lower { get; } = lower;
        public NuGetVersion? Upper { get; } = upper;
        public List<PublishedVersion>? Inline { get; } = inline;
        public List<PublishedVersion>? Loaded { get; set; }
        public bool Fetched { get; set; }
    }
}
