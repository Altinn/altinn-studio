using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Altinn.Studio.AppDist;

/// <summary>
/// Retrieves app distribution layers from an OCI distribution registry.
/// </summary>
public sealed partial class OciRegistrySource : IAppDistSource
{
    public const string DefaultRepository = "ghcr.io/altinn/altinn-studio/app-dist";

    private const string OciManifestMediaType = "application/vnd.oci.image.manifest.v1+json";

    private readonly HttpClient _http;
    private readonly string _host;
    private readonly string _repository;
    private string? _token;

    public OciRegistrySource(HttpClient httpClient, string repository = DefaultRepository)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrEmpty(repository);
        var slash = repository.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == repository.Length - 1)
            throw new ArgumentException(
                $"expected <registry-host>/<repository>, got \"{repository}\"",
                nameof(repository)
            );
        _http = httpClient;
        _host = repository[..slash];
        _repository = repository[(slash + 1)..];
    }

    public async Task<IReadOnlyList<AppDistFileEntry>?> FetchLayer(
        string version,
        AppDistLayer layer,
        CancellationToken cancellationToken
    )
    {
        if (!TagPattern().IsMatch(version))
            throw new ArgumentException($"not a valid OCI tag: \"{version}\"");

        var layers = await GetLayers(version, LayerMediaType(layer), cancellationToken);
        if (layers is null)
            return null;

        var files = new List<AppDistFileEntry>();
        foreach (var ociLayer in layers)
        {
            using var blob = await DownloadBlob(ociLayer.Digest, cancellationToken);
            VerifyDigest(blob, ociLayer.Digest);
            blob.Position = 0;
            try
            {
                files.AddRange(ExtractTarGz(blob));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                throw new AppDistArtifactException(
                    $"{_repository}:{version}: layer {ociLayer.Digest} is not a valid tar+gzip archive",
                    ex
                );
            }
        }
        return files;
    }

    public async Task<IReadOnlyList<string>> ListVersions(CancellationToken cancellationToken)
    {
        var tags = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var url = $"https://{_host}/v2/{_repository}/tags/list";
        try
        {
            while (url is not null)
            {
                if (!visited.Add(url))
                    throw new AppDistSourceException($"{_host}/{_repository}: registry repeated tag list page {url}");
                var pageUrl = url;
                using var response = await Send(
                    () => new HttpRequestMessage(HttpMethod.Get, pageUrl),
                    cancellationToken
                );
                EnsureSuccess(response, "list tags");
                TagsResponse? page;
                try
                {
                    page = await response.Content.ReadFromJsonAsync<TagsResponse>(cancellationToken);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    throw new AppDistSourceException(
                        $"{_host}/{_repository}: registry returned an invalid tag list",
                        ex
                    );
                }
                if (page?.Tags is not null)
                    tags.AddRange(page.Tags);
                url = NextPageUrl(response);
            }
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            throw Unavailable(ex);
        }
        return tags.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static string LayerMediaType(AppDistLayer layer) =>
        layer switch
        {
            AppDistLayer.Content => "application/vnd.altinn.app-dist.content.v1.tar+gzip",
            AppDistLayer.Schemas => "application/vnd.altinn.app-dist.schemas.v1.tar+gzip",
            _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "unknown app-dist layer"),
        };

    private string? NextPageUrl(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var headers))
            return null;
        foreach (var link in headers.SelectMany(h => h.Split(',')))
        {
            var parts = link.Split(';');
            var target = parts[0].Trim();
            if (
                parts.Length < 2
                || !target.StartsWith('<', StringComparison.Ordinal)
                || !target.EndsWith('>', StringComparison.Ordinal)
            )
                continue;
            if (!parts.Skip(1).Any(p => p.Trim() is "rel=\"next\"" or "rel=next"))
                continue;
            return new Uri(new Uri($"https://{_host}"), target[1..^1]).ToString();
        }
        return null;
    }

    private async Task<List<OciLayer>?> GetLayers(string version, string mediaType, CancellationToken ct)
    {
        OciManifest? manifest;
        try
        {
            using var response = await Send(
                () =>
                {
                    var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        $"https://{_host}/v2/{_repository}/manifests/{version}"
                    );
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(OciManifestMediaType));
                    return request;
                },
                ct
            );
            if (response.StatusCode == HttpStatusCode.NotFound && await IsManifestUnknown(response, ct))
                return null;
            EnsureSuccess(response, $"fetch manifest {_repository}:{version}");
            try
            {
                manifest = await response.Content.ReadFromJsonAsync<OciManifest>(ct);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                throw new AppDistArtifactException($"{_repository}:{version}: manifest is not valid OCI JSON", ex);
            }
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            throw Unavailable(ex);
        }

        if (manifest?.Layers is null)
            throw new AppDistArtifactException($"{_repository}:{version}: manifest has no layers");

        var layers = manifest
            .Layers.Where(l => string.Equals(l.MediaType, mediaType, StringComparison.Ordinal))
            .ToList();
        if (layers.Count == 0)
            throw new AppDistArtifactException($"{_repository}:{version}: manifest has no {mediaType} layer");
        if (layers.Find(l => !DigestPattern().IsMatch(l.Digest)) is { } invalid)
            throw new AppDistArtifactException(
                $"{_repository}:{version}: unsupported digest \"{invalid.Digest}\" for {invalid.MediaType}"
            );
        return layers;
    }

    private async Task<MemoryStream> DownloadBlob(string digest, CancellationToken ct)
    {
        var blob = new MemoryStream();
        try
        {
            using var response = await Send(
                () => new HttpRequestMessage(HttpMethod.Get, $"https://{_host}/v2/{_repository}/blobs/{digest}"),
                ct
            );
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new AppDistArtifactException($"{_repository}: manifest references missing blob {digest}");
            EnsureSuccess(response, $"download blob {digest}");
            await response.Content.CopyToAsync(blob, ct);
            return blob;
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            await blob.DisposeAsync();
            throw Unavailable(ex);
        }
        catch
        {
            await blob.DisposeAsync();
            throw;
        }
    }

    private void VerifyDigest(MemoryStream blob, string digest)
    {
        var actual = Convert.ToHexStringLower(SHA256.HashData(blob.GetBuffer().AsSpan(0, (int)blob.Length)));
        var expected = digest["sha256:".Length..];
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new AppDistArtifactException($"{_repository}: blob {digest} digest mismatch (got sha256:{actual})");
    }

    private static List<AppDistFileEntry> ExtractTarGz(Stream archive)
    {
        var files = new List<AppDistFileEntry>();
        using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new TarReader(gzip);
        while (NextEntry(reader) is { } entry)
        {
            var isFile =
                entry.EntryType
                is TarEntryType.RegularFile
                    or TarEntryType.V7RegularFile
                    or TarEntryType.ContiguousFile;
            if (!isFile)
                continue;
            var path = NormalizeEntryPath(entry.Name);
            using var content = new MemoryStream();
            entry.DataStream?.CopyTo(content);
            files.Add(new AppDistFileEntry(path, content.ToArray()));
        }
        return files;
    }

    // From .NET 11 the tar reader refuses a PAX or GNU header of more than 1 MiB, and says so with an
    // InvalidOperationException, which is an archive that cannot be read as any other.
    private static TarEntry? NextEntry(TarReader reader)
    {
        try
        {
            return reader.GetNextEntry();
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    private static string NormalizeEntryPath(string name)
    {
        var path = name.Replace('\\', '/');
        if (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];
        var segments = path.Split('/');
        if (path.Length == 0 || path[0] == '/' || segments.Any(s => s is "" or "." or ".."))
            throw new AppDistArtifactException($"archive entry has an unsafe path: \"{name}\"");
        return path;
    }

    private async Task<HttpResponseMessage> Send(Func<HttpRequestMessage> request, CancellationToken ct)
    {
        var response = await SendWithToken(request(), ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
            return response;

        var challenge = response.Headers.WwwAuthenticate.FirstOrDefault(h =>
            string.Equals(h.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
        );
        response.Dispose();
        if (challenge?.Parameter is null)
            throw new AppDistSourceAccessDeniedException(
                $"{_host}: registry rejected the request without a bearer challenge",
                HttpStatusCode.Unauthorized
            );
        _token = await FetchToken(challenge.Parameter, ct);
        return await SendWithToken(request(), ct);
    }

    private async Task<HttpResponseMessage> SendWithToken(HttpRequestMessage request, CancellationToken ct)
    {
        if (_token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private async Task<string> FetchToken(string challengeParameter, CancellationToken ct)
    {
        var parameters = ParseChallenge(challengeParameter);
        if (!parameters.TryGetValue("realm", out var realm))
            throw new AppDistSourceException($"{_host}: bearer challenge has no realm");
        var query = new List<string>();
        if (parameters.TryGetValue("service", out var service))
            query.Add($"service={Uri.EscapeDataString(service)}");
        if (parameters.TryGetValue("scope", out var scope))
            query.Add($"scope={Uri.EscapeDataString(scope)}");
        var url = query.Count > 0 ? $"{realm}?{string.Join('&', query)}" : realm;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var tokenUrl))
            throw new AppDistSourceException($"{_host}: bearer challenge has an invalid realm");
        if (tokenUrl.Scheme != Uri.UriSchemeHttps)
            throw new AppDistSourceException($"{_host}: bearer challenge realm is not HTTPS");

        using var response = await _http.GetAsync(tokenUrl, ct);
        EnsureSuccess(response, "request bearer token");
        TokenResponse? token;
        try
        {
            token = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new AppDistSourceException($"{_host}: token endpoint returned invalid JSON", ex);
        }
        return token?.Token
            ?? token?.AccessToken
            ?? throw new AppDistSourceException($"{_host}: token endpoint returned no token");
    }

    private static Dictionary<string, string> ParseChallenge(string parameter)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parameter.Split(','))
        {
            var idx = part.IndexOf('=', StringComparison.Ordinal);
            if (idx <= 0)
                continue;
            var key = part[..idx].Trim();
            var value = part[(idx + 1)..].Trim().Trim('"');
            result[key] = value;
        }
        return result;
    }

    private void EnsureSuccess(HttpResponseMessage response, string operation)
    {
        if (response.IsSuccessStatusCode)
            return;

        var status = response.StatusCode;
        var message =
            $"{_host}/{_repository}: {operation} returned HTTP {(int)status} ({response.ReasonPhrase ?? status.ToString()})";
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new AppDistSourceAccessDeniedException(message, status);
        if (status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500)
            throw new AppDistSourceUnavailableException(message, status);
        throw new AppDistSourceException(message, status);
    }

    private static async Task<bool> IsManifestUnknown(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<OciErrorResponse>(ct);
            return error?.Errors?.Any(item =>
                string.Equals(item.Code, "MANIFEST_UNKNOWN", StringComparison.OrdinalIgnoreCase)
            )
                is true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return false;
        }
    }

    private AppDistSourceUnavailableException Unavailable(Exception ex) =>
        new($"{_host}/{_repository} is unavailable: {ex.Message}", ex);

    private static bool IsTransportFailure(Exception ex, CancellationToken ct) =>
        ex switch
        {
            HttpRequestException { StatusCode: null } => true,
            IOException => true,
            TaskCanceledException => !ct.IsCancellationRequested,
            _ => false,
        };

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}$")]
    private static partial Regex TagPattern();

    [GeneratedRegex("^sha256:[a-f0-9]{64}$")]
    private static partial Regex DigestPattern();

    internal sealed record TagsResponse(string? Name, IReadOnlyList<string>? Tags);

    internal sealed record TokenResponse(
        string? Token,
        [property: JsonPropertyName("access_token")] string? AccessToken
    );

    internal sealed record OciManifest(string? MediaType, string? ArtifactType, IReadOnlyList<OciLayer>? Layers);

    internal sealed record OciLayer(string MediaType, string Digest, long Size);

    internal sealed record OciErrorResponse(IReadOnlyList<OciError>? Errors);

    internal sealed record OciError(string? Code, string? Message);
}
