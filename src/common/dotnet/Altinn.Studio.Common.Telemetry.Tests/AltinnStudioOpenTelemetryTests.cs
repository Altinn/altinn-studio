using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

// Every tracer and meter provider listens to every source and meter of a name in the process, so the tests run one at
// a time to see only their own telemetry.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Altinn.Studio.Common.Telemetry.Tests;

public sealed class AltinnStudioOpenTelemetryTests
{
    [Fact]
    public async Task Resource_HasTheServiceTheBuildAndTheProcess()
    {
        await using TestService service = await TestService.StartAsync();

        Dictionary<string, object> resource = service.ResourceAttributes();

        Assert.Equal("test-service", resource["service.name"]);
        Assert.Equal("test-build", resource["service.version"]);
        Assert.True(Guid.TryParse(resource["service.instance.id"] as string, out _));
    }

    [Fact]
    public async Task Resource_TakesTheDeploymentsValuesExceptForWhatTheBuildKnows()
    {
        await using TestService service = await TestService.StartAsync(
            options => new AltinnStudioOpenTelemetryOptions
            {
                InstrumentationName = options.InstrumentationName,
                ServiceAssembly = options.ServiceAssembly,
                DefaultServiceName = options.DefaultServiceName,
                DefaultResourceAttributes = new Dictionary<string, object>
                {
                    ["altinn.service_owner"] = "ttd",
                    ["altinn.app"] = "default-app",
                },
                BuildResourceAttributes = new Dictionary<string, object> { ["altinn.app_lib.version"] = "9.0.0" },
            },
            configuration: new Dictionary<string, string?>
            {
                ["OTEL_SERVICE_NAME"] = "from-the-deployment",
                ["OTEL_RESOURCE_ATTRIBUTES"] =
                    "service.instance.id=configured,service.version=overridden,altinn.app=deployed-app,"
                    + "altinn.app_lib.version=overridden,k8s.pod.uid=pod",
            }
        );

        Dictionary<string, object> resource = service.ResourceAttributes();

        Assert.Equal("from-the-deployment", resource["service.name"]);
        Assert.Equal("configured", resource["service.instance.id"]);
        Assert.Equal("pod", resource["k8s.pod.uid"]);
        Assert.Equal("ttd", resource["altinn.service_owner"]);
        Assert.Equal("deployed-app", resource["altinn.app"]);
        Assert.Equal("test-build", resource["service.version"]);
        Assert.Equal("9.0.0", resource["altinn.app_lib.version"]);
    }

    [Fact]
    public async Task Resource_LeavesTheVersionToTheDeploymentWithoutAnAssembly()
    {
        await using TestService service = await TestService.StartAsync(options => new AltinnStudioOpenTelemetryOptions
        {
            InstrumentationName = options.InstrumentationName,
        });

        Assert.False(service.ResourceAttributes().ContainsKey("service.version"));
    }

    [Fact]
    public async Task Resource_IsTheSameForEverySignal()
    {
        await using TestService service = await TestService.StartAsync();

        Dictionary<string, object> traces = service.ResourceAttributes();
        Dictionary<string, object> metrics = service
            .Services.GetRequiredService<MeterProvider>()
            .GetResource()
            .Attributes.ToDictionary(attribute => attribute.Key, attribute => attribute.Value);
        Dictionary<string, object> logs = service
            .Services.GetRequiredService<LoggerProvider>()
            .GetResource()
            .Attributes.ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

        Assert.Equal(traces, metrics);
        Assert.Equal(traces, logs);
    }

    [Fact]
    public async Task StartTime_IsOneGaugeOnTheServicesMeterInEveryHost()
    {
        await using TestService first = await TestService.StartAsync();
        await using TestService second = await TestService.StartAsync();

        foreach (TestService service in new[] { first, second })
        {
            for (int collection = 0; collection < 2; collection++)
            {
                service.Metrics.Clear();
                service.Flush();

                Metric metric = Assert.Single(service.Metrics, metric => metric.Name == "altinn.workload.start_time");
                Assert.Equal(TestService.InstrumentationName, metric.MeterName);
                Assert.Equal("s", metric.Unit);
                Assert.Equal(MetricType.DoubleGauge, metric.MetricType);
                MetricPoint point = Assert.Single(service.MetricPoints("altinn.workload.start_time"));
                Assert.Equal(ProcessStartTime(), point.GetGaugeLastValueDouble());
                Assert.Equal(0, point.Tags.Count);
            }
        }
    }

    [Fact]
    public async Task StartTime_IsInTheScopeOfTheServicesVersionedMeter()
    {
        const string name = TestService.InstrumentationName + ".Versioned";
        await using TestService service = await TestService.StartAsync(options => new AltinnStudioOpenTelemetryOptions
        {
            InstrumentationName = name,
            InstrumentationVersion = "1.2.3",
        });

        service.Flush();

        Metric metric = Assert.Single(service.Metrics, metric => metric.Name == "altinn.workload.start_time");
        Assert.Equal(name, metric.MeterName);
        Assert.Equal("1.2.3", metric.MeterVersion);
    }

    [Fact]
    public async Task Spans_AreRecordedWhateverTheCallerDecided()
    {
        await using TestService service = await TestService.StartAsync(
            configuration: new Dictionary<string, string?>
            {
                ["OTEL_TRACES_SAMPLER"] = "traceidratio",
                ["OTEL_TRACES_SAMPLER_ARG"] = "0",
            }
        );
        var unsampledCaller = new ActivityContext(
            ActivityTraceId.CreateRandom(),
            ActivitySpanId.CreateRandom(),
            ActivityTraceFlags.None,
            isRemote: true
        );

        using (Activity? root = TestService.Source.StartActivity("test.root"))
        {
            Assert.True(root?.Recorded);
        }
        using (
            Activity? continued = TestService.Source.StartActivity(
                "test.continued",
                ActivityKind.Server,
                unsampledCaller
            )
        )
        {
            Assert.True(continued?.Recorded);
        }
    }

    [Fact]
    public async Task Spans_UnderALocalSpanThatIsNotRecordedAreDropped()
    {
        await using TestService service = await TestService.StartAsync();

        using Activity? excluded = TestService.Source.StartActivity("test.excluded");
        Assert.NotNull(excluded);
        excluded.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        using Activity? child = TestService.Source.StartActivity("test.child");

        Assert.False(child?.Recorded ?? false);
    }

    [Fact]
    public async Task Exporters_ComeAfterTheProcessorsTheServiceGivesTheSetup()
    {
        using var collector = new FakeCollector();
        await using TestService service = await TestService.StartAsync(
            options => new AltinnStudioOpenTelemetryOptions
            {
                InstrumentationName = options.InstrumentationName,
                SpanProcessors = [new TagWhenEnded()],
                LogProcessors = [new NoOpLogProcessor()],
            },
            configuration: Exporting(collector)
        );

        List<object> spanProcessors = Pipeline.Processors(service.Services.GetRequiredService<TracerProvider>());
        List<object> logProcessors = Pipeline.Processors(service.Services.GetRequiredService<LoggerProvider>());

        int tagger = spanProcessors.FindIndex(processor => processor is TagWhenEnded);
        int spanExporter = spanProcessors.FindIndex(IsOtlpExporter);
        Assert.InRange(tagger, 0, spanExporter - 1);
        int logProcessor = logProcessors.FindIndex(processor => processor is NoOpLogProcessor);
        int logExporter = logProcessors.FindIndex(IsOtlpExporter);
        Assert.InRange(logProcessor, 0, logExporter - 1);

        using (TestService.Source.StartActivity("test.span")) { }
        service.Flush();

        Assert.True(collector.Received("/v1/traces", TagWhenEnded.Key));
    }

    [Fact]
    public async Task Exporters_LetTheServiceAddOtlpExportersOfItsOwn()
    {
        using var collector = new FakeCollector();
        using var first = new FakeCollector();
        using var second = new FakeCollector();
        await using TestService service = await TestService.StartAsync(
            configuration: Exporting(collector),
            configureOpenTelemetry: openTelemetry =>
                openTelemetry.WithTracing(tracing =>
                    tracing
                        .AddOtlpExporter("first", options => SendTo(options, first))
                        .AddOtlpExporter("second", options => SendTo(options, second))
                )
        );

        using (TestService.Source.StartActivity("test.span")) { }
        service.Flush();

        Assert.True(collector.Received("/v1/traces", "test.span"));
        Assert.True(first.Received("/v1/traces", "test.span"));
        Assert.True(second.Received("/v1/traces", "test.span"));

        static void SendTo(OtlpExporterOptions options, FakeCollector collector)
        {
            options.Endpoint = new Uri(collector.Endpoint, "/v1/traces");
            options.Protocol = OtlpExportProtocol.HttpProtobuf;
        }
    }

    [Fact]
    public async Task Exporters_ExportEverySignal()
    {
        using var collector = new FakeCollector();
        await using TestService service = await TestService.StartAsync(configuration: Exporting(collector));

        using (TestService.Source.StartActivity("test.span")) { }
        service.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Test").LogWarning("A warning record");
        service.Flush();

        Assert.True(collector.Received("/v1/traces", "test.span"));
        Assert.True(collector.Received("/v1/metrics", "altinn.workload.start_time"));
        Assert.True(collector.Received("/v1/logs", "A warning record"));
    }

    [Fact]
    public async Task Exporters_AreLeftOutWithoutAnEndpoint()
    {
        using var collector = new FakeCollector();
        await using TestService service = await TestService.StartAsync(
            configuration: new Dictionary<string, string?>
            {
                ["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"] = new Uri(collector.Endpoint, "/v1/traces").ToString(),
                ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf",
            }
        );

        using (TestService.Source.StartActivity("test.span")) { }
        service.Flush();

        Assert.False(collector.ReceivedAny);
    }

    [Fact]
    public async Task Exporters_AreLeftOutWhenTheServiceMustNotExport()
    {
        using var collector = new FakeCollector();
        await using TestService service = await TestService.StartAsync(
            options => new AltinnStudioOpenTelemetryOptions
            {
                InstrumentationName = options.InstrumentationName,
                Export = false,
            },
            configuration: Exporting(collector)
        );

        using (TestService.Source.StartActivity("test.span")) { }
        service.Flush();

        Assert.False(collector.ReceivedAny);
    }

    [Fact]
    public async Task Logs_ExportWarningAndAbove()
    {
        await using TestService service = await TestService.StartAsync();

        LogEverySeverity(service);

        Assert.Equal(
            [LogLevel.Warning, LogLevel.Error],
            service.Logs.Where(record => record.CategoryName == "Test").Select(record => record.LogLevel)
        );
    }

    [Fact]
    public async Task Logs_ExportWhatTheConfigurationLetsThroughWhenTheServiceSaysSo()
    {
        await using TestService service = await TestService.StartAsync(
            options => new AltinnStudioOpenTelemetryOptions
            {
                InstrumentationName = options.InstrumentationName,
                LogExport = LogExport.AsConfigured,
            },
            configuration: new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = "Information" }
        );

        LogEverySeverity(service);

        Assert.Equal(
            [LogLevel.Information, LogLevel.Warning, LogLevel.Error],
            service.Logs.Where(record => record.CategoryName == "Test").Select(record => record.LogLevel)
        );
    }

    private static void LogEverySeverity(TestService service)
    {
        ILogger logger = service.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Test");
        logger.LogDebug("A debug record");
        logger.LogInformation("An information record");
        logger.LogWarning("A warning record");
        logger.LogError("An error record");
        service.Flush();
    }

    private static bool IsOtlpExporter(object processor) =>
        Pipeline.ExporterOf(processor)?.GetType().Name is "OtlpTraceExporter" or "OtlpLogExporter";

    private static Dictionary<string, string?> Exporting(FakeCollector collector) =>
        new()
        {
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = collector.Endpoint.ToString(),
            ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf",
        };

    private static double ProcessStartTime()
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds() / 1000d;
    }

    private sealed class NoOpLogProcessor : BaseProcessor<LogRecord>;

    private sealed class TagWhenEnded : BaseProcessor<Activity>
    {
        public const string Key = "test.tagged_when_ended";

        public override void OnEnd(Activity data) => data.SetTag(Key, true);
    }
}
