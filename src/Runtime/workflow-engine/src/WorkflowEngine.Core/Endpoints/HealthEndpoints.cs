using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WorkflowEngine.Core.Endpoints;

internal static class HealthEndpoints
{
    public static WebApplication MapHealthEndpoints(this WebApplication app)
    {
        // The probes, on the paths every service answers them on. The shared telemetry setup keeps them out of traces
        // and request metrics.
        MapHealthChecks(app.MapGroup("/health"));

        // The same checks on the paths that studioctl 0.1.0-preview.37 and earlier probe: studioctl runs the engine build
        // deployed to tt02, whatever its own version. Remove them once those versions are unsupported. The telemetry
        // setup leaves them out of traces.
        MapHealthChecks(app.MapGroup("/api/v1/health").DisableHttpMetrics());

        return app;
    }

    private static void MapHealthChecks(RouteGroupBuilder group)
    {
        group.ExcludeFromDescription();

        // Liveness: answers while the process runs, and runs no checks
        group.MapGet("/live", () => Results.Ok(new { status = "alive" }));

        // Readiness: whether the engine can take work, from the checks tagged ready
        group.MapHealthChecks(
            "/ready",
            new HealthCheckOptions
            {
                Predicate = check => check.Tags.Contains("ready"),
                ResponseWriter = HealthResponseJsonWriter,
            }
        );

        // Every check
        group.MapHealthChecks("", new HealthCheckOptions { ResponseWriter = HealthResponseJsonWriter });
    }

    private static async Task HealthResponseJsonWriter(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";

        var response = new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description,
                data = entry.Value.Data,
            }),
        };

        await context.Response.WriteAsJsonAsync(response, context.RequestAborted);
    }
}
