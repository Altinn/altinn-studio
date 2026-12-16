using System.Net;
using System.Text.Json;
using Altinn.Studio.Common.Domain;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2;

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
        new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }
    )
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly HttpMessageInvoker _http;
    private readonly ValueList<string> _sources;
    private readonly Dictionary<string, Task<string?>> _registrations = new(StringComparer.Ordinal);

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
        var versions = new Dictionary<NuGetVersion, PublishedVersion>();
        var unread = new List<string>();
        foreach (var source in _sources)
        {
            try
            {
                if (
                    !Uri.TryCreate(source, UriKind.Absolute, out var address)
                    || address.Scheme is not ("http" or "https")
                )
                    throw new NotSupportedException("it is not a source on the web");
                foreach (var version in await Versions(address, id, token))
                {
                    if (
                        !versions.TryAdd(version.Version, version)
                        && version.Listed
                        && !versions[version.Version].Listed
                    )
                        versions[version.Version] = version;
                }
            }
            catch (Exception error)
                when (error
                        is HttpRequestException
                            or JsonException
                            or NotSupportedException
                            or KeyNotFoundException
                            or InvalidOperationException
                            or UriFormatException
                    || (error is OperationCanceledException && !token.IsCancellationRequested)
                )
            {
                unread.Add($"{source}: {error.Message}");
            }
        }

        var package =
            versions.Count == 0 ? null : new PublishedPackage(id, [.. versions.Values.OrderBy(v => v.Version)]);
        return (package, [.. unread]);
    }

    private async Task<List<PublishedVersion>> Versions(Uri source, string id, CancellationToken token)
    {
        if (!_registrations.TryGetValue(source.AbsoluteUri, out var registration))
        {
            registration = Registration(source, token);
            _registrations.Add(source.AbsoluteUri, registration);
        }
        var registrations =
            await registration ?? throw new NotSupportedException("it does not say where its package versions are");

        // A source that does not have the package answers that there is nothing there.
        var index = new Uri($"{registrations.TrimEnd('/')}/{id.ToLowerInvariant()}/index.json");
        using var document = await Find(index, token);
        var versions = new List<PublishedVersion>();
        if (document is null)
            return versions;
        foreach (var page in document.RootElement.GetProperty("items").EnumerateArray())
        {
            if (page.TryGetProperty("items", out var inline))
            {
                Add(versions, inline);
                continue;
            }

            // A package with many versions has its pages in documents of their own.
            using var paged = await Get(new Uri(page.GetProperty("@id").GetString() ?? ""), token);
            Add(versions, paged.RootElement.GetProperty("items"));
        }
        return versions;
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
}
