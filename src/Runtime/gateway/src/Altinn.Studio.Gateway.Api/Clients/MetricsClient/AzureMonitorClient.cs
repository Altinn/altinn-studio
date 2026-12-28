using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Altinn.Studio.Gateway.Api.Clients.MetricsClient.Contracts.AzureMonitor;
using Altinn.Studio.Gateway.Api.Settings;
using Altinn.Studio.Gateway.Api.Telemetry;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Monitor.Query.Logs;
using Azure.Monitor.Query.Logs.Models;
using Azure.ResourceManager.OperationalInsights;
using Microsoft.Extensions.Options;

namespace Altinn.Studio.Gateway.Api.Clients.MetricsClient;

internal sealed class AzureMonitorClient(
    IOptionsMonitor<GatewayContext> _gatewayContext,
    IOptionsMonitor<MetricsClientSettings> _settings,
    LogsQueryClient _logsQueryClient,
    GatewayMetrics _metrics,
    ILogger<AzureMonitorClient> _logger
) : IMetricsClient
{
    private const int MaxRange = 10080;

    // Periodic reports cover up to a calendar month: 31 days, plus the hour gained when daylight saving time ends.
    internal static readonly TimeSpan MaxReportPeriod = TimeSpan.FromDays(31) + TimeSpan.FromHours(1);
    private const int MaxActivityWindowDays = 30;

    // Request names as each exporter writes them: the classic Application Insights SDK names the action, the
    // OpenTelemetry .NET exporter writes the route as it is, and the Collector's azure_monitor exporter, which v9 apps
    // export through in the runtime clusters, starts the route with a slash.
    private static readonly IDictionary<string, string[]> _operationNames = new Dictionary<string, string[]>
    {
        {
            "failed_process_next_requests",
            [
                "PUT Process/NextElement [app/instanceGuid/instanceOwnerPartyId/org]",
                "PUT {org}/{app}/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/process/next",
                "PUT /{org}/{app}/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/process/next",
            ]
        },
        {
            "failed_instance_creation_requests",
            [
                "POST Instances/Post [app/org]",
                "POST Instances/PostSimplified [app/org]",
                "POST {org}/{app}/instances",
                "POST {org}/{app}/instances/create",
                "POST /{org}/{app}/instances",
                "POST /{org}/{app}/instances/create",
            ]
        },
    };

    private static readonly IReadOnlyDictionary<string, string> _operationNameReverseMap = _operationNames
        .SelectMany(kvp => kvp.Value.Select(v => (Key: kvp.Key, Value: v)))
        .ToDictionary(t => t.Value, t => t.Key);

    internal static IReadOnlyCollection<string> OperationNameKeys { get; } = _operationNames.Keys.ToArray();

    // The app libraries' metric names: v8 apps keep the Prometheus-style names, and v9 apps use the dotted names of
    // docs/observability.md. The API reports both under the v8 name.
    private static readonly IDictionary<string, string[]> _metricNames = new Dictionary<string, string[]>
    {
        {
            "altinn_app_lib_processes_started",
            ["altinn_app_lib_processes_started", "altinn.app_lib.processes.started"]
        },
        { "altinn_app_lib_processes_ended", ["altinn_app_lib_processes_ended", "altinn.app_lib.processes.ended"] },
    };

    private static readonly IReadOnlyDictionary<string, string> _metricNameReverseMap = _metricNames
        .SelectMany(kvp => kvp.Value.Select(v => (Key: kvp.Key, Value: v)))
        .ToDictionary(t => t.Value, t => t.Key);

    private static string MetricNamesFilter => string.Join("','", _metricNames.Values.SelectMany(value => value));

    internal static IReadOnlyCollection<string> MetricNames { get; } = _metricNames.Keys.ToArray();

    internal static int GetBucketSize(int range)
    {
        var maxPoints = 12;
        return (int)Math.Max(1, Math.Ceiling((double)range / maxPoints));
    }

    internal static bool IsValidReportPeriod(DateTimeOffset from, DateTimeOffset to) =>
        from < to && to - from <= MaxReportPeriod;

    internal static int GetPeriodMinutes(DateTimeOffset from, DateTimeOffset to) =>
        (int)Math.Ceiling((to - from).TotalMinutes);

    private static string GetInterval(int range)
    {
        var bucketSize = GetBucketSize(range);
        return $"{bucketSize}m";
    }

    // Several operation names map to the same metric, so a metric can have more than one row per bucket.
    // Sum them so that each bucket appears once in the series.
    private static (long Timestamp, double Count)[] SumCountsPerBucket(IEnumerable<LogsTableRow> rows) =>
        rows.GroupBy(row => row.GetDateTimeOffset("DateTimeOffset")?.ToUnixTimeMilliseconds() ?? 0)
            .Select(bucket => (bucket.Key, bucket.Sum(row => row.GetDouble("Count") ?? 0)))
            .ToArray();

    /// <summary>
    /// Runs a query in its own span, and records its duration and outcome.
    /// </summary>
    private async Task<Response<LogsQueryResult>> Query(
        string queryKind,
        string query,
        LogsQueryTimeRange timeRange,
        CancellationToken cancellationToken
    )
    {
        Activity? caller = Activity.Current;
        using Activity? span = ServiceTelemetry.Source.StartActivity("AzureMonitorClient.Query");
        span?.SetTag(ServiceTelemetry.Attributes.AzureMonitorQuery, queryKind);
        long start = Stopwatch.GetTimestamp();
        string? errorType = null;
        try
        {
            var gatewayContext = _gatewayContext.CurrentValue;
            var legacyWorkspaceId = OperationalInsightsWorkspaceResource.CreateResourceIdentifier(
                gatewayContext.AzureSubscriptionId,
                $"monitor-{gatewayContext.ServiceOwner}-{gatewayContext.Environment}-rg",
                $"application-{gatewayContext.ServiceOwner}-{gatewayContext.Environment}-law"
            );
            var workspaceId = legacyWorkspaceId;
            var options = new LogsQueryOptions();
            if (_settings.CurrentValue.ProductsApplicationInsights)
            {
                workspaceId = OperationalInsightsWorkspaceResource.CreateResourceIdentifier(
                    gatewayContext.AzureSubscriptionId,
                    $"{gatewayContext.ServiceOwner}-{gatewayContext.Environment}-monitor-rg",
                    $"{gatewayContext.ServiceOwner}-{gatewayContext.Environment}-products-law"
                );
                // The legacy workspace still holds the telemetry from before the apps moved.
                options.AdditionalWorkspaces.Add(legacyWorkspaceId.ToString());
            }

            return await _logsQueryClient.QueryResourceAsync(workspaceId, query, timeRange, options, cancellationToken);
        }
        catch (Exception ex)
        {
            errorType = ServiceTelemetry.ErrorTypeOf(ex);
            span.SetError(errorType);
            // Most callers answer with an unavailable result instead of failing, so the entry span would look successful.
            ServiceTelemetry.EntrySpanOf(caller).SetError(errorType);
            throw;
        }
        finally
        {
            _metrics.RecordAzureMonitorQuery(queryKind, Stopwatch.GetElapsedTime(start), errorType);
        }
    }

    public async Task<IEnumerable<FailedRequest>> GetFailedRequests(int range, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(range);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(range, MaxRange);

        var query =
            $@"
                AppRequests
                | where Success == false
                | where ClientType != 'Browser'
                | where toint(ResultCode) >= 500
                | where OperationName in ('{string.Join("','", _operationNames.Values.SelectMany(value => value))}')
                | summarize Count = count() by AppRoleName, OperationName;";

        Response<LogsQueryResult> response = await Query(
            "failed_requests",
            query,
            new LogsQueryTimeRange(TimeSpan.FromMinutes(range)),
            cancellationToken
        );

        return response
            .Value.Table.Rows.Select(row =>
            {
                return new
                {
                    AppName = row.GetString("AppRoleName"),
                    Name = _operationNames.First(n => n.Value.Contains(row.GetString("OperationName"))).Key,
                    Count = row.GetDouble("Count") ?? 0,
                };
            })
            .GroupBy(row => new { row.AppName, row.Name })
            .Select(row =>
            {
                return new FailedRequest
                {
                    Name = row.Key.Name,
                    AppName = row.Key.AppName,
                    Count = row.Sum(value => value.Count),
                };
            });
    }

    public async Task<ActiveAppsResult> GetActiveApps(int windowDays, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(windowDays, MaxActivityWindowDays);

        try
        {
            var query =
                $@"
                AppRequests
                | where TimeGenerated > ago({windowDays}d)
                | where Name != 'GET /health'
                | summarize Count = count() by AppRoleName";

            Response<LogsQueryResult> response = await Query(
                "active_apps",
                query,
                new LogsQueryTimeRange(TimeSpan.FromDays(windowDays)),
                cancellationToken
            );

            var activeAppRows = response
                .Value.Table.Rows.Select(row => new
                {
                    AppName = row.GetString("AppRoleName") ?? string.Empty,
                    Count = row.GetDouble("Count") ?? 0,
                })
                .Where(static row => row.AppName.Length > 0)
                .GroupBy(static row => row.AppName, StringComparer.Ordinal)
                .Select(group => new { AppName = group.Key, Count = group.Sum(row => row.Count) })
                .ToArray();

            var activeAppRequestCounts = activeAppRows.ToDictionary(
                static row => row.AppName,
                static row => row.Count,
                StringComparer.Ordinal
            );

            return new ActiveAppsResult { Status = ActivityStatus.Ok, ActiveAppRequestCounts = activeAppRequestCounts };
        }
        catch (CredentialUnavailableException ex)
        {
            _logger.LogWarning(ex, "Azure Monitor credentials are unavailable while getting active apps.");
            return new ActiveAppsResult
            {
                Status = ActivityStatus.Unavailable,
                ActiveAppRequestCounts = new Dictionary<string, double>(),
            };
        }
        catch (AuthenticationFailedException ex)
        {
            _logger.LogWarning(ex, "Azure Monitor authentication failed while getting active apps.");
            return new ActiveAppsResult
            {
                Status = ActivityStatus.Unavailable,
                ActiveAppRequestCounts = new Dictionary<string, double>(),
            };
        }
        catch (RequestFailedException ex)
        {
            _logger.LogWarning(ex, "Azure Monitor request failed while getting active apps.");
            return new ActiveAppsResult
            {
                Status = ActivityStatus.Unavailable,
                ActiveAppRequestCounts = new Dictionary<string, double>(),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while getting active apps from Azure Monitor.");
            return new ActiveAppsResult
            {
                Status = ActivityStatus.Error,
                ActiveAppRequestCounts = new Dictionary<string, double>(),
            };
        }
    }

    public async Task<AppActivitySignalsResult> GetAppActivitySignals(
        int windowDays,
        CancellationToken cancellationToken
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(windowDays, MaxActivityWindowDays);

        try
        {
            Response<LogsQueryResult> response = await Query(
                "activity_signals",
                AppActivitySignalQueries.BuildQuery(windowDays),
                new LogsQueryTimeRange(TimeSpan.FromDays(windowDays)),
                cancellationToken
            );

            var signals = response
                .Value.Table.Rows.Select(row => new AppActivitySignalRow(
                    row.GetString("AppRoleName") ?? string.Empty,
                    row.GetString("Category") ?? string.Empty,
                    row.GetDouble("Count") ?? 0,
                    row.GetDateTimeOffset("LastSeenAt") ?? DateTimeOffset.MinValue
                ))
                .Where(static row => row.App.Length > 0)
                .ToArray();

            return new AppActivitySignalsResult { Status = ActivityStatus.Ok, Signals = signals };
        }
        catch (CredentialUnavailableException ex)
        {
            _logger.LogWarning(ex, "Azure Monitor credentials are unavailable while getting app activity signals.");
            return new AppActivitySignalsResult { Status = ActivityStatus.Unavailable, Signals = [] };
        }
        catch (AuthenticationFailedException ex)
        {
            _logger.LogWarning(ex, "Azure Monitor authentication failed while getting app activity signals.");
            return new AppActivitySignalsResult { Status = ActivityStatus.Unavailable, Signals = [] };
        }
        catch (RequestFailedException ex)
        {
            _logger.LogWarning(ex, "Azure Monitor request failed while getting app activity signals.");
            return new AppActivitySignalsResult { Status = ActivityStatus.Unavailable, Signals = [] };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(ex, "Azure Monitor request timed out while getting app activity signals.");
            return new AppActivitySignalsResult { Status = ActivityStatus.Unavailable, Signals = [] };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while getting app activity signals from Azure Monitor.");
            return new AppActivitySignalsResult { Status = ActivityStatus.Error, Signals = [] };
        }
    }

    public async Task<IEnumerable<AppFailedRequest>> GetAppFailedRequests(
        string app,
        int range,
        CancellationToken cancellationToken
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(range);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(range, MaxRange);

        var interval = GetInterval(range);

        var query =
            $@"
                AppRequests
                | where Success == false
                | where ClientType != 'Browser'
                | where toint(ResultCode) >= 500
                | where AppRoleName == '{app.Replace("'", "''")}'
                | where OperationName in ('{string.Join("','", _operationNames.Values.SelectMany(value => value))}')
                | summarize Count = count() by OperationName, DateTimeOffset = bin(TimeGenerated, {interval})
                | order by DateTimeOffset desc";

        Response<LogsQueryResult> response = await Query(
            "app_failed_requests",
            query,
            new LogsQueryTimeRange(TimeSpan.FromMinutes(range)),
            cancellationToken
        );

        var metrics = response
            .Value.Table.Rows.GroupBy(row => _operationNameReverseMap[row.GetString("OperationName")])
            .Select(group =>
            {
                var buckets = SumCountsPerBucket(group);
                return new AppFailedRequest
                {
                    Name = group.Key,
                    Timestamps = buckets.Select(bucket => bucket.Timestamp),
                    Counts = buckets.Select(bucket => bucket.Count),
                };
            });

        return _operationNames.Select(name =>
            metrics.FirstOrDefault(metric => metric.Name == name.Key)
            ?? new AppFailedRequest
            {
                Name = name.Key,
                Timestamps = [],
                Counts = [],
            }
        );
    }

    public async Task<IEnumerable<Metric>> GetMetrics(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken
    )
    {
        ThrowIfInvalidReportPeriod(from, to);

        var interval = GetInterval(GetPeriodMinutes(from, to));

        var query =
            $@"
                AppMetrics
                | where Name in ('{MetricNamesFilter}')
                | summarize Count = sum(Sum) by Name, AppRoleName, DateTimeOffset = bin(TimeGenerated, {interval})
                | order by DateTimeOffset desc";

        Response<LogsQueryResult> response = await Query(
            "metrics",
            query,
            new LogsQueryTimeRange(from, to),
            cancellationToken
        );

        return response
            .Value.Table.Rows.GroupBy(row =>
                (AppName: row.GetString("AppRoleName"), Name: _metricNameReverseMap[row.GetString("Name")])
            )
            .Select(group =>
            {
                var buckets = SumCountsPerBucket(group);
                return new Metric
                {
                    AppName = group.Key.AppName,
                    Name = group.Key.Name,
                    Timestamps = buckets.Select(bucket => bucket.Timestamp),
                    Counts = buckets.Select(bucket => bucket.Count),
                };
            });
    }

    public async Task<IEnumerable<AllAppsFailedRequest>> GetAllAppsFailedRequests(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken
    )
    {
        ThrowIfInvalidReportPeriod(from, to);

        var interval = GetInterval(GetPeriodMinutes(from, to));

        var query =
            $@"
                AppRequests
                | where Success == false
                | where ClientType != 'Browser'
                | where toint(ResultCode) >= 500
                | where OperationName in ('{string.Join("','", _operationNames.Values.SelectMany(value => value))}')
                | summarize Count = count() by AppRoleName, OperationName, DateTimeOffset = bin(TimeGenerated, {interval})
                | order by DateTimeOffset desc";

        Response<LogsQueryResult> response = await Query(
            "all_apps_failed_requests",
            query,
            new LogsQueryTimeRange(from, to),
            cancellationToken
        );

        return response
            .Value.Table.Rows.GroupBy(row =>
                (
                    AppName: row.GetString("AppRoleName"),
                    OpName: _operationNameReverseMap[row.GetString("OperationName")]
                )
            )
            .Select(group =>
            {
                var buckets = SumCountsPerBucket(group);
                return new AllAppsFailedRequest
                {
                    AppName = group.Key.AppName,
                    Name = group.Key.OpName,
                    Timestamps = buckets.Select(bucket => bucket.Timestamp),
                    Counts = buckets.Select(bucket => bucket.Count),
                };
            });
    }

    private static void ThrowIfInvalidReportPeriod(DateTimeOffset from, DateTimeOffset to)
    {
        if (!IsValidReportPeriod(from, to))
        {
            throw new ArgumentOutOfRangeException(
                nameof(to),
                to,
                $"The report period must start before it ends and last at most {MaxReportPeriod}."
            );
        }
    }

    public async Task<IEnumerable<AppMetric>> GetAppMetrics(string app, int range, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(range);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(range, MaxRange);

        var names = MetricNames;

        var interval = GetInterval(range);

        var query =
            $@"
                AppMetrics
                | where AppRoleName == '{app.Replace("'", "''")}'
                | where Name in ('{MetricNamesFilter}')
                | summarize Count = sum(Sum) by Name, DateTimeOffset = bin(TimeGenerated, {interval})
                | order by DateTimeOffset desc";

        Response<LogsQueryResult> response = await Query(
            "app_metrics",
            query,
            new LogsQueryTimeRange(TimeSpan.FromMinutes(range)),
            cancellationToken
        );

        var metrics = response
            .Value.Table.Rows.GroupBy(row => _metricNameReverseMap[row.GetString("Name")])
            .Select(group =>
            {
                var buckets = SumCountsPerBucket(group);
                return new AppMetric
                {
                    Name = group.Key,
                    Timestamps = buckets.Select(bucket => bucket.Timestamp),
                    Counts = buckets.Select(bucket => bucket.Count),
                };
            });

        return names.Select(name =>
            metrics.FirstOrDefault(metric => metric.Name == name)
            ?? new AppMetric
            {
                Name = name,
                Timestamps = [],
                Counts = [],
            }
        );
    }

    public Uri GetLogsUrl(
        string subscriptionId,
        string org,
        string env,
        IReadOnlyCollection<string> apps,
        string metricName,
        DateTimeOffset from,
        DateTimeOffset to
    )
    {
        if (!_operationNames.TryGetValue(metricName, out var operationNames))
            throw new ArgumentException(
                $"Unknown metricName '{metricName}'. Valid values: {string.Join(", ", OperationNameKeys)}",
                nameof(metricName)
            );

        string jsonPath = Path.Combine(AppContext.BaseDirectory, "Clients", "MetricsClient", "logsQueryTemplate.json");
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var durationMs = (long)(toUtc - fromUtc).TotalMilliseconds;
        string jsonTemplate = File.ReadAllText(jsonPath);
        string json = jsonTemplate
            .Replace("{from}", fromUtc.ToString("O", CultureInfo.InvariantCulture))
            .Replace("{to}", toUtc.ToString("O", CultureInfo.InvariantCulture))
            .Replace("{durationMs}", durationMs.ToString(CultureInfo.InvariantCulture))
            .Replace("{app_Names}", string.Join(", ", apps.Select(n => $"'{n.Replace("'", "''")}'")))
            .Replace("{operation_Names}", string.Join(", ", operationNames.Select(n => $"'{n}'")))
            .Replace("\"{appNames}\"", string.Join(", ", apps.Select(name => $"\"{JsonEncodedText.Encode(name)}\"")))
            .Replace("\"{operationNames}\"", string.Join(",", operationNames.Select(n => $"\"{n}\"")));
        var minifiedJson = System.Text.Json.Nodes.JsonNode.Parse(json)?.ToJsonString() ?? string.Empty;

        string encodedLogsQuery = Uri.EscapeDataString(minifiedJson);

        string applicationInsightsId = _settings.CurrentValue.ProductsApplicationInsights
            ? $"/subscriptions/{subscriptionId}/resourceGroups/{org}-{env}-monitor-rg/providers/Microsoft.Insights/components/{org}-{env}-products-ai"
            : $"/subscriptions/{subscriptionId}/resourceGroups/monitor-{org}-{env}-rg/providers/Microsoft.Insights/components/{org}-{env}-ai";
        string encodedApplicationInsightsId = Uri.EscapeDataString(applicationInsightsId);
        var url =
            $"https://portal.azure.com/#blade/AppInsightsExtension/BladeRedirect/BladeName/searchV1/ResourceId/{encodedApplicationInsightsId}/BladeInputs/{encodedLogsQuery}";

        return new Uri(url);
    }
}
