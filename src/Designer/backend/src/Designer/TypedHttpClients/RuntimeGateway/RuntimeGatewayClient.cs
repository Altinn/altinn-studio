using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Alerts;
using Altinn.Studio.Designer.Models.Metrics;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway.Models;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway;

public class RuntimeGatewayClient : IRuntimeGatewayClient
{
    // Activity signals query up to 29 days of Log Analytics data. They get a single long attempt
    // instead of the shared resilience handler, whose short timeouts and retries would fail slow
    // queries and multiply their load.
    internal const string ActivitySignalsHttpClientName = "runtime-gateway-activity-signals";
    internal static readonly TimeSpan ActivitySignalsTimeout = TimeSpan.FromMinutes(2);

    // The gateway's answer to a restart of a paused app. Its other 409 means the app is updating.
    internal const string AppPausedProblemType = "urn:altinn:studio:gateway:app-paused";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly GeneralSettings _generalSettings;
    private readonly IEnvironmentsService _environmentsService;

    public RuntimeGatewayClient(
        IHttpClientFactory httpClientFactory,
        GeneralSettings generalSettings,
        IEnvironmentsService environmentsService
    )
    {
        _httpClientFactory = httpClientFactory;
        _generalSettings = generalSettings;
        _environmentsService = environmentsService;
    }

    public async Task<IEnumerable<AppDeployment>> GetAppDeployments(
        string org,
        AltinnEnvironment environment,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        var requestUrl = $"{baseUrl}/runtime/gateway/api/v1/deploy/origin/{_generalSettings.OriginEnvironment}/apps";

        var response = await client.GetFromJsonAsync<List<AppDeployment>>(requestUrl, cancellationToken);
        return response
            ?? throw new InvalidOperationException(
                "Received empty or null response body when deserializing List<AppDeployment>."
            );
    }

    public async Task<AppDeployment> GetAppDeployment(
        string org,
        string app,
        AltinnEnvironment environment,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        var requestUrl = $"{baseUrl}/runtime/gateway/api/v1/deploy/apps/{app}/{_generalSettings.OriginEnvironment}";

        var response = await client.GetFromJsonAsync<AppDeployment>(requestUrl, cancellationToken);
        return response
            ?? throw new InvalidOperationException(
                "Received empty or null response body when deserializing AppDeployment."
            );
    }

    /// <inheritdoc />
    public async Task<RunningAppDeployment?> GetRunningAppDeployment(
        string org,
        string app,
        AltinnEnvironment environment,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        var requestUrl = $"{baseUrl}/runtime/gateway/api/v1/deploy/apps/{Uri.EscapeDataString(app)}/running";

        using var response = await client.GetAsync(requestUrl, cancellationToken);
        // Gateways answer 204 when the app does not run, so that telemetry does not count it as a failed request.
        // Those not yet updated answer 404.
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RunningAppDeployment>(cancellationToken)
            ?? throw new InvalidOperationException(
                "Received empty or null response body when deserializing RunningAppDeployment."
            );
    }

    /// <inheritdoc />
    public async Task<IEnumerable<AlertRule>> GetAlertRulesAsync(
        string org,
        AltinnEnvironment environment,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        string requestUrl = $"{baseUrl}/runtime/gateway/api/v1/alerts";

        return await client.GetFromJsonAsync<IEnumerable<AlertRule>>(requestUrl, cancellationToken) ?? [];
    }

    /// <inheritdoc />
    public async Task<ReportMetrics> GetReportMetricsAsync(
        string org,
        AltinnEnvironment environment,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = await _environmentsService.GetAppClusterUri(org, environment.Name);
        string requestUrl =
            $"{baseUrl}/runtime/gateway/api/v1/metrics/report?from={FormatQueryTime(from)}&to={FormatQueryTime(to)}&originEnvironment={Uri.EscapeDataString(_generalSettings.OriginEnvironment)}";

        return await client.GetFromJsonAsync<ReportMetrics>(requestUrl, cancellationToken) ?? new ReportMetrics();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<ErrorMetric>> GetErrorMetricsAsync(
        string org,
        AltinnEnvironment environment,
        int range,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        string requestUrl = $"{baseUrl}/runtime/gateway/api/v1/metrics/errors?range={range}";

        return await client.GetFromJsonAsync<IEnumerable<ErrorMetric>>(requestUrl, cancellationToken) ?? [];
    }

    /// <inheritdoc />
    public async Task<IEnumerable<AppMetric>> GetAppMetricsAsync(
        string org,
        AltinnEnvironment environment,
        string app,
        int range,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        string requestUrl =
            $"{baseUrl}/runtime/gateway/api/v1/metrics/app?app={Uri.EscapeDataString(app)}&range={range}";

        return await client.GetFromJsonAsync<IEnumerable<AppMetric>>(requestUrl, cancellationToken) ?? [];
    }

    /// <inheritdoc />
    public async Task<IEnumerable<AppErrorMetric>> GetAppErrorMetricsAsync(
        string org,
        AltinnEnvironment environment,
        string app,
        int range,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        string requestUrl =
            $"{baseUrl}/runtime/gateway/api/v1/metrics/app/errors?app={Uri.EscapeDataString(app)}&range={range}";

        return await client.GetFromJsonAsync<IEnumerable<AppErrorMetric>>(requestUrl, cancellationToken) ?? [];
    }

    /// <inheritdoc />
    public async Task<IEnumerable<AppHealthMetric>> GetAppHealthMetricsAsync(
        string org,
        AltinnEnvironment environment,
        string app,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        string requestUrl = $"{baseUrl}/runtime/gateway/api/v1/metrics/app/health?app={Uri.EscapeDataString(app)}";

        return await client.GetFromJsonAsync<IEnumerable<AppHealthMetric>>(requestUrl, cancellationToken) ?? [];
    }

    public async Task<AppActivityMetricsResponse> GetAppActivityMetricsAsync(
        string org,
        AltinnEnvironment environment,
        int windowDays,
        CancellationToken cancellationToken
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowDays);

        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        string requestUrl = $"{baseUrl}/runtime/gateway/api/v1/metrics/app/activity?windowDays={windowDays}";

        var response = await client.GetFromJsonAsync<AppActivityMetricsResponse>(requestUrl, cancellationToken);
        return response
            ?? throw new InvalidOperationException(
                "Received empty or null response body when deserializing AppActivityMetricsResponse."
            );
    }

    public async Task<AppActivitySignalsResponse> GetAppActivitySignalsAsync(
        string org,
        AltinnEnvironment environment,
        int windowDays,
        CancellationToken cancellationToken
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowDays);

        using var client = _httpClientFactory.CreateClient(ActivitySignalsHttpClientName);
        var baseUrl = await _environmentsService.GetAppClusterUri(org, environment.Name);
        string requestUrl = $"{baseUrl}/runtime/gateway/api/v1/metrics/app/activity/signals?windowDays={windowDays}";

        var response = await client.GetFromJsonAsync<AppActivitySignalsResponse>(requestUrl, cancellationToken);
        return response
            ?? throw new InvalidOperationException(
                "Received empty or null response body when deserializing AppActivitySignalsResponse."
            );
    }

    public async Task<GatewayAppRestart> RestartApp(
        string org,
        string app,
        AltinnEnvironment environment,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.RestartHttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        var requestUrl = $"{baseUrl}/runtime/gateway/api/v1/deploy/apps/{Uri.EscapeDataString(app)}/restart";

        using var response = await client.PostAsync(requestUrl, content: null, cancellationToken);
        switch (response.StatusCode)
        {
            case HttpStatusCode.NotFound:
                return new GatewayAppRestart.NotFound();
            case HttpStatusCode.Conflict:
                var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken);
                return problem?.Type == AppPausedProblemType
                    ? new GatewayAppRestart.Paused()
                    : new GatewayAppRestart.Updating();
            default:
                response.EnsureSuccessStatusCode();
                var deployment =
                    await response.Content.ReadFromJsonAsync<RunningAppDeployment>(cancellationToken)
                    ?? throw new InvalidOperationException(
                        "Received empty or null response body when deserializing RunningAppDeployment."
                    );
                return new GatewayAppRestart.Started(deployment);
        }
    }

    public async Task TriggerReconcileAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        bool isUndeploy,
        CancellationToken cancellationToken
    )
    {
        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName);
        var baseUrl = TrimTrailingSlash(
            await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken)
        );
        var requestUrl =
            $"{baseUrl}/runtime/gateway/api/v1/deploy/apps/{app}/{_generalSettings.OriginEnvironment}/reconcile";

        var request = new TriggerReconcileRequest(isUndeploy);
        var response = await HttpClientJsonExtensions.PostAsJsonAsync(client, requestUrl, request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetWorkflowCollectionsAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        IReadOnlyList<string>? keys,
        string? failures,
        string? cursor,
        int? pageSize,
        CancellationToken cancellationToken
    )
    {
        var query = new QueryBuilder();
        AddAll(query, "key", keys);
        AddIfPresent(query, "failures", failures);
        AddIfPresent(query, "cursor", cursor);
        AddIfPresent(query, "pageSize", pageSize);

        return SendWorkflowRequestAsync(
            HttpMethod.Get,
            org,
            app,
            environment,
            "/collections",
            query,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetWorkflowCollectionAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        string key,
        CancellationToken cancellationToken
    )
    {
        return SendWorkflowRequestAsync(
            HttpMethod.Get,
            org,
            app,
            environment,
            $"/collections/{Uri.EscapeDataString(key)}",
            query: null,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetWorkflowsAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        string? collectionKey,
        IReadOnlyList<string>? statuses,
        IReadOnlyList<string>? labels,
        string? role,
        string? cursor,
        int? pageSize,
        CancellationToken cancellationToken
    )
    {
        var query = new QueryBuilder();
        AddIfPresent(query, "collectionKey", collectionKey);
        AddAll(query, "status", statuses);
        AddAll(query, "label", labels);
        AddIfPresent(query, "role", role);
        AddIfPresent(query, "cursor", cursor);
        AddIfPresent(query, "pageSize", pageSize);
        // Never the app's state payload: it is instance data, and nothing in Studio may receive it.
        query.Add("includeState", "false");

        return SendWorkflowRequestAsync(HttpMethod.Get, org, app, environment, "/workflows", query, cancellationToken);
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetWorkflowAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        Guid workflowId,
        CancellationToken cancellationToken
    )
    {
        return SendWorkflowRequestAsync(
            HttpMethod.Get,
            org,
            app,
            environment,
            $"/workflows/{workflowId}",
            // Never the app's state payload: it is instance data, and nothing in Studio may receive it.
            new QueryBuilder { { "includeState", "false" } },
            cancellationToken
        );
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> ResumeWorkflowAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        Guid workflowId,
        bool cascade,
        CancellationToken cancellationToken
    )
    {
        var query = new QueryBuilder { { "cascade", cascade ? "true" : "false" } };

        return SendWorkflowRequestAsync(
            HttpMethod.Post,
            org,
            app,
            environment,
            $"/workflows/{workflowId}/resume",
            query,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetWorkflowFailureGroupsAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        DateTimeOffset? failedFrom,
        DateTimeOffset? failedBefore,
        CancellationToken cancellationToken
    )
    {
        var query = new QueryBuilder();
        AddIfPresent(query, "failedFrom", failedFrom?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        AddIfPresent(
            query,
            "failedBefore",
            failedBefore?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
        );

        return SendWorkflowRequestAsync(
            HttpMethod.Get,
            org,
            app,
            environment,
            "/workflows/failures",
            query,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> ResumeFailedWorkflowsAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        ResumeFailedWorkflowsRequest request,
        CancellationToken cancellationToken
    )
    {
        return SendWorkflowRequestAsync(
            HttpMethod.Post,
            org,
            app,
            environment,
            "/workflows/resume",
            query: null,
            cancellationToken,
            JsonContent.Create(request)
        );
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> NudgeWorkflowAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        Guid workflowId,
        CancellationToken cancellationToken
    )
    {
        return SendWorkflowRequestAsync(
            HttpMethod.Post,
            org,
            app,
            environment,
            $"/workflows/{workflowId}/nudge",
            query: null,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> FailWorkflowAsync(
        string org,
        string app,
        AltinnEnvironment environment,
        Guid workflowId,
        string reason,
        CancellationToken cancellationToken
    )
    {
        return SendWorkflowRequestAsync(
            HttpMethod.Post,
            org,
            app,
            environment,
            $"/workflows/{workflowId}/fail",
            query: null,
            cancellationToken,
            JsonContent.Create(new FailWorkflowRequest(reason))
        );
    }

    private async Task<HttpResponseMessage> SendWorkflowRequestAsync(
        HttpMethod method,
        string org,
        string app,
        AltinnEnvironment environment,
        string pathSuffix,
        QueryBuilder? query,
        CancellationToken cancellationToken,
        HttpContent? content = null
    )
    {
        // Resolved before the gateway call so a registry outage is never reported as an
        // unreachable runtime gateway.
        Uri baseUrl = await ResolveAppClusterUriAsync(org, environment, cancellationToken);

        using var client = _httpClientFactory.CreateClient(ServiceCollectionExtensions.WorkflowsHttpClientName);
        string requestUrl =
            $"{TrimTrailingSlash(baseUrl)}/runtime/gateway/api/v1/workflows/apps/{Uri.EscapeDataString(app)}"
            + $"{pathSuffix}{query?.ToQueryString().ToUriComponent()}";

        using var request = new HttpRequestMessage(method, requestUrl);
        request.Content = content;

        // The response is buffered before the client is disposed, and returned unmodified —
        // status code included — so the gateway/engine wire contract passes through untouched.
        return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
    }

    /// <summary>
    /// Resolves the app cluster address for an environment, translating registry failures into
    /// <see cref="EnvironmentsRegistryUnavailableException"/>. The unknown-environment
    /// <see cref="KeyNotFoundException"/> and caller cancellation keep their own identity.
    /// </summary>
    private async Task<Uri> ResolveAppClusterUriAsync(
        string org,
        AltinnEnvironment environment,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await _environmentsService.GetAppClusterUri(org, environment.Name, cancellationToken);
        }
        catch (KeyNotFoundException)
        {
            // The environment is unknown — a client error, classified on its own by callers.
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller went away; not a registry failure.
            throw;
        }
        catch (Exception exception)
        {
            throw new EnvironmentsRegistryUnavailableException(
                $"Could not resolve the app cluster address for '{org}' in environment '{environment.Name}'.",
                exception
            );
        }
    }

    /// <summary>
    /// The configured app cluster pattern is authority-only in hosted environments, so
    /// <see cref="Uri"/> canonicalizes it with a trailing slash, while the local pattern carries a
    /// path and has none. Trimming keeps the joined path single-slashed either way, and every
    /// gateway URL in this class goes through it.
    /// </summary>
    private static string TrimTrailingSlash(Uri baseUrl) => baseUrl.AbsoluteUri.TrimEnd('/');

    private static void AddAll(QueryBuilder query, string name, IReadOnlyList<string>? values)
    {
        if (values is null)
        {
            return;
        }

        foreach (string value in values)
        {
            query.Add(name, value);
        }
    }

    private static void AddIfPresent(QueryBuilder query, string name, string? value)
    {
        if (value is not null)
        {
            query.Add(name, value);
        }
    }

    private static void AddIfPresent(QueryBuilder query, string name, int? value)
    {
        if (value is not null)
        {
            query.Add(name, value.Value.ToString(CultureInfo.InvariantCulture));
        }
    }

    private record TriggerReconcileRequest(bool IsUndeploy);

    private static string FormatQueryTime(DateTimeOffset value) =>
        Uri.EscapeDataString(value.ToString("O", CultureInfo.InvariantCulture));
}
