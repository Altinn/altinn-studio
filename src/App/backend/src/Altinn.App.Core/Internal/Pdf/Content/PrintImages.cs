using System.Net;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Fetches the images that the app's layouts and texts refer to. One that cannot be fetched stops the PDF, since it would
/// be stored without it.
/// </summary>
internal sealed class PrintImages(
    IWebHostEnvironment environment,
    IHttpClientFactory httpClients,
    IOptions<GeneralSettings> settings,
    HybridCache cache
)
{
    /// <summary>Long enough for a slow server, and well within the time that the workflow engine gives the PDF.</summary>
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    /// <summary>Far more than an image in an app needs, and little enough for the app's memory.</summary>
    private const int MostBytes = 10 * 1024 * 1024;

    private const string CacheTag = "pdf-image";

    private static readonly HybridCacheEntryOptions _cacheOptions = new() { Expiration = TimeSpan.FromHours(1) };

    /// <param name="address">
    /// A web address, a path in the app's wwwroot folder or in another app's, or a data address, which has the image in it.
    /// </param>
    /// <param name="appId">The app's ID, which paths in the app start with in the browser.</param>
    /// <param name="name">What a failure calls the image, when its address tells what the user has answered.</param>
    public async Task<byte[]> Fetch(string address, string appId, string? name = null)
    {
        if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return ReadData(address);
        }

        if (GetUrl(address, appId) is not { } url)
        {
            return await ReadFile(address, appId, name ?? address);
        }

        try
        {
            return await cache.GetOrCreateAsync(
                $"pdf-image:{url}",
                async cancellationToken => await Download(url, cancellationToken),
                _cacheOptions,
                tags: [CacheTag]
            );
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            // Never for good, since nobody can tell whether another server's refusal will last
            throw new PdfGenerationException($"The image at {name ?? address} could not be fetched.", exception);
        }
    }

    /// <summary>Has every image fetched again the next time, since one of them was damaged.</summary>
    public async Task Forget() => await cache.RemoveByTagAsync(CacheTag);

    /// <summary>The web address, or null when the address is a path in the app itself.</summary>
    private Uri? GetUrl(string address, string appId)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? url) && url.Scheme is "http" or "https")
        {
            return url;
        }

        // Owners share pictures between their apps, which all have the same host
        bool isInOtherApp =
            address.StartsWith($"/{appId.Split('/')[0]}/", StringComparison.OrdinalIgnoreCase)
            && !address.StartsWith($"/{appId}/", StringComparison.OrdinalIgnoreCase);
        return isInOtherApp
            ? new Uri(new Uri(settings.Value.FormattedExternalAppBaseUrl(new AppIdentifier(appId))), address)
            : null;
    }

    private async Task<byte[]> Download(Uri url, CancellationToken cancellationToken, bool isRedirected = false)
    {
        using HttpClient client = httpClients.CreateClient(nameof(PrintImages));
        client.Timeout = _timeout;
        client.MaxResponseContentBufferSize = MostBytes;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // Map servers refuse requests that do not say what they come from
        request.Headers.UserAgent.ParseAdd("pdf-images/1.0");
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        // .NET follows every redirect except one from https to http, which some map servers send by mistake
        if (
            !isRedirected
            && response.StatusCode
                is HttpStatusCode.MovedPermanently
                    or HttpStatusCode.Found
                    or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect
                    or HttpStatusCode.PermanentRedirect
            && response.Headers.Location is { IsAbsoluteUri: true, Scheme: "http", IsDefaultPort: true } redirect
        )
        {
            var secure = new UriBuilder(redirect) { Scheme = "https", Port = -1 };
            return await Download(secure.Uri, cancellationToken, isRedirected: true);
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private static byte[] ReadData(string address)
    {
        int start = address.IndexOf(',', StringComparison.Ordinal) + 1;
        string data = Uri.UnescapeDataString(address[start..]);
        try
        {
            return address[..start].EndsWith(";base64,", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(data)
                : Encoding.UTF8.GetBytes(data);
        }
        catch (FormatException exception)
        {
            throw new PdfGenerationException("The app has an image with a data address that is not valid.", exception)
            {
                IsPermanent = true,
            };
        }
    }

    private async Task<byte[]> ReadFile(string address, string appId, string name)
    {
        // Apps change what is after the ? to get a new version of an image past the browser's cache
        string path = Uri.UnescapeDataString(address.Split('?', '#')[0]).TrimStart('/');
        foreach (string prefix in new[] { "wwwroot/", $"{appId}/" })
        {
            path = path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path[prefix.Length..] : path;
        }

        IFileInfo file = environment.WebRootFileProvider.GetFileInfo(path);
        if (!file.Exists)
        {
            throw new PdfGenerationException($"The app does not have the image {name}.") { IsPermanent = true };
        }

        await using Stream stream = file.CreateReadStream();
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }
}
