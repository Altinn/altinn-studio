using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.EnvTopology;
using Altinn.Studio.StudioctlServer.Discovery;
using Altinn.Studio.StudioctlServer.HostBridge;
using Altinn.Studio.StudioctlServer.Platform;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static class Endpoints
{
    public static RouteGroupBuilder MapStudioctlEndpoints(this RouteGroupBuilder api)
    {
        var studioctl = api.MapGroup("/studioctl");
        studioctl.MapGet("/status", GetStatus);
        studioctl.MapPost("/apps", RegisterApp);
        studioctl.MapDelete("/apps", UnregisterApp);
        studioctl.MapPost("/shutdown", Shutdown);
        studioctl.MapPost("/apps/upgrades", RunUpgrade);
        studioctl.MapPost("/apps/upgrades/preview", PreviewUpgrade);
        studioctl.MapPost("/apps/acceptance", AcceptLocalRun);
        return studioctl;
    }

    private static IResult GetStatus(
        AppRegistry registry,
        HostBridgeState hostBridgeState,
        IConfiguration configuration,
        BoundTopologyOptions boundTopologyOptions
    )
    {
        return Results.Ok(
            new StatusResponse(
                "ok",
                Environment.ProcessId,
                Environment.Version.ToString(),
                StudioctlUserAgent.Version,
                EnvironmentValues.IsTruthy(Environment.GetEnvironmentVariable("STUDIOCTL_INTERNAL_DEV")),
                Environment.GetEnvironmentVariable("Studioctl__Path") ?? "",
                configuration["Localtest:Url"] ?? "",
                boundTopologyOptions.BaseConfigPath ?? "",
                boundTopologyOptions.ConfigPath ?? "",
                new HostBridgeStatusResponse(hostBridgeState.Enabled, hostBridgeState.IsConnected, hostBridgeState.Url),
                [
                    .. registry
                        .GetAll()
                        .Select(app => new DiscoveredAppResponse(
                            app.AppId,
                            app.BaseUri.ToString(),
                            app.Source,
                            app.ProcessId,
                            app.Description,
                            app.ContainerId,
                            app.Name,
                            app.HostPort
                        )),
                ]
            )
        );
    }

    private static async Task<IResult> RegisterApp(
        RegisterApp registerApp,
        RegisterAppRequest? request,
        CancellationToken cancellationToken
    )
    {
        if (request is null)
            return Results.BadRequest(new CommandResponse("request body is required"));

        var result = await registerApp.Handle(
            new RegisterAppCommand(
                request.AppId,
                request.ProcessId,
                TimeSpan.FromSeconds(request.TimeoutSeconds),
                request.ContainerId,
                request.HostPort
            ),
            cancellationToken
        );

        return result.Kind switch
        {
            RegisterAppResultKind.Registered when result.BaseUri is { } baseUri => Results.Accepted(
                value: new RegisterAppResponse(result.Message, baseUri.ToString())
            ),
            RegisterAppResultKind.InvalidRequest => Results.BadRequest(new CommandResponse(result.Message)),
            RegisterAppResultKind.NotFound => Results.NotFound(new CommandResponse(result.Message)),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private static IResult UnregisterApp(UnregisterApp unregisterApp, string? appId)
    {
        var result = unregisterApp.Handle(appId);
        return result.Kind switch
        {
            UnregisterAppResultKind.Unregistered => Results.Accepted(value: new CommandResponse(result.Message)),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private static IResult Shutdown(IHostApplicationLifetime lifetime)
    {
        lifetime.StopApplication();
        return Results.Accepted(value: new CommandResponse("shutdown requested"));
    }

    // Older servers must reject a preview instead of silently ignoring a new flag and applying it.
    internal static Task<IResult> PreviewUpgrade(
        AppUpgradeService upgrades,
        AppUpgradeRequest? request,
        CancellationToken cancellationToken,
        [FromHeader(Name = "Accept")] string? accept = null
    ) =>
        RunUpgrade(
            upgrades,
            request is null ? null : request with { DryRun = true, IncludeReport = true },
            cancellationToken,
            accept
        );

    internal static async Task<IResult> RunUpgrade(
        AppUpgradeService upgrades,
        AppUpgradeRequest? request,
        CancellationToken cancellationToken,
        [FromHeader(Name = "Accept")] string? accept = null
    )
    {
        if (request is null)
            return Results.BadRequest(new CommandResponse("request body is required"));

        if (accept == "application/x-ndjson")
            return Results.Stream(
                stream => StreamUpgrade(stream, upgrades, request, cancellationToken),
                contentType: "application/x-ndjson"
            );

        var result = await upgrades.RunAsync(request, cancellationToken);
        if (!result.IsValid)
            return Results.BadRequest(new CommandResponse(result.Message));

        return Results.Ok(ToUpgradeResponse(result));
    }

    private static UpgradeResponse ToUpgradeResponse(AppUpgradeResult result) =>
        new(result.Message, result.ExitCode, result.Error, [.. ProjectSteps(result)], result.Report);

    // The engine reports from concurrent migrations under a lock. Only the reader waits for the client.
    private static async Task StreamUpgrade(
        Stream stream,
        AppUpgradeService upgrades,
        AppUpgradeRequest request,
        CancellationToken token
    )
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var events = Channel.CreateUnbounded<UpgradeProgress>(new UnboundedChannelOptions { SingleReader = true });
        await using var writer = new StreamWriter(stream, leaveOpen: true);
        var sending = SendProgress();
        AppUpgradeResult result;
        try
        {
            result = await upgrades.RunAsync(request, stop.Token, progress => events.Writer.TryWrite(progress));
        }
        finally
        {
            events.Writer.Complete();
            await sending;
        }

        if (result.IsValid)
            await Write(new { result = ToUpgradeResponse(result) });
        else
            await Write(new { error = result.Message });

        async Task SendProgress()
        {
            try
            {
                await foreach (var update in events.Reader.ReadAllAsync(token))
                {
                    var step = update.Step is null or { Status: StepStatus.Blocked, Findings.Count: 0 }
                        ? null
                        : ToStepResponse(update.Step);
                    var progress = new
                    {
                        update.Id,
                        update.Name,
                        State = update.State.ToString(),
                        Step = step,
                    };
                    await Write(new { progress });
                }
            }
            catch
            {
                await stop.CancelAsync();
                throw;
            }
        }

        async Task Write<T>(T value)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(value, JsonSerializerOptions.Web).AsMemory(), token);
            await writer.FlushAsync(token);
        }
    }

    internal static IResult AcceptLocalRun(LocalRunAcceptance acceptance, AcceptLocalRunRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.AppRoot))
            return Results.BadRequest(new CommandResponse("appRoot is required"));
        if (!Directory.Exists(request.AppRoot))
            return Results.BadRequest(new CommandResponse($"{request.AppRoot} is not a directory"));

        return Results.Ok(
            acceptance.Decide(request.AppRoot, request.RuntimeVersion) switch
            {
                LocalRunDecision.OnRuntimeVersion on => new AcceptLocalRunResponse(
                    "onRuntimeVersion",
                    on.RuntimeVersion,
                    ToResponse(on.Release),
                    ToResponse(on.DefaultDockerfile)
                ),
                LocalRunDecision.WithoutRuntimeVersion without => new AcceptLocalRunResponse(
                    "withoutRuntimeVersion",
                    null,
                    ToResponse(without.Release)
                ),
                LocalRunDecision.Refused refused => new AcceptLocalRunResponse(
                    "refused",
                    null,
                    ToResponse(refused.Release)
                ),
                _ => throw new InvalidOperationException("A local run gets a setup or is refused."),
            }
        );
    }

    private static ReleaseRefusalResponse? ToResponse(ReleaseRefusal? refusal) =>
        refusal is null ? null : new ReleaseRefusalResponse(refusal.Reason, refusal.Details);

    private static DefaultDockerfileResponse? ToResponse(BaseImageLine? line)
    {
        if (line is null)
            return null;
        return StudioDockerfiles.Default(line) is { } files
            ? new DefaultDockerfileResponse(line.Name, files.Dockerfile.Content.Value, files.Dockerignore.Content.Value)
            : new DefaultDockerfileResponse(line.Name, null, null);
    }

    internal static IEnumerable<UpgradeStepResponse> ProjectSteps(AppUpgradeResult result)
    {
        if (result.Steps.Count == 0)
            yield break;
        foreach (var step in ProjectSteps(result.Steps))
            yield return step;
        if (result.StagingStep is { Findings: [{ Kind: not FindingKind.Failed }] } staging)
            yield return ToStepResponse(staging);
    }

    internal static IEnumerable<UpgradeStepResponse> ProjectSteps(IReadOnlyList<UpgradeStep> steps)
    {
        foreach (var step in steps)
        {
            if (step.Status == StepStatus.Blocked && step.Findings.Count == 0)
                continue;
            yield return ToStepResponse(step);
        }
    }

    internal static UpgradeStepResponse ToStepResponse(UpgradeStep step)
    {
        if (step.Findings.Count > 0)
            return new(step.Name, [.. step.Findings.Select(UpgradeMessageResponse.From)]);

        var message =
            step.ChangedFiles.Count > 0
                ? new UpgradeMessageResponse($"Updated {step.ChangedFiles.Count} file(s)", "OK")
                : new UpgradeMessageResponse(step.CleanMessage, "SKIP");
        return new(step.Name, [message]);
    }

    private sealed record StatusResponse(
        string Status,
        int ProcessId,
        string DotnetVersion,
        string StudioctlServerVersion,
        bool InternalDev,
        string StudioctlPath,
        string LocaltestUrl,
        string BoundTopologyBaseConfigPath,
        string BoundTopologyConfigPath,
        HostBridgeStatusResponse HostBridge,
        IReadOnlyList<DiscoveredAppResponse> Apps
    );

    private sealed record HostBridgeStatusResponse(bool Enabled, bool Connected, string? Url);

    private sealed record RegisterAppRequest(
        string AppId,
        int? ProcessId,
        int TimeoutSeconds,
        string? ContainerId,
        int? HostPort
    );

    private sealed record RegisterAppResponse(string Message, string BaseUrl);

    private sealed record DiscoveredAppResponse(
        string AppId,
        string BaseUrl,
        string Source,
        int? ProcessId,
        string Description,
        string? ContainerId,
        string? Name,
        int? HostPort
    );

    private sealed record CommandResponse(string Message);

    /// <param name="AppRoot">The folder with <c>App/</c> in it.</param>
    /// <param name="RuntimeVersion">
    /// The runtime version of the app's library that the developer names with <c>--runtime-version</c>, or <c>null</c>.
    /// </param>
    internal sealed record AcceptLocalRunRequest(string AppRoot, int? RuntimeVersion = null);

    /// <param name="Setup">
    /// <c>onRuntimeVersion</c>, <c>withoutRuntimeVersion</c>, or <c>refused</c> when the app gets no setup.
    /// </param>
    /// <param name="RuntimeVersion">The runtime version, when the setup is <c>onRuntimeVersion</c>.</param>
    /// <param name="Release">
    /// What would refuse a release of the app, or <c>null</c> when nothing would. For a refused setup, it is why.
    /// </param>
    /// <param name="DefaultDockerfile">
    /// Studio's default Dockerfile, which a release of the app is built with, or <c>null</c> when a release is built
    /// with the app's own Dockerfile or is refused.
    /// </param>
    private sealed record AcceptLocalRunResponse(
        string Setup,
        int? RuntimeVersion,
        ReleaseRefusalResponse? Release,
        DefaultDockerfileResponse? DefaultDockerfile = null
    );

    /// <param name="Line">The line of base images, such as <c>9-11.0</c>.</param>
    /// <param name="Dockerfile">The Dockerfile, or <c>null</c> when this studioctl is built without the line's.</param>
    /// <param name="Dockerignore">The Dockerfile's own ignore file, or <c>null</c> as for the Dockerfile.</param>
    private sealed record DefaultDockerfileResponse(string Line, string? Dockerfile, string? Dockerignore);

    private sealed record ReleaseRefusalResponse(string Reason, IReadOnlyList<string> Details);

    private sealed record UpgradeResponse(
        string Message,
        int ExitCode,
        string Error,
        IReadOnlyList<UpgradeStepResponse> Steps,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AppUpgradeReport? Report
    );

    internal sealed record UpgradeStepResponse(string Name, IReadOnlyList<UpgradeMessageResponse> Messages);
}
