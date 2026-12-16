using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.EnvTopology;
using Altinn.Studio.StudioctlServer.Discovery;
using Altinn.Studio.StudioctlServer.HostBridge;
using Altinn.Studio.StudioctlServer.Platform;
using LegacyStep = Altinn.Studio.Cli.Upgrade.UpgradeStep;
using V2Step = Altinn.Studio.Cli.UpgradeV2.UpgradeStep;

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

    internal static async Task<IResult> RunUpgrade(
        AppUpgradeService upgrades,
        AppUpgradeRequest? request,
        CancellationToken cancellationToken
    )
    {
        if (request is null)
            return Results.BadRequest(new CommandResponse("request body is required"));

        var result = await upgrades.RunAsync(request, cancellationToken);
        if (!result.IsValid)
            return Results.BadRequest(new CommandResponse(result.Message));

        return Results.Ok(
            new UpgradeResponse(result.Message, result.ExitCode, result.Output, result.Error, [.. ProjectSteps(result)])
        );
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

    internal static IEnumerable<UpgradeStepResponse> ProjectSteps(IReadOnlyList<V2Step> steps)
    {
        foreach (var step in steps)
        {
            if (step.Status == StepStatus.Blocked && step.Findings.Count == 0)
                continue;
            yield return ToStepResponse(step);
        }
    }

    // Legacy overload kept for the old engine's tests until the old engine is removed.
    internal static IEnumerable<UpgradeStepResponse> ProjectSteps(
        IReadOnlyList<LegacyStep> steps,
        CheckoutPaths? paths = null
    )
    {
        foreach (var step in steps)
        {
            if (step.OmitWhenEmpty && step.Findings.Count == 0)
                continue;
            yield return ToStepResponse(step, paths);
        }
    }

    internal static UpgradeStepResponse ToStepResponse(V2Step step)
    {
        if (step.Findings.Count > 0)
            return new(step.Name, [.. step.Findings.Select(ToMessageResponse)]);

        var message =
            step.ChangedFiles.Count > 0
                ? new UpgradeMessageResponse($"Updated {step.ChangedFiles.Count} file(s)", "OK")
                : new UpgradeMessageResponse(step.CleanMessage, "SKIP");
        return new(step.Name, [message]);
    }

    internal static UpgradeStepResponse ToStepResponse(LegacyStep step, CheckoutPaths? paths = null)
    {
        if (step.Findings.Count > 0)
            return new(step.Name, [.. step.Findings.Select(f => ToMessageResponse(f, paths))]);

        var message =
            step.EditCount > 0
                ? new UpgradeMessageResponse($"Updated {step.EditCount} file(s)", "OK")
                : new UpgradeMessageResponse(step.CleanMessage, "SKIP");
        return new(step.Name, [message]);
    }

    internal static UpgradeMessageResponse ToMessageResponse(Finding finding) =>
        new(finding.Message, ToWire(finding.Kind));

    internal static UpgradeMessageResponse ToMessageResponse(UpgradeFinding finding, CheckoutPaths? paths = null) =>
        new(paths?.Local(finding.Message) ?? finding.Message, ToWire(finding.Kind));

    private static string ToWire(FindingKind kind) =>
        kind switch
        {
            FindingKind.Failed => "FAIL",
            FindingKind.Manual => "TODO",
            FindingKind.Warning => "WARN",
            FindingKind.Changed or FindingKind.Checked => "OK",
            FindingKind.Unchanged => "SKIP",
            _ => "INFO",
        };

    private static string ToWire(UpgradeFindingKind kind) =>
        kind switch
        {
            UpgradeFindingKind.Failed => "FAIL",
            UpgradeFindingKind.Manual => "TODO",
            UpgradeFindingKind.Warning => "WARN",
            UpgradeFindingKind.Changed or UpgradeFindingKind.Checked => "OK",
            UpgradeFindingKind.Unchanged => "SKIP",
            _ => "INFO",
        };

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

    private sealed record UpgradeResponse(
        string Message,
        int ExitCode,
        string Output,
        string Error,
        IReadOnlyList<UpgradeStepResponse> Steps
    );

    internal sealed record UpgradeStepResponse(string Name, IReadOnlyList<UpgradeMessageResponse> Messages);

    /// <summary>Status carries the wire spelling produced by <see cref="ToWire"/>.</summary>
    internal sealed record UpgradeMessageResponse(string Text, string Status);
}
