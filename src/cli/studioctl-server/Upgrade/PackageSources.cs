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
    private const int ConnectionsPerServer = 16;
    private static readonly HttpClient _shared = new(
        new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = ConnectionsPerServer,
        }
    )
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _requests = new(StringComparer.OrdinalIgnoreCase);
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
    public async Task<(PublishedPackage? Package, ValueList<string> Unread)> Read(string id, CancellationToken token)
    {
        var results = await Task.WhenAll(_sources.Select(source => ReadSource(source, id, token)));
        token.ThrowIfCancellationRequested();

        // Merge in source order so the first listed copy of a version wins even if another source replies sooner.
        var versions = new Dictionary<NuGetVersion, PublishedVersion>();
        var unread = new List<string>();
        foreach (var (published, error) in results)
        {
            if (error is not null)
                unread.Add(error);
            foreach (var version in published)
            {
                if (!versions.TryAdd(version.Version, version) && version.Listed && !versions[version.Version].Listed)
                    versions[version.Version] = version;
            }
        }

        var package =
            versions.Count == 0 ? null : new PublishedPackage(id, [.. versions.Values.OrderBy(v => v.Version)]);
        return (package, [.. unread]);
    }

    private async Task<(IEnumerable<PublishedVersion> Versions, string? Error)> ReadSource(
        string source,
        string id,
        CancellationToken token
    )
    {
        try
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
                throw new NotSupportedException("it is not a source on the web");

            var registration = _registrations.GetOrAdd(
                address.AbsoluteUri,
                _ => new Lazy<Task<string?>>(() => Registration(address, token))
            );
            var registrations =
                await registration.Value
                ?? throw new NotSupportedException("it does not say where its package versions are");

            // A source that does not have the package answers that there is nothing there.
            var index = new Uri($"{registrations.TrimEnd('/')}/{id.ToLowerInvariant()}/index.json");
            using var document = await Find(index, token);
            if (document is null)
                return ([], null);

            // Even an old page can fail the source. Read every page and report the first error in index order.
            var pages = document.RootElement.GetProperty("items").EnumerateArray();
            var results = await Task.WhenAll(pages.Select(page => ReadPage(page, token)));
            foreach (var result in results)
            {
                if (result.Error is { } error)
                    return ([], $"{source}: {error}");
            }
            return (results.SelectMany(page => page.Versions), null);
        }
        catch (Exception error) when (IsReadableError(error, token))
        {
            return ([], $"{source}: {error.Message}");
        }
    }

    private async Task<(List<PublishedVersion> Versions, string? Error)> ReadPage(
        JsonElement page,
        CancellationToken token
    )
    {
        try
        {
            var versions = new List<PublishedVersion>();
            if (page.TryGetProperty("items", out var inline))
                Add(versions, inline);
            else
            {
                using var paged = await Get(new Uri(page.GetProperty("@id").GetString() ?? ""), token);
                Add(versions, paged.RootElement.GetProperty("items"));
            }
            return (versions, null);
        }
        catch (Exception error) when (IsReadableError(error, token))
        {
            return ([], error.Message);
        }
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
                return address;
            if (type.StartsWith("RegistrationsBaseUrl", StringComparison.Ordinal))
                found ??= address;
        }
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
        // HttpClient counts time in its connection queue against the timeout. Wait outside it, sharing
        // the slots for a server across package indexes and all their pages in this discovery.
        var slots = _requests.GetOrAdd(
            address.Authority,
            static _ => new SemaphoreSlim(ConnectionsPerServer, ConnectionsPerServer)
        );
        await slots.WaitAsync(token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var response = await _http.SendAsync(request, token);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();
            await using var content = await response.Content.ReadAsStreamAsync(token);
            return await JsonDocument.ParseAsync(content, cancellationToken: token);
        }
        finally
        {
            slots.Release();
        }
    }
}
