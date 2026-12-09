using System.Text.Json.Serialization;
using Altinn.Studio.DataModeling.Generation;
using Altinn.Studio.EnvTopology;
using Altinn.Studio.StudioctlServer.Discovery;
using Altinn.Studio.StudioctlServer.HostBridge;
using Altinn.Studio.StudioctlServer.Platform;
using Altinn.Studio.StudioctlServer.Studioctl.DataModels;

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
        studioctl.MapPost("/apps/datamodels/generate", GenerateDataModels);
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
        CancellationToken cancellationToken
    )
    {
        if (request is null)
            return Results.BadRequest(new CommandResponse("request body is required"));

        var result = await upgrades.RunAsync(request, cancellationToken);
        if (!result.IsValid)
            return Results.BadRequest(new CommandResponse(result.Message));

        return Results.Ok(
            new UpgradeResponse(
                result.Message,
                result.ExitCode,
                result.Output,
                result.Error,
                [.. result.Steps.Select(ToResponse)]
            )
        );
    }

    private static async Task<IResult> GenerateDataModels(
        AppDataModelService dataModels,
        AppDataModelGenerateRequest? request,
        CancellationToken cancellationToken
    )
    {
        if (request is null)
            return Results.BadRequest(new CommandResponse("request body is required"));

        var result = await dataModels.GenerateAsync(request, cancellationToken);
        return result.Kind switch
        {
            AppDataModelGenerateResultKind.Completed => Results.Ok(
                new DataModelGenerateResponse(result.DryRun, [.. result.Models.Select(ToDataModelResponse)])
            ),
            AppDataModelGenerateResultKind.Invalid => Results.BadRequest(new CommandResponse(result.Message)),
            _ => Results.Json(
                new CommandResponse(result.Message),
                statusCode: StatusCodes.Status500InternalServerError
            ),
        };
    }

    private static DataModelResponse ToDataModelResponse(DataModelResult model) =>
        new(
            model.Name,
            [.. model.Files.Select(file => new DataModelFileResponse(file.Path, ToFileStatusWire(file.Status)))],
            model.DataType is { } dataType ? ToDataTypeResponse(dataType) : null,
            model.OtherDataTypes.Count > 0 ? [.. model.OtherDataTypes.Select(ToDataTypeResponse)] : null,
            model.Error is { } error ? new DataModelErrorResponse(error.Code, error.Message, error.Details) : null
        );

    private static DataModelDataTypeResponse ToDataTypeResponse(DataModelDataType dataType) =>
        new(dataType.Id, dataType.ClassRef, ToDataTypeStatusWire(dataType.Status));

    private static string ToFileStatusWire(DataModelFileStatus status) =>
        status switch
        {
            DataModelFileStatus.Created => "created",
            DataModelFileStatus.Updated => "updated",
            DataModelFileStatus.Deleted => "deleted",
            _ => "unchanged",
        };

    private static string ToDataTypeStatusWire(AppDataTypeChange change) =>
        change switch
        {
            AppDataTypeChange.Added => "added",
            AppDataTypeChange.Updated => "updated",
            _ => "unchanged",
        };

    private static UpgradeStepResponse ToResponse(UpgradeStep step) =>
        new(
            step.Name,
            [.. step.Messages.Select(message => new UpgradeMessageResponse(message.Text, ToWire(message.Status)))]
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

    private sealed record UpgradeResponse(
        string Message,
        int ExitCode,
        string Output,
        string Error,
        IReadOnlyList<UpgradeStepResponse> Steps
    );

    private sealed record UpgradeStepResponse(string Name, IReadOnlyList<UpgradeMessageResponse> Messages);

    /// <summary>Status carries the wire spelling produced by <see cref="ToWire"/>.</summary>
    private sealed record UpgradeMessageResponse(string Text, string Status);

    private sealed record DataModelGenerateResponse(bool DryRun, IReadOnlyList<DataModelResponse> Models);

    private sealed record DataModelResponse(
        string Name,
        IReadOnlyList<DataModelFileResponse> Files,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DataModelDataTypeResponse? DataType,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            IReadOnlyList<DataModelDataTypeResponse>? OtherDataTypes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DataModelErrorResponse? Error
    );

    /// <summary>Status carries the wire spelling produced by <see cref="ToFileStatusWire"/>.</summary>
    private sealed record DataModelFileResponse(string Path, string Status);

    /// <summary>Status carries the wire spelling produced by <see cref="ToDataTypeStatusWire"/>.</summary>
    private sealed record DataModelDataTypeResponse(string Id, string ClassRef, string Status);

    private sealed record DataModelErrorResponse(
        string Code,
        string Message,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Details
    );
}
