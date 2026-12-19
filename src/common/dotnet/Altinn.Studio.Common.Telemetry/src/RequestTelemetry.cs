using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Altinn.Studio.Common.Telemetry;

/// <summary>
/// What the shared setup does with each request, as the first middleware in the pipeline: it leaves probes and the
/// requests the service excludes out of traces, probes out of the request metrics, redacts the values in the query, and
/// lets the service enrich the request's span. ASP.NET Core starts the span before any middleware runs, and ends it after the last one has.
/// </summary>
internal sealed class RequestTelemetry(AltinnStudioOpenTelemetryOptions options) : IStartupFilter
{
    private const string ProbePathPrefix = "/health";
    private const string UrlQueryAttribute = "url.query";
    private const string RedactedValue = "Redacted";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use(InvokeAsync);
            next(app);
        };

    internal static bool IsProbe(HttpRequest request) =>
        request.Path.StartsWithSegments(ProbePathPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The query with every value redacted and the names kept, as in <c>q=Redacted&amp;flag</c>.
    /// </summary>
    internal static string RedactedQuery(string query)
    {
        string[] parameters = query.Split('&');
        for (int i = 0; i < parameters.Length; i++)
        {
            int equals = parameters[i].IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                parameters[i] = string.Concat(parameters[i].AsSpan(0, equals + 1), RedactedValue);
            }
        }
        return string.Join('&', parameters);
    }

    // ASP.NET Core redacts only the values the semantic conventions name, such as sig. Telemetry carries no query
    // values, since they can identify a person or carry a secret.
    private static void RedactQueryValues(Activity span)
    {
        if (span.GetTagItem(UrlQueryAttribute) is string { Length: > 0 } query)
        {
            span.SetTag(UrlQueryAttribute, RedactedQuery(query));
        }
    }

    private async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        bool probe = IsProbe(context.Request);
        if (probe && context.Features.Get<IHttpMetricsTagsFeature>() is { } metrics)
        {
            metrics.MetricsDisabled = true;
        }

        Activity? span = context.Features.Get<IHttpActivityFeature>()?.Activity;
        if (span is null || !span.IsAllDataRequested)
        {
            await next(context);
            return;
        }

        if (probe || options.ExcludeRequestFromTraces?.Invoke(context.Request) == true)
        {
            // Neither ASP.NET Core nor the processors and exporters do anything more with a span that doesn't request
            // its data, and the sampler drops the spans under one that isn't recorded.
            span.IsAllDataRequested = false;
            span.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            await next(context);
            return;
        }

        RedactQueryValues(span);

        if (options.EnrichRequestSpan is not { } enrich)
        {
            await next(context);
            return;
        }

        try
        {
            await next(context);
        }
        finally
        {
            enrich(span, context);
        }
    }
}
