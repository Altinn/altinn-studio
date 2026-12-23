using Altinn.App.Core.Features;
using Microsoft.AspNetCore.Http.Features;

namespace Altinn.App.Api.Infrastructure.Middleware;

internal sealed class RequestSpanSummaryMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var activity = context.Features.Get<IHttpActivityFeature>()?.Activity;
        // The shared telemetry setup's middleware runs first and leaves probes unrecorded.
        if (activity is not { IsAllDataRequested: true })
        {
            await next(context);
            return;
        }

        var summary = RequestSpanSummary.Start(activity);
        Exception? failure = null;
        try
        {
            await next(context);
        }
        catch (Exception ex)
            when (ex is not BadHttpRequestException { StatusCode: < 500 }
                && !(ex is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
            )
        {
            failure = ex;
            throw;
        }
        finally
        {
            summary.Complete(activity, context.Response.StatusCode, failure);
        }
    }
}
