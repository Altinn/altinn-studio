using System.Diagnostics;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Correspondence.Models;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Altinn.App.Api.Tests;

public class TelemetryEventTests
{
    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData(null, "Information", null, true)]
    [InlineData("Information", null, null, false)]
    [InlineData("Warning", "Information", null, true)]
    [InlineData("Information", "Warning", "Information", true)]
    [InlineData("Information", "Information", "Warning", false)]
    public async Task Diagnostics_require_a_category_opt_in_even_with_provider_defaults(
        string? providerDefault,
        string? processLevel,
        string? providerProcessLevel,
        bool enabled
    )
    {
        List<LogRecord> exported = [];
        List<KeyValuePair<string, string?>> settings = [new("Logging:LogLevel:Default", "Information")];
        if (providerDefault is not null)
            settings.Add(new("Logging:OpenTelemetry:LogLevel:Default", providerDefault));
        if (processLevel is not null)
            settings.Add(new("Logging:LogLevel:Altinn.App.Diagnostics.Process", processLevel));
        if (providerProcessLevel is not null)
            settings.Add(new("Logging:OpenTelemetry:LogLevel:Altinn.App.Diagnostics.Process", providerProcessLevel));
        await using var app = AppBuilder.Build(
            configData: settings,
            registerCustomAppServices: services =>
                services.ConfigureOpenTelemetryLoggerProvider(builder => builder.AddInMemoryExporter(exported))
        );
        var telemetry = app.Services.GetRequiredService<Telemetry>();
        telemetry.SetProcessChangeResult(null, new ProcessChangeResult { Success = true, ProcessStateChange = new() });
        using var register = telemetry.StartGetPartyListForPartyIds([1]);
        Assert.Equal(enabled, exported.Any(log => log.EventId.Name == "altinn.process.change"));
        Assert.DoesNotContain(exported, log => log.EventId.Name == "altinn.register.parties");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Process_event_count_distinguishes_unknown_from_empty(int? count)
    {
        List<LogRecord> exported = [];
        await using var app = AppBuilder.Build(
            configData: [new("Logging:LogLevel:Altinn.App.Diagnostics.Process", "Information")],
            registerCustomAppServices: services =>
                services.ConfigureOpenTelemetryLoggerProvider(builder => builder.AddInMemoryExporter(exported))
        );
        var telemetry = app.Services.GetRequiredService<Telemetry>();
        telemetry.SetProcessChangeResult(
            null,
            new ProcessChangeResult
            {
                Success = true,
                ProcessStateChange = new()
                {
                    Events = count is int n ? Enumerable.Range(0, n).Select(_ => new InstanceEvent()).ToList() : null,
                },
            }
        );
        var log = Assert.Single(exported, r => r.EventId.Name == "altinn.process.change");
        var attributes = log.Attributes!.ToDictionary();
        Assert.Equal(count.HasValue, attributes.TryGetValue(Telemetry.Labels.InstanceEventsCount, out var actual));
        Assert.Equal(count, actual);
        Assert.Equal(count.HasValue, attributes.ContainsKey("altinn.process.event.types"));
        Assert.Equal(count.HasValue, attributes.ContainsKey("altinn.process.event.data_ids"));
    }

    [Fact]
    public async Task Enabled_event_categories_correlate_logs_with_the_operation()
    {
        List<LogRecord> exported = [];
        await using var app = AppBuilder.Build(
            configData: [new("Logging:LogLevel:Altinn.App.Diagnostics", "Information")],
            registerCustomAppServices: services =>
                services.ConfigureOpenTelemetryLoggerProvider(builder => builder.AddInMemoryExporter(exported))
        );
        _ = app.Services.GetRequiredService<TracerProvider>();
        var telemetry = app.Services.GetRequiredService<Telemetry>();
        var instance = new Instance();
        using var process = telemetry.StartProcessNextActivity(instance, "submit");
        Assert.NotNull(process);
        telemetry.SetProcessChangeResult(
            process,
            new ProcessChangeResult
            {
                Success = true,
                ProcessStateChange = new ProcessStateChange
                {
                    OldProcessState = new() { CurrentTask = new() { ElementId = "first" } },
                    NewProcessState = new() { CurrentTask = new() { ElementId = "second" } },
                },
            }
        );
        using (var auth = telemetry.StartAuthorizeActionsActivity(instance, [new("submit")]))
            AssertLog(auth, "Authorization", "altinn.authorization.actions", "altinn.authorization.actions.count", 1);
        using (var validation = telemetry.StartValidateIncrementalActivity("first", new DataElementChanges([])))
            AssertLog(
                validation,
                "Validation",
                "altinn.validation.changed_data_elements",
                "altinn.instance.changed_data_elements.count",
                0
            );
        using (var correspondence = telemetry.StartSendCorrespondenceActivity())
        {
            telemetry.SetCorrespondence(correspondence, new SendCorrespondenceResponse { Correspondences = [] });
            AssertLog(correspondence, "Correspondence", "altinn.correspondence.sent", "altinn.correspondence.count", 0);
        }
        using (var register = telemetry.StartGetPartyListForPartyIds([1, 2]))
            AssertLog(register, "Register", "altinn.register.parties", "altinn.register.party_ids.count", 2);

        AssertLog(process, "Process", "altinn.process.change", "altinn.process.to.task.id", "second");
        Assert.Null(process.GetTagItem(Telemetry.Labels.Sampling));

        void AssertLog(Activity? span, string category, string name, string attribute, object value)
        {
            Assert.NotNull(span);
            Assert.Empty(span.Events);
            Assert.Equal(value, span.GetTagItem(attribute));
            var log = Assert.Single(exported, r => r.EventId.Name == name);
            Assert.Equal(LogLevel.Information, log.LogLevel);
            Assert.Equal(span.TraceId, log.TraceId);
            Assert.Equal(span.SpanId, log.SpanId);
            Assert.NotNull(log.Attributes);
            var attributes = log.Attributes.ToDictionary();
            Assert.Equal(value, attributes[attribute]);
            Assert.False(attributes.ContainsKey("altinn.sampling"));
            Assert.Equal("Altinn.App.Diagnostics." + category, log.CategoryName);
        }
    }

    [Fact]
    public async Task Failure_logs_export_the_exception_and_span_attribute_names()
    {
        List<LogRecord> exported = [];
        await using var app = AppBuilder.Build(registerCustomAppServices: services =>
            services.ConfigureOpenTelemetryLoggerProvider(builder => builder.AddInMemoryExporter(exported))
        );
        var logger = app.Services.GetRequiredService<ILogger<TelemetryEventTests>>();
        var instanceGuid = Guid.NewGuid();
        var exception = new InvalidOperationException("outer", new TimeoutException("inner"));

        logger.LogError(exception, "Could not complete instance {altinn.instance.guid}", instanceGuid);

        var log = Assert.Single(exported, r => r.CategoryName == typeof(TelemetryEventTests).FullName);
        Assert.Same(exception, log.Exception);
        Assert.Equal(instanceGuid, log.Attributes!.ToDictionary()["altinn.instance.guid"]);
    }

    [Fact]
    public async Task Process_change_log_has_task_types_and_iso_timestamps_and_leaves_out_missing_values()
    {
        List<LogRecord> exported = [];
        await using var app = AppBuilder.Build(
            configData: [new("Logging:LogLevel:Altinn.App.Diagnostics.Process", "Information")],
            registerCustomAppServices: services =>
                services.ConfigureOpenTelemetryLoggerProvider(builder => builder.AddInMemoryExporter(exported))
        );
        var telemetry = app.Services.GetRequiredService<Telemetry>();
        var started = new DateTime(2026, 12, 21, 10, 11, 12, DateTimeKind.Utc);
        telemetry.SetProcessChangeResult(
            null,
            new ProcessChangeResult
            {
                Success = true,
                ProcessStateChange = new()
                {
                    OldProcessState = new ProcessState
                    {
                        Started = started,
                        CurrentTask = new ProcessElementInfo { ElementId = "Task_1", AltinnTaskType = "data" },
                    },
                    NewProcessState = new ProcessState
                    {
                        Started = started,
                        CurrentTask = new ProcessElementInfo { ElementId = "Task_2", AltinnTaskType = "signing" },
                    },
                },
            }
        );

        var log = Assert.Single(exported, r => r.EventId.Name == "altinn.process.change");
        var attributes = log.Attributes!.ToDictionary();
        Assert.Equal("data", attributes["altinn.process.from.task.type"]);
        Assert.Equal("signing", attributes["altinn.process.to.task.type"]);
        Assert.Equal("2026-12-21T10:11:12.0000000Z", attributes["altinn.process.from.started"]);
        Assert.False(attributes.ContainsKey("altinn.process.from.ended"));
    }
}
