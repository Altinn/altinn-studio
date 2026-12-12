using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Altinn.Studio.EnvTopology;
using Altinn.Studio.StudioctlServer.Discovery;
using Altinn.Studio.StudioctlServer.HostBridge;
using Altinn.Studio.StudioctlServer.Platform;
using Altinn.Studio.StudioctlServer.Upgrades;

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
        // A server predating preview must reject it, even if it ignores unknown JSON fields.
        studioctl.MapPost("/apps/upgrades/preview", PreviewUpgrade);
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

    private static async Task<IResult> RunUpgrade(
        AppUpgradeService upgrades,
        AppUpgradeRequest? request,
        HttpContext context,
        CancellationToken cancellationToken
    )
    {
        if (request is null)
            return Results.BadRequest(new CommandResponse("request body is required"));
        if (request.Kind == UpgradeKinds.V9)
            return await StreamUpgrade(upgrades, request, context.Response, false, cancellationToken);

        var result = await upgrades.RunAsync(request, cancellationToken);
        return result.IsValid
            ? Results.Ok(ToResponse(result, null))
            : Results.BadRequest(new CommandResponse(result.Message));
    }

    private static Task<IResult> PreviewUpgrade(
        AppUpgradeService upgrades,
        AppUpgradeRequest? request,
        HttpContext context,
        CancellationToken cancellationToken
    )
    {
        if (request is null || request.Kind != UpgradeKinds.V9 || request.ConvertPackageReferences)
            return Task.FromResult(
                Results.BadRequest(new CommandResponse("Preview requires a standalone v9 upgrade."))
            );
        return StreamUpgrade(upgrades, request, context.Response, true, cancellationToken);
    }

    // The migration has synchronous phases. Keep the socket writer independent of them, and never
    // queue unbounded work for a slow reader. The terminal response bypasses the progress queue.
    internal static async Task<IResult> StreamUpgrade(
        AppUpgradeService upgrades,
        AppUpgradeRequest request,
        HttpResponse response,
        bool preview,
        CancellationToken cancellationToken
    )
    {
        response.ContentType = "application/x-ndjson";
        var events = Channel.CreateBounded<UpgradeProgress>(
            new BoundedChannelOptions(16)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true,
            }
        );
        var run = new UpgradeRun(request.Kind, preview, activity => events.Writer.TryWrite(activity));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var work = Task.Run(
            async () =>
            {
                try
                {
                    return await upgrades.RunAsync(request, run, lifetime.Token);
                }
                finally
                {
                    events.Writer.Complete();
                }
            },
            CancellationToken.None
        );

        try
        {
            var sequence = 0;
            await foreach (var progress in events.Reader.ReadAllAsync(cancellationToken))
            {
                await WriteFrame(
                    response,
                    new ProgressFrame(run.Id, ++sequence, progress.Phase, progress.Activity, progress.RuleId),
                    cancellationToken
                );
            }
            var result = await work;
            if (!result.IsValid)
                result = result with { Error = result.Message };
            var summary = result.Summary ?? run.Summary("failed");
            await WriteFrame(
                response,
                new
                {
                    type = "result",
                    schemaVersion = 1,
                    runId = run.Id,
                    result = ToResponse(result, summary),
                },
                cancellationToken
            );
            return Results.Empty;
        }
        finally
        {
            if (!work.IsCompleted)
                await lifetime.CancelAsync();
            await work;
        }
    }

    private static readonly JsonSerializerOptions _frameOptions = new(JsonSerializerDefaults.Web)
    {
        Converters =
        {
            new JsonStringEnumConverter<UpgradeSeverity>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<UpgradeDisposition>(JsonNamingPolicy.CamelCase),
        },
    };

    private static async Task WriteFrame<T>(HttpResponse response, T frame, CancellationToken cancellationToken)
    {
        await JsonSerializer.SerializeAsync(response.Body, frame, _frameOptions, cancellationToken);
        await response.WriteAsync("\n", cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }

    private static UpgradeResponse ToResponse(AppUpgradeResult result, UpgradeSummary? summary) =>
        new(
            result.Message,
            result.ExitCode,
            result.Output,
            result.Error,
            [
                .. result.Steps.Select(step => new UpgradeStepResponse(
                    step.Name,
                    [
                        .. step.Messages.Select(message => new UpgradeMessageResponse(
                            message.Text,
                            ToWire(message.Status)
                        )),
                    ],
                    summary is not null && step.Structured,
                    summary is null ? null : step.RuleId
                )),
            ],
            summary
        );

    /// <summary>
    /// The wire spelling of a message status. Mapped explicitly because no <c>JsonSerializerOptions</c> are
    /// configured for this app, so a bare enum would serialize as a number.
    /// </summary>
    private static string ToWire(UpgradeMessageStatus status) =>
        status switch
        {
            UpgradeMessageStatus.Ok => "OK",
            UpgradeMessageStatus.Info => "INFO",
            UpgradeMessageStatus.Skip => "SKIP",
            UpgradeMessageStatus.Warning => "WARN",
            UpgradeMessageStatus.Todo => "TODO",
            UpgradeMessageStatus.Failed => "FAIL",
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

    private sealed record ProgressFrame(
        string RunId,
        int Sequence,
        string Phase,
        string Activity,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RuleId,
        string Type = "progress",
        int SchemaVersion = 1
    );

    private sealed record UpgradeResponse(
        string Message,
        int ExitCode,
        string Output,
        string Error,
        IReadOnlyList<UpgradeStepResponse> Steps,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UpgradeSummary? Report
    );

    private sealed record UpgradeStepResponse(
        string Name,
        IReadOnlyList<UpgradeMessageResponse> Messages,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Structured,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RuleId
    );

    /// <summary>Status carries the wire spelling produced by <see cref="ToWire"/>.</summary>
    private sealed record UpgradeMessageResponse(string Text, string Status);
}
