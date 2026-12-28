#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Designer.Tests.Utils;

namespace Designer.Tests.Controllers.ResourceAdminController;

/// <summary>
/// Answers Designer's requests to data.norge.no with the responses recorded in _TestData/DataNorge, so that the tests
/// do not depend on the live service.
/// </summary>
internal sealed class DataNorgeHandler : HttpMessageHandler
{
    private static readonly Dictionary<string, string> s_responses = new(StringComparer.Ordinal)
    {
        ["/reference-data/eu/data-themes"] = "DataNorge/data-themes.json",
        ["/reference-data/los/themes-and-words"] = "DataNorge/themes-and-words.json",
        ["/reference-data/eu/eurovocs"] = "DataNorge/eurovocs.json",
    };

    public ConcurrentQueue<Uri> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        Uri uri = request.RequestUri!;
        Requests.Enqueue(uri);
        if (uri.Host != "data.norge.no" || !s_responses.TryGetValue(uri.AbsolutePath, out string? file))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        return Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    TestDataHelper.LoadTestDataFromFileAsString(file),
                    Encoding.UTF8,
                    "application/json"
                ),
            }
        );
    }
}
