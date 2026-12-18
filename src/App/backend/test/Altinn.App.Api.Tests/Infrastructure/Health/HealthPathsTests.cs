using System.Net;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Internal.ProvisionedSecrets;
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
        await ReadyTurns(client, HttpStatusCode.OK);
    }

    /// <summary>
    /// A file that is there is not enough: readiness holds each file to the rule its startup check holds it to, so
    /// an app with credentials or codes it cannot use takes no traffic, and says what is wrong without the values. A
    /// file that is mended turns the app ready, and one that turns unusable turns it not ready, without a restart.
    /// </summary>
    [Fact]
    public async Task Ready_WaitsForUsableFiles_WhenDeployed()
    {
        await using WebApplication app = await Start(_platformHostName);
        using HttpClient client = ClientFor(app);
        string maskinporten = PathOf(ProvisionedSecretFiles.Maskinporten);
        string appCodes = PathOf(ProvisionedSecretFiles.AppCodes);

        await File.WriteAllTextAsync(
            maskinporten,
            """{ "MaskinportenSettings": { "ClientId": "incomplete-client" } }"""
        );
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        string description = await ReadyTurnsNotReady(app, client, "maskinporten-settings.json");
        Assert.Contains("cannot use maskinporten-settings.json", description, StringComparison.Ordinal);
        Assert.Contains("Authority", description, StringComparison.Ordinal);
        Assert.DoesNotContain("incomplete-client", description, StringComparison.Ordinal);
        Assert.DoesNotContain("app-codes.json", description, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await StatusOf(client, "/health/live"));

        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        await ReadyTurns(client, HttpStatusCode.OK);

        const string shortCode = "too-short";
        await File.WriteAllTextAsync(
            appCodes,
            $$"""
            {
              "AppCodes": {
                "WorkflowEngineCallback": [
                  { "Id": "short", "Code": "{{shortCode}}", "ExpiresAt": "2999-01-01T00:00:00Z" }
                ]
              }
            }
            """
        );
        description = await ReadyTurnsNotReady(app, client, "app-codes.json");
        Assert.Contains("shorter than 16 bytes", description, StringComparison.Ordinal);
        Assert.DoesNotContain(shortCode, description, StringComparison.Ordinal);
        Assert.DoesNotContain("maskinporten-settings.json", description, StringComparison.Ordinal);

        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        await ReadyTurns(client, HttpStatusCode.OK);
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
        await ReadyTurns(client, HttpStatusCode.OK);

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
    /// An app's own health check reaches a probe only when the app tags it: <c>ready</c> takes the app out of traffic
    /// while the check fails, <c>live</c> restarts it. Untagged, it decides only <c>/health</c>, as an app that
    /// checks its dependencies for diagnostics wants. No check of the app's decides startup.
    /// </summary>
    [Theory]
    [InlineData(null, HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData("ready", HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)]
    [InlineData("live", HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable)]
    public async Task AnAppsOwnCheck_ReachesAProbe_OnlyWhenTagged(
        string? tag,
        HttpStatusCode ready,
        HttpStatusCode live
    )
    {
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        await using WebApplication app = await Start(
            _platformHostName,
            services =>
                services
                    .AddHealthChecks()
                    .AddCheck(
                        "app_dependency",
                        () => HealthCheckResult.Unhealthy("The dependency is down."),
                        tags: tag is null ? [] : [tag]
                    )
        );
        using HttpClient client = ClientFor(app);

        Assert.Equal(
            [HttpStatusCode.OK, ready, live, HttpStatusCode.ServiceUnavailable],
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

    /// <summary>
    /// An app that sets up its own pipeline instead of <c>UseAltinnAppCommonConfiguration</c> answers the three paths
    /// all the same, ahead of its own routes such as <c>{org}/{app}</c>. Its own <c>/health</c> stays its own, and
    /// runs every check, the libraries' too.
    /// </summary>
    [Fact]
    public async Task EveryPath_IsAnswered_WithTheAppsOwnPipeline()
    {
        await using WebApplication app = await Start(
            _platformHostName,
            configurePipeline: app =>
            {
                app.UseHealthChecks("/health");
                app.MapControllers();
            }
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

        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        await ReadyTurns(client, HttpStatusCode.OK);
        Assert.Equal(_paths.Select(_ => HttpStatusCode.OK), await StatusOf(client, _paths));
    }

    private async Task<WebApplication> Start(
        string hostName,
        Action<IServiceCollection>? registerCustomAppServices = null,
        Action<WebApplication>? configurePipeline = null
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
            registerCustomAppServices: registerCustomAppServices,
            configurePipeline: configurePipeline
        );
        await app.StartAsync();
        return app;
    }

    private string PathOf(ProvisionedSecretFile file) =>
        Path.Join(RuntimeDirectoryTestEnvironment.ProvisionedSecretsOf(_runtimeDirectory), file.FileName);

    /// <summary>
    /// Waits for <c>/health/ready</c> to answer <paramref name="status"/>. The libraries poll the files, so a change
    /// reaches the app within seconds rather than at once.
    /// </summary>
    private static async Task ReadyTurns(HttpClient client, HttpStatusCode status)
    {
        HttpStatusCode last = await StatusOf(client, "/health/ready");
        for (var deadline = DateTime.UtcNow.AddSeconds(30); last != status && DateTime.UtcNow < deadline; )
        {
            await Task.Delay(100);
            last = await StatusOf(client, "/health/ready");
        }

        Assert.Equal(status, last);
    }

    /// <summary>
    /// Waits for the app to be not ready because of <paramref name="fileName"/> and no other file, and returns why.
    /// </summary>
    private static async Task<string> ReadyTurnsNotReady(WebApplication app, HttpClient client, string fileName)
    {
        var health = app.Services.GetRequiredService<HealthCheckService>();
        string? description = null;
        for (var deadline = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < deadline; await Task.Delay(100))
        {
            HealthReport report = await health.CheckHealthAsync();
            description = report.Entries["provisioned_secrets"].Description;
            if (
                description is not null
                && ProvisionedSecretFiles.All.All(file =>
                    description.Contains(file.FileName, StringComparison.Ordinal) == (file.FileName == fileName)
                )
                && description.Contains($"cannot use {fileName}", StringComparison.Ordinal)
            )
            {
                break;
            }
        }

        Assert.NotNull(description);
        Assert.Contains($"cannot use {fileName}", description, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusOf(client, "/health/ready"));
        return description;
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
