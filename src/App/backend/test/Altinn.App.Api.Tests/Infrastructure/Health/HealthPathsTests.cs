using System.Net;
using Altinn.App.Api.Tests.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Altinn.App.Api.Tests.Infrastructure.Health;

/// <summary>
/// The paths runtime version 9's contract names for the app's health checks, on an app host listening on a port.
/// </summary>
public sealed class HealthPathsTests : IDisposable
{
    private const string _platformHostName = "at22.altinn.cloud";
    private const string _localtestHostName = "local.altinn.cloud";

    private static readonly string[] _paths = ["/health/startup", "/health/ready", "/health/live", "/health"];

    private readonly string _runtimeDirectory = Directory.CreateTempSubdirectory("altinn-app-health-").FullName;

    public void Dispose() => Directory.Delete(_runtimeDirectory, recursive: true);

    [Fact]
    public async Task EveryPathPasses_WhenEveryFileIsProvisioned()
    {
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        await using WebApplication app = await Start(_platformHostName);
        using HttpClient client = ClientFor(app);

        Assert.Equal(_paths.Select(_ => HttpStatusCode.OK), await StatusOf(client, _paths));
    }

    /// <summary>
    /// The platform can write a file the libraries host after a deployed app has started. The app starts, and is not
    /// ready until the file is there: no traffic reaches an app that cannot verify a callback or call Maskinporten.
    /// Startup and liveness pass, so the runtime neither gives up on the app nor restarts it.
    /// </summary>
    [Fact]
    public async Task Ready_WaitsForEveryFile_WhenDeployed()
    {
        await using WebApplication app = await Start(_platformHostName);
        using HttpClient client = ClientFor(app);

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK, HttpStatusCode.OK],
            await StatusOf(client, _paths)
        );
        HealthReport report = await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync();
        string description = report.Entries["provisioned_secrets"].Description!;
        Assert.Contains("maskinporten-settings.json, app-codes.json", description, StringComparison.Ordinal);

        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusOf(client, "/health/ready"));

        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        Assert.Equal(HttpStatusCode.OK, await StatusOf(client, "/health/ready"));
    }

    /// <summary>
    /// Once the files are there, what the app reads from them follows: the libraries read them through a polling file
    /// provider, so the app needs no restart.
    /// </summary>
    [Fact]
    public async Task TheFilesThatAppear_AreWhatTheAppReads()
    {
        await using WebApplication app = await Start(_platformHostName);
        using HttpClient client = ClientFor(app);

        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory, "appeared-client");
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        Assert.Equal(HttpStatusCode.OK, await StatusOf(client, "/health/ready"));

        var maskinporten =
            app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Core.Features.Maskinporten.Models.MaskinportenSettings>>();
        string? clientId = null;
        for (var deadline = DateTime.UtcNow.AddSeconds(30); clientId is null && DateTime.UtcNow < deadline; )
        {
            try
            {
                clientId = maskinporten.CurrentValue.ClientId;
            }
            catch (Microsoft.Extensions.Options.OptionsValidationException)
            {
                await Task.Delay(100);
            }
        }
        Assert.Equal("appeared-client", clientId);
    }

    /// <summary>
    /// A local run waits for nothing: studioctl writes the app codes before it starts the app, and a Maskinporten
    /// client is the developer's to store.
    /// </summary>
    [Fact]
    public async Task Ready_DoesNotWait_InALocalRun()
    {
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        await using WebApplication app = await Start(_localtestHostName);
        using HttpClient client = ClientFor(app);

        Assert.Equal(_paths.Select(_ => HttpStatusCode.OK), await StatusOf(client, _paths));
    }

    /// <summary>
    /// The app's own health checks decide readiness, and keep deciding <c>/health</c>, but never liveness or startup:
    /// a dependency that fails takes the app out of traffic, and a restart would not mend it.
    /// </summary>
    [Fact]
    public async Task AnAppsOwnCheck_DecidesReadyAndHealth_NotStartupOrLive()
    {
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        await using WebApplication app = await Start(
            _platformHostName,
            services =>
                services
                    .AddHealthChecks()
                    .AddCheck("app_dependency", () => HealthCheckResult.Unhealthy("The dependency is down."))
        );
        using HttpClient client = ClientFor(app);

        Assert.Equal(
            [
                HttpStatusCode.OK,
                HttpStatusCode.ServiceUnavailable,
                HttpStatusCode.OK,
                HttpStatusCode.ServiceUnavailable,
            ],
            await StatusOf(client, _paths)
        );
    }

    /// <summary>
    /// <c>/health</c> runs the checks it ran before the three paths, so a deployed app waiting for a file still passes
    /// it.
    /// </summary>
    [Fact]
    public async Task Health_DoesNotWaitForTheFiles()
    {
        await using WebApplication app = await Start(_platformHostName);
        using HttpClient client = ClientFor(app);

        Assert.Equal(HttpStatusCode.OK, await StatusOf(client, "/health"));
    }

    private async Task<WebApplication> Start(
        string hostName,
        Action<IServiceCollection>? registerCustomAppServices = null
    )
    {
        RuntimeDirectoryTestEnvironment.WriteEnvironmentConfiguration(
            _runtimeDirectory,
            [new("GeneralSettings:HostName", hostName)]
        );
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Environment.ContentRootPath = TestData.GetApplicationDirectory("tdd", "contributer-restriction");
        WebApplication app = AppBuilder.Build(
            builder,
            configData:
            [
                .. RuntimeDirectoryTestEnvironment.VariablesFor(_runtimeDirectory),
                new("urls", "http://127.0.0.1:0"),
                new("GeneralSettings:DisableLocaltestValidation", "true"),
            ],
            registerCustomAppServices: registerCustomAppServices
        );
        await app.StartAsync();
        return app;
    }

    private static HttpClient ClientFor(WebApplication app) =>
        new()
        {
            BaseAddress = new Uri(
                app.Services.GetRequiredService<IServer>()
                    .Features.GetRequiredFeature<IServerAddressesFeature>()
                    .Addresses.Single()
            ),
        };

    private static async Task<HttpStatusCode[]> StatusOf(HttpClient client, string[] paths)
    {
        var statuses = new HttpStatusCode[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            statuses[i] = await StatusOf(client, paths[i]);
        }

        return statuses;
    }

    private static async Task<HttpStatusCode> StatusOf(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        return response.StatusCode;
    }
}
