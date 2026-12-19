using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WorkflowEngine.Core.Endpoints;

internal static class HealthEndpoints
{
    public static WebApplication MapHealthEndpoints(this WebApplication app)
    {
        // Probes are not traffic: kept out of the HTTP request metrics here, and out of traces by the telemetry setup
        var group = app.MapGroup("/api/v1/health")
            .WithTags("Health checks")
            .ExcludeFromDescription()
            .DisableHttpMetrics();

        // Liveness probe - always returns 200 if the process is running
        group.MapGet("/live", () => Results.Ok(new { status = "alive" }));

        // Readiness probe - checks if the engine is ready to accept work
        group.MapHealthChecks(
            "/ready",
            new HealthCheckOptions
            {
                Predicate = check => check.Tags.Contains("ready"),
                ResponseWriter = HealthResponseJsonWriter,
            }
        );

        // Aggregate health endpoint - runs all registered health checks
        group.MapHealthChecks("", new HealthCheckOptions { ResponseWriter = HealthResponseJsonWriter });

        // Forward /health to /api/v1/health for convenience
        RedirectVersionlessEndpoints(app);

        return app;
    }

    private static void RedirectVersionlessEndpoints(WebApplication app)
    {
        // The shared telemetry setup keeps these out of traces and request metrics.
        var group = app.MapGroup("/health").ExcludeFromDescription();
        group.MapGet("", () => Results.Redirect("/api/v1/health", permanent: true));
        group.MapGet("/live", () => Results.Redirect("/api/v1/health", permanent: true));
        group.MapGet("/ready", () => Results.Redirect("/api/v1/health", permanent: true));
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
