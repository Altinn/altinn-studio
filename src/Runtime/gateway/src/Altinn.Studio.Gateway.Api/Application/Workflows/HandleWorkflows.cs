using System.Globalization;
using System.Net.Http.Json;
using System.Security.Claims;
using Altinn.Studio.Gateway.Api.Clients.WorkflowEngine;
using Altinn.Studio.Gateway.Api.Settings;
using Altinn.Studio.Gateway.Contracts.Workflows;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;

namespace Altinn.Studio.Gateway.Api.Application;

/// <summary>
/// Whitelisted 1:1 pass-through of workflow engine endpoints for Studio's admin surface.
/// The gateway is a policy layer, not a translation layer: engine responses (status code,
/// content type, JSON body) are streamed through unmodified so the engine DTOs stay the
/// single wire vocabulary. The engine namespace is always computed as {serviceOwner}/{app} —
/// callers can never address another namespace.
/// </summary>
internal static class HandleWorkflows
{
    /// <summary>Logger category for the audit lines emitted on the mutating verbs.</summary>
    internal const string AuditLoggerCategory = "Altinn.Studio.Gateway.Api.WorkflowAudit";

    internal const string DiagnosticsLoggerCategory = "Altinn.Studio.Gateway.Api.Application.HandleWorkflows";

    /// <summary>Title of the 502 problem for an engine that could not be reached or stopped answering.</summary>
    internal const string WorkflowEngineUnavailableTitle = "Workflow engine unavailable";

    // Per-route query whitelists. Unrecognized parameters are rejected (400) rather than
    // silently dropped: Designer is deployed centrally while gateways roll out per cluster,
    // so version skew must fail loudly instead of returning 200 with unfiltered data.
    // includeState is accepted because Designer sends includeState=false, but the engine always
    // gets false (see RejectIncludeState): the state is the app's instance data, personal data
    // included, and the engine includes it unless told not to.
    private static readonly string[] _collectionListQueryKeys = ["key", "failures", "cursor", "pageSize"];
    private static readonly string[] _workflowListQueryKeys =
    [
        "collectionKey",
        "status",
        "label",
        "role",
        "cursor",
        "pageSize",
        "includeState",
    ];
    private static readonly string[] _workflowGetQueryKeys = ["includeState"];
    private static readonly string[] _resumeQueryKeys = ["cascade"];
    private static readonly string[] _failureGroupQueryKeys = ["failedFrom", "failedBefore"];
    private static readonly string[] _noQueryKeys = [];

    internal static Task<IResult> ListCollections(
        string app,
        [FromQuery(Name = "key")] string[]? keys,
        [FromQuery] string? failures,
        [FromQuery] string? cursor,
        [FromQuery] int? pageSize,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        var query = new QueryBuilder();
        AddAll(query, "key", keys);
        AddIfPresent(query, "failures", failures);
        AddIfPresent(query, "cursor", cursor);
        AddIfPresent(query, "pageSize", pageSize);

        return ForwardToEngine(
            HttpMethod.Get,
            httpContext,
            app,
            "/collections",
            _collectionListQueryKeys,
            query,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: null,
            cancellationToken
        );
    }

    internal static Task<IResult> GetCollection(
        string app,
        string key,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        return ForwardToEngine(
            HttpMethod.Get,
            httpContext,
            app,
            $"/collections/{Uri.EscapeDataString(key)}",
            _noQueryKeys,
            query: null,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: null,
            cancellationToken
        );
    }

    internal static Task<IResult> ListWorkflows(
        string app,
        [FromQuery] string? collectionKey,
        [FromQuery(Name = "status")] string[]? statuses,
        [FromQuery(Name = "label")] string[]? labels,
        [FromQuery] string? role,
        [FromQuery] string? cursor,
        [FromQuery] int? pageSize,
        [FromQuery] bool? includeState,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        if (RejectIncludeState(includeState) is { } rejected)
            return Task.FromResult(rejected);

        var query = new QueryBuilder();
        AddIfPresent(query, "collectionKey", collectionKey);
        AddAll(query, "status", statuses);
        AddAll(query, "label", labels);
        AddIfPresent(query, "role", role);
        AddIfPresent(query, "cursor", cursor);
        AddIfPresent(query, "pageSize", pageSize);
        query.Add("includeState", "false");

        return ForwardToEngine(
            HttpMethod.Get,
            httpContext,
            app,
            "/workflows",
            _workflowListQueryKeys,
            query,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: null,
            cancellationToken
        );
    }

    internal static Task<IResult> GetWorkflow(
        string app,
        Guid workflowId,
        [FromQuery] bool? includeState,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        if (RejectIncludeState(includeState) is { } rejected)
            return Task.FromResult(rejected);

        var query = new QueryBuilder { { "includeState", "false" } };

        return ForwardToEngine(
            HttpMethod.Get,
            httpContext,
            app,
            $"/workflows/{workflowId}",
            _workflowGetQueryKeys,
            query,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: null,
            cancellationToken
        );
    }

    private static IResult? RejectIncludeState(bool? includeState) =>
        includeState is true
            ? Problem(
                GatewayProblem.IncludeStateNotAllowedType,
                "State is not served on this route",
                StatusCodes.Status400BadRequest,
                "Workflow status reads never include the app's state."
            )
            : null;

    internal static Task<IResult> ResumeWorkflow(
        string app,
        Guid workflowId,
        [FromQuery] bool? cascade,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        var query = new QueryBuilder { { "cascade", cascade is true ? "true" : "false" } };

        return ForwardToEngine(
            HttpMethod.Post,
            httpContext,
            app,
            $"/workflows/{workflowId}/resume",
            _resumeQueryKeys,
            query,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: new AuditContext(httpContext.User, "resume", workflowId),
            cancellationToken
        );
    }

    internal static Task<IResult> ListFailureGroups(
        string app,
        [FromQuery] string? failedFrom,
        [FromQuery] string? failedBefore,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        var query = new QueryBuilder();
        AddIfPresent(query, "failedFrom", failedFrom);
        AddIfPresent(query, "failedBefore", failedBefore);

        return ForwardToEngine(
            HttpMethod.Get,
            httpContext,
            app,
            "/workflows/failures",
            _failureGroupQueryKeys,
            query,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: null,
            cancellationToken
        );
    }

    internal static async Task<IResult> ResumeFailedWorkflows(
        string app,
        [FromBody] ResumeFailedWorkflowsRequest request,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        // The body is rebuilt from the fields the route accepts, so nothing else a caller sends
        // reaches the engine. Their values are the engine's to judge.
        using var content = JsonContent.Create(request, AppJsonSerializerContext.Default.ResumeFailedWorkflowsRequest);

        return await ForwardToEngine(
            HttpMethod.Post,
            httpContext,
            app,
            "/workflows/resume",
            _noQueryKeys,
            query: null,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: new AuditContext(httpContext.User, "bulk resume", WorkflowId: null, FailureGroup: request),
            cancellationToken,
            content
        );
    }

    internal static Task<IResult> NudgeWorkflow(
        string app,
        Guid workflowId,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        return ForwardToEngine(
            HttpMethod.Post,
            httpContext,
            app,
            $"/workflows/{workflowId}/nudge",
            _noQueryKeys,
            query: null,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: new AuditContext(httpContext.User, "nudge", workflowId),
            cancellationToken
        );
    }

    internal static async Task<IResult> FailWorkflow(
        string app,
        Guid workflowId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FailWorkflowRequest? request,
        HttpContext httpContext,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        var reason = request?.Reason;
        if (
            reason is not null
            && (string.IsNullOrWhiteSpace(reason) || reason.Length > FailWorkflowRequest.MaxReasonLength)
        )
        {
            return Problem(
                GatewayProblem.InvalidFailReasonType,
                "Invalid fail reason",
                StatusCodes.Status400BadRequest,
                $"The reason must not be blank and must be at most {FailWorkflowRequest.MaxReasonLength} characters."
            );
        }

        // The body is rebuilt from the one field the route accepts, so nothing else a caller sends
        // reaches the engine. No reason means no body: the engine then records its default text.
        using var content = reason is null
            ? null
            : JsonContent.Create(new FailWorkflowRequest(reason), AppJsonSerializerContext.Default.FailWorkflowRequest);

        return await ForwardToEngine(
            HttpMethod.Post,
            httpContext,
            app,
            $"/workflows/{workflowId}/fail",
            _noQueryKeys,
            query: null,
            gatewayContext,
            engineClient,
            loggerFactory,
            audit: new AuditContext(httpContext.User, "fail", workflowId),
            cancellationToken,
            content
        );
    }

    /// <summary>
    /// Caller identity, verb and target for the audit line emitted on mutations. The target is one
    /// workflow, or for a bulk resume the failure group the caller selected.
    /// </summary>
    private sealed record AuditContext(
        ClaimsPrincipal User,
        string Verb,
        Guid? WorkflowId,
        ResumeFailedWorkflowsRequest? FailureGroup = null
    );

    private static async Task<IResult> ForwardToEngine(
        HttpMethod method,
        HttpContext httpContext,
        string app,
        string upstreamSuffix,
        string[] allowedQueryKeys,
        QueryBuilder? query,
        IOptionsMonitor<GatewayContext> gatewayContext,
        WorkflowEngineClient engineClient,
        ILoggerFactory loggerFactory,
        AuditContext? audit,
        CancellationToken cancellationToken,
        HttpContent? content = null
    )
    {
        if (!AppName.IsValid(app))
        {
            return Problem(
                GatewayProblem.InvalidAppNameType,
                "Invalid app name",
                StatusCodes.Status400BadRequest,
                "The app route parameter must start with a letter and contain only lowercase letters, digits, and hyphens."
            );
        }

        if (FindUnknownQueryKeys(httpContext.Request.Query, allowedQueryKeys) is { } unknownKeys)
        {
            var supported = allowedQueryKeys.Length == 0 ? "none" : string.Join(", ", allowedQueryKeys);
            return Problem(
                GatewayProblem.UnknownQueryParameterType,
                "Unknown query parameter",
                StatusCodes.Status400BadRequest,
                $"Unrecognized query parameter(s): {string.Join(", ", unknownKeys)}. Supported parameter(s): {supported}."
            );
        }

        // Guaranteed non-empty by options validation at startup.
        var serviceOwner = gatewayContext.CurrentValue.ServiceOwner.Trim();

        // The engine namespace is {org}/{app}. It contains a '/', so it must travel as a single
        // escaped path segment (%2F) — unescaped it would address a different engine route.
        var engineNamespace = BuildNamespace(serviceOwner, app);
        var upstreamPath =
            $"api/v1/{Uri.EscapeDataString(engineNamespace)}{upstreamSuffix}{query?.ToQueryString().ToUriComponent()}";

        HttpResponseMessage response;
        try
        {
            response = await engineClient.Send(method, upstreamPath, cancellationToken, content);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            loggerFactory
                .CreateLogger(DiagnosticsLoggerCategory)
                .LogWarning(ex, "Workflow engine unreachable for {Method} {UpstreamPath}", method, upstreamPath);

            if (audit is not null)
                LogAudit(loggerFactory, audit, engineNamespace, outcome: "engine unavailable");

            return Problem(
                GatewayProblem.WorkflowEngineUnavailableType,
                WorkflowEngineUnavailableTitle,
                StatusCodes.Status502BadGateway,
                "The workflow engine could not be reached. It may not be deployed in this environment."
            );
        }

        if (audit is not null)
            LogAudit(
                loggerFactory,
                audit,
                engineNamespace,
                outcome: ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)
            );

        return new UpstreamPassthroughResult(response, engineClient.RequestTimeout);
    }

#pragma warning disable CA1308 // Engine namespaces are canonically lowercase, not uppercase
    private static string BuildNamespace(string serviceOwner, string app) => $"{serviceOwner.ToLowerInvariant()}/{app}";
#pragma warning restore CA1308

    private static List<string>? FindUnknownQueryKeys(IQueryCollection requestQuery, string[] allowedQueryKeys)
    {
        List<string>? unknownKeys = null;
        foreach (var key in requestQuery.Keys)
        {
            if (!allowedQueryKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
                (unknownKeys ??= []).Add(key);
        }

        return unknownKeys;
    }

    private static void LogAudit(
        ILoggerFactory loggerFactory,
        AuditContext audit,
        string engineNamespace,
        string outcome
    )
    {
        // The engine has no actor concept, so the gateway records who did what. Caller identity
        // comes from the validated Maskinporten token: client_id is the Maskinporten client,
        // consumer carries the organization the token was issued on behalf of.
        var clientId = audit.User.FindFirst("client_id")?.Value ?? "unknown";
        var consumer = audit.User.FindFirst("consumer")?.Value ?? "unknown";

        if (audit.FailureGroup is { } group)
        {
            loggerFactory
                .CreateLogger(AuditLoggerCategory)
                .LogInformation(
                    "Workflow mutation: {Verb} of at most {Limit} workflows that failed before {FailedBefore} on step {StepOperationId} (labels: {StepLabels}, HTTP status: {HttpStatusCode}, error type: {ErrorType}, message contains: {MessageContains}, message variant: {NormalizedMessage}) in namespace {Namespace} by Maskinporten client {ClientId} (consumer: {Consumer}), outcome: {Outcome}",
                    audit.Verb,
                    group.Limit,
                    group.FailedBefore,
                    OnOneLine(group.StepOperationId),
                    OnOneLine(
                        group.StepLabels is null
                            ? null
                            : string.Join(", ", group.StepLabels.Select(label => $"{label.Key}={label.Value}"))
                    ),
                    group.HttpStatusCode,
                    OnOneLine(group.ErrorType),
                    OnOneLine(group.MessageContains),
                    OnOneLine(group.NormalizedMessage),
                    engineNamespace,
                    clientId,
                    consumer,
                    outcome
                );
            return;
        }

        loggerFactory
            .CreateLogger(AuditLoggerCategory)
            .LogInformation(
                "Workflow mutation: {Verb} on workflow {WorkflowId} in namespace {Namespace} by Maskinporten client {ClientId} (consumer: {Consumer}), outcome: {Outcome}",
                audit.Verb,
                audit.WorkflowId,
                engineNamespace,
                clientId,
                consumer,
                outcome
            );
    }

    /// <summary>Caller text for a log line: control characters would let it forge another line.</summary>
    private static string? OnOneLine(string? value) =>
        value is null ? null : string.Concat(value.Select(character => char.IsControl(character) ? ' ' : character));

    private static void AddAll(QueryBuilder query, string name, string[]? values)
    {
        if (values is null)
            return;

        foreach (var value in values)
            query.Add(name, value);
    }

    private static void AddIfPresent(QueryBuilder query, string name, string? value)
    {
        if (value is not null)
            query.Add(name, value);
    }

    private static void AddIfPresent(QueryBuilder query, string name, int? value)
    {
        if (value is not null)
            query.Add(name, value.Value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Gateway-produced problem envelope. Serialized via <c>Results.Problem</c> so the wire
    /// shape is standard camelCase problem+json — the <c>type</c> key carries the URN
    /// consumers discriminate on (see <see cref="GatewayProblem"/>).
    /// </summary>
    private static IResult Problem(string type, string title, int status, string detail) =>
        Results.Problem(type: type, title: title, statusCode: status, detail: detail);
}
