using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTelemetry;

namespace Altinn.Studio.Designer.Telemetry;

/// <summary>
/// Keeps URL paths that carry a secret, such as a Slack webhook's, out of client spans.
/// The HTTP client instrumentation only redacts query strings.
/// </summary>
internal static class SecretUrlPath
{
    private const string HttpClientSource = "System.Net.Http";
    private const string RedactedPath = "/REDACTED";

    private static readonly AsyncLocal<bool> s_sending = new();

    /// <summary>
    /// Sends a request whose URL path is a secret, and records its URL with the path redacted.
    /// </summary>
    public static async Task<HttpResponseMessage> SendWithSecretUrlPathAsync(
        this HttpClient httpClient,
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        // Set in this method's own execution context, so that only this request sees it.
        s_sending.Value = true;
        return await httpClient.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Redacts the URL path of client spans sent with <see cref="SendWithSecretUrlPathAsync" />. It runs when the span
    /// ends, since the HTTP client sets the URL after the span starts, and before the exporters, which come last.
    /// </summary>
    internal sealed class Processor : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            if (
                s_sending.Value
                && data.Kind == ActivityKind.Client
                && data.Source.Name == HttpClientSource
                && data.GetTagItem(ServiceTelemetry.Attributes.UrlFull) is string url
                && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            )
            {
                data.SetTag(
                    ServiceTelemetry.Attributes.UrlFull,
                    uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + RedactedPath
                );
            }
        }
    }
}
