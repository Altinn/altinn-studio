using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkflowEngine.Core.Extensions;
using WorkflowEngine.Models;

namespace WorkflowEngine.Core.Tests.Extensions;

/// <summary>
/// Tests the <see cref="EngineSettings"/> configuration pipeline: JSON binding,
/// environment variable overrides, default fallbacks via PostConfigure, and validation.
/// </summary>
public class EngineSettingsConfigurationTests
{
    /// <summary>
    /// Builds a service provider with EngineSettings bound to the given JSON and optional env vars,
    /// running through the real ConfigureEngine pipeline (bind + defaults + validation).
    /// </summary>
    private static EngineSettings Resolve(string json = "{}", Dictionary<string, string?>? envOverrides = null)
    {
        var configBuilder = new ConfigurationBuilder().AddJsonStream(json.ToJsonStream());

        if (envOverrides is not null)
            configBuilder.AddInMemoryCollection(envOverrides);

        var config = configBuilder.Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.ConfigureEngine("EngineSettings");

        using var sp = services.BuildServiceProvider();
        return sp.GetRequiredService<IOptions<EngineSettings>>().Value;
    }

    [Fact]
    public void EmptyConfig_AllDefaultsApplied()
    {
        var settings = Resolve("""{ "EngineSettings": {} }""");

        // Concurrency
        Assert.Equal(400, settings.Concurrency.MaxWorkers);
        Assert.Equal(90, settings.Concurrency.MaxDbOperations);
        Assert.Equal(400, settings.Concurrency.MaxHttpCalls);

        // Timeouts
        Assert.Equal(TimeSpan.FromSeconds(100), settings.DefaultStepCommandTimeout);
        Assert.Equal(TimeSpan.FromHours(2), settings.MaxStepCommandTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.DatabaseCommandTimeout);

        // Retry strategies
        Assert.NotNull(settings.DefaultStepRetryStrategy);
        Assert.NotNull(settings.DatabaseRetryStrategy);

        // Limits
        Assert.Equal(100, settings.MaxWorkflowsPerRequest);
        Assert.Equal(50, settings.MaxStepsPerWorkflow);
        Assert.Equal(50, settings.MaxLabels);

        // Metrics
        Assert.Equal(TimeSpan.FromSeconds(5), settings.MetricsCollectionInterval);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.WorkflowCountCollectionInterval);

        // Heartbeat
        Assert.Equal(TimeSpan.FromSeconds(10), settings.HeartbeatInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.StaleWorkflowThreshold);
        Assert.Equal(5, settings.MaxReclaimCount);

        // Write buffer
        Assert.Equal(100, settings.WriteBuffer.MaxBatchSize);
        Assert.Equal(10_000, settings.WriteBuffer.MaxQueueSize);
        Assert.Equal(10, settings.WriteBuffer.FlushConcurrency);

        // Update buffer
        Assert.Equal(1000, settings.UpdateBuffer.MaxBatchSize);
        Assert.Equal(5_000, settings.UpdateBuffer.MaxQueueSize);

        // Retention
        Assert.Equal(TimeSpan.FromDays(90), settings.Retention.RetentionPeriod);
        Assert.Equal(TimeSpan.FromDays(7), settings.Retention.CompletedStateRetentionPeriod);
        Assert.Equal(1000, settings.Retention.BatchSize);
        Assert.Equal(TimeSpan.FromHours(2), settings.Retention.Interval);

        // Mailboxes
        Assert.Equal(TimeSpan.FromDays(21), settings.MaxMailboxTimeout);
        Assert.Equal(100, settings.MaxOpenMailboxesPerCollection);
        Assert.Equal(256 * 1024, settings.MaxMailboxPayloadSize);
        Assert.Equal(100, settings.MaxMailboxLogLength);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.MailboxSweepInterval);
    }

    [Fact]
    public void MailboxSettings_BindFromJson_AndZeroesGetDefaulted()
    {
        var configured = Resolve(
            """
            {
              "EngineSettings": {
                "maxMailboxTimeout": "3.00:00:00",
                "maxOpenMailboxesPerCollection": 7,
                "maxMailboxPayloadSize": 4096,
                "maxMailboxLogLength": 5,
                "mailboxSweepInterval": "00:02:00"
              }
            }
            """
        );

        Assert.Equal(TimeSpan.FromDays(3), configured.MaxMailboxTimeout);
        Assert.Equal(7, configured.MaxOpenMailboxesPerCollection);
        Assert.Equal(4096, configured.MaxMailboxPayloadSize);
        Assert.Equal(5, configured.MaxMailboxLogLength);
        Assert.Equal(TimeSpan.FromMinutes(2), configured.MailboxSweepInterval);

        var zeroed = Resolve(
            """
            {
              "EngineSettings": {
                "maxMailboxTimeout": "00:00:00",
                "maxOpenMailboxesPerCollection": 0,
                "maxMailboxPayloadSize": 0,
                "maxMailboxLogLength": 0,
                "mailboxSweepInterval": "00:00:00"
              }
            }
            """
        );

        Assert.Equal(TimeSpan.FromDays(21), zeroed.MaxMailboxTimeout);
        Assert.Equal(100, zeroed.MaxOpenMailboxesPerCollection);
        Assert.Equal(256 * 1024, zeroed.MaxMailboxPayloadSize);
        Assert.Equal(100, zeroed.MaxMailboxLogLength);
        Assert.Equal(TimeSpan.FromMinutes(5), zeroed.MailboxSweepInterval);
    }

    [Fact]
    public void CollectionEventSettings_BindFromJson_AndZeroesGetDefaulted()
    {
        var configured = Resolve(
            """
            {
              "EngineSettings": {
                "collectionEvents": { "maxBatchSize": 7, "sweepInterval": "00:00:02", "maxStreams": 9 }
              }
            }
            """
        );

        Assert.Equal(7, configured.CollectionEvents.MaxBatchSize);
        Assert.Equal(TimeSpan.FromSeconds(2), configured.CollectionEvents.SweepInterval);
        Assert.Equal(9, configured.CollectionEvents.MaxStreams);

        var zeroed = Resolve(
            """
            {
              "EngineSettings": {
                "collectionEvents": { "maxBatchSize": 0, "sweepInterval": "00:00:00", "maxStreams": 0 }
              }
            }
            """
        );

        Assert.Equal(100, zeroed.CollectionEvents.MaxBatchSize);
        Assert.Equal(TimeSpan.FromSeconds(5), zeroed.CollectionEvents.SweepInterval);
        Assert.Equal(5_000, zeroed.CollectionEvents.MaxStreams);
    }

    [Fact]
    public void CollectionEventSettings_BatchOfOne_IsRejected()
    {
        var ex = Assert.Throws<OptionsValidationException>(() =>
            Resolve("""{ "EngineSettings": { "collectionEvents": { "maxBatchSize": 1 } } }""")
        );

        Assert.Contains("CollectionEvents.MaxBatchSize", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PartialConfig_ProvidedValuesHonored_RestDefaulted()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Concurrency": { "MaxWorkers": 42 },
                "MaxWorkflowsPerRequest": 200
              }
            }
            """
        );

        // Explicitly set
        Assert.Equal(42, settings.Concurrency.MaxWorkers);
        Assert.Equal(200, settings.MaxWorkflowsPerRequest);

        // Defaulted
        Assert.Equal(90, settings.Concurrency.MaxDbOperations);
        Assert.Equal(400, settings.Concurrency.MaxHttpCalls);
        Assert.Equal(TimeSpan.FromSeconds(100), settings.DefaultStepCommandTimeout);
        Assert.Equal(100, settings.WriteBuffer.MaxBatchSize);
        Assert.Equal(1000, settings.UpdateBuffer.MaxBatchSize);
    }

    [Fact]
    public void NestedObjects_BindCorrectly()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Concurrency": { "MaxWorkers": 10, "MaxDbOperations": 20, "MaxHttpCalls": 30 },
                "WriteBuffer": { "MaxBatchSize": 50, "MaxQueueSize": 500, "FlushConcurrency": 4 },
                "UpdateBuffer": { "MaxBatchSize": 25, "MaxQueueSize": 250 }
              }
            }
            """
        );

        Assert.Equal(10, settings.Concurrency.MaxWorkers);
        Assert.Equal(20, settings.Concurrency.MaxDbOperations);
        Assert.Equal(30, settings.Concurrency.MaxHttpCalls);

        Assert.Equal(50, settings.WriteBuffer.MaxBatchSize);
        Assert.Equal(500, settings.WriteBuffer.MaxQueueSize);
        Assert.Equal(4, settings.WriteBuffer.FlushConcurrency);

        Assert.Equal(25, settings.UpdateBuffer.MaxBatchSize);
        Assert.Equal(250, settings.UpdateBuffer.MaxQueueSize);
    }

    [Fact]
    public void EnvironmentVariableOverride_TakesPrecedenceOverJson()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Concurrency": { "MaxWorkers": 100 }
              }
            }
            """,
            envOverrides: new()
            {
                ["EngineSettings:Concurrency:MaxWorkers"] = "42",
                ["EngineSettings:WriteBuffer:MaxBatchSize"] = "7",
            }
        );

        Assert.Equal(42, settings.Concurrency.MaxWorkers);
        Assert.Equal(7, settings.WriteBuffer.MaxBatchSize);
    }

    [Fact]
    public void ZeroValues_GetDefaulted_NotRejected()
    {
        // Concurrency properties default to 0 from the record when not bound.
        // PostConfigure should patch them to defaults.
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "MetricsCollectionInterval": "00:00:00",
                "WorkflowCountCollectionInterval": "00:00:00",
                "Concurrency": { "MaxWorkers": 0 },
                "WriteBuffer": { "MaxBatchSize": 0 }
              }
            }
            """
        );

        Assert.Equal(TimeSpan.FromSeconds(5), settings.MetricsCollectionInterval);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.WorkflowCountCollectionInterval);
        Assert.Equal(400, settings.Concurrency.MaxWorkers);
        Assert.Equal(100, settings.WriteBuffer.MaxBatchSize);
    }

    [Fact]
    public void AddWorkflowEngineHost_DefaultsZeroIntervals_InSettingsTheHostRegistered()
    {
        var services = new ServiceCollection();
        services.Configure<EngineSettings>(opts => opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10));
        services.AddWorkflowEngineHost();

        using var sp = services.BuildServiceProvider();
        var settings = sp.GetRequiredService<IOptions<EngineSettings>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(5), settings.MetricsCollectionInterval);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.WorkflowCountCollectionInterval);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.DatabaseCommandTimeout);
    }

    [Fact]
    public void Validation_RejectsZeroCommandTimeout_WhenDefaultsBypassed()
    {
        // PostConfigure patches zero/negative → default, so validation only fires
        // if someone registers options without SetEngineSettingsDefaults.
        // This test bypasses PostConfigure to verify validation works independently.
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(-1);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() =>
            sp.GetRequiredService<IOptions<EngineSettings>>().Value
        );

        Assert.Contains("DefaultStepCommandTimeout", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsMaxStepCommandTimeoutBelowDefault_WhenDefaultsBypassed()
    {
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.MaxStepCommandTimeout = TimeSpan.FromSeconds(5);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() =>
            sp.GetRequiredService<IOptions<EngineSettings>>().Value
        );

        Assert.Contains("MaxStepCommandTimeout", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsZeroDatabaseTimeout_WhenDefaultsBypassed()
    {
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(-1);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() =>
            sp.GetRequiredService<IOptions<EngineSettings>>().Value
        );

        Assert.Contains("DatabaseCommandTimeout", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeTimeouts_GetDefaulted_WhenPipelineUsed()
    {
        // When using the full pipeline (PostConfigure + Validate), negative values
        // are patched to defaults before validation runs.
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "DefaultStepCommandTimeout": "-00:00:01",
                "DatabaseCommandTimeout": "-00:00:01"
              }
            }
            """
        );

        Assert.Equal(TimeSpan.FromSeconds(100), settings.DefaultStepCommandTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.DatabaseCommandTimeout);
    }

    [Fact]
    public void WriteAndUpdateBuffers_GetIndependentDefaults()
    {
        var settings = Resolve("""{ "EngineSettings": {} }""");

        // WriteBuffer and UpdateBuffer have different default MaxBatchSize/MaxQueueSize
        Assert.Equal(100, settings.WriteBuffer.MaxBatchSize);
        Assert.Equal(10_000, settings.WriteBuffer.MaxQueueSize);

        Assert.Equal(1000, settings.UpdateBuffer.MaxBatchSize);
        Assert.Equal(5_000, settings.UpdateBuffer.MaxQueueSize);
    }

    [Fact]
    public void EmptyConfig_RetentionDefaultsApplied()
    {
        var settings = Resolve("""{ "EngineSettings": {} }""");

        Assert.Equal(TimeSpan.FromDays(90), settings.Retention.RetentionPeriod);
        Assert.Equal(TimeSpan.FromDays(7), settings.Retention.CompletedStateRetentionPeriod);
        Assert.Equal(1000, settings.Retention.BatchSize);
        Assert.Equal(TimeSpan.FromHours(2), settings.Retention.Interval);
    }

    [Fact]
    public void RetentionConfig_ProvidedValuesHonored()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Retention": {
                  "RetentionPeriod": "7.00:00:00",
                  "CompletedStateRetentionPeriod": "1.00:00:00",
                  "BatchSize": 500,
                  "Interval": "00:30:00"
                }
              }
            }
            """
        );

        Assert.Equal(TimeSpan.FromDays(7), settings.Retention.RetentionPeriod);
        Assert.Equal(TimeSpan.FromDays(1), settings.Retention.CompletedStateRetentionPeriod);
        Assert.Equal(500, settings.Retention.BatchSize);
        Assert.Equal(TimeSpan.FromMinutes(30), settings.Retention.Interval);
    }

    [Fact]
    public void RetentionZeroValues_GetDefaulted()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Retention": {
                  "RetentionPeriod": "00:00:00",
                  "CompletedStateRetentionPeriod": "00:00:00",
                  "BatchSize": 0,
                  "Interval": "00:00:00"
                }
              }
            }
            """
        );

        Assert.Equal(TimeSpan.FromDays(90), settings.Retention.RetentionPeriod);
        Assert.Equal(TimeSpan.FromDays(7), settings.Retention.CompletedStateRetentionPeriod);
        Assert.Equal(1000, settings.Retention.BatchSize);
        Assert.Equal(TimeSpan.FromHours(2), settings.Retention.Interval);
    }

    [Fact]
    public void Validation_RejectsNegativeRetentionPeriod_WhenDefaultsBypassed()
    {
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10);
                opts.HeartbeatInterval = TimeSpan.FromSeconds(5);
                opts.StaleWorkflowThreshold = TimeSpan.FromSeconds(10);
                opts.Retention.RetentionPeriod = TimeSpan.FromSeconds(-1);
                opts.Retention.CompletedStateRetentionPeriod = TimeSpan.FromDays(1);
                opts.Retention.BatchSize = 100;
                opts.Retention.Interval = TimeSpan.FromMinutes(1);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() =>
            sp.GetRequiredService<IOptions<EngineSettings>>().Value
        );

        Assert.Contains("RetentionPeriod", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsNegativeCompletedStateRetentionPeriod_WhenDefaultsBypassed()
    {
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10);
                opts.HeartbeatInterval = TimeSpan.FromSeconds(5);
                opts.StaleWorkflowThreshold = TimeSpan.FromSeconds(10);
                opts.Retention.RetentionPeriod = TimeSpan.FromDays(7);
                opts.Retention.CompletedStateRetentionPeriod = TimeSpan.FromSeconds(-1);
                opts.Retention.BatchSize = 100;
                opts.Retention.Interval = TimeSpan.FromMinutes(1);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() =>
            sp.GetRequiredService<IOptions<EngineSettings>>().Value
        );

        Assert.Contains("CompletedStateRetentionPeriod", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsZeroRetentionBatchSize_WhenDefaultsBypassed()
    {
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10);
                opts.HeartbeatInterval = TimeSpan.FromSeconds(5);
                opts.StaleWorkflowThreshold = TimeSpan.FromSeconds(10);
                opts.Retention.RetentionPeriod = TimeSpan.FromDays(7);
                opts.Retention.CompletedStateRetentionPeriod = TimeSpan.FromDays(1);
                opts.Retention.BatchSize = 0;
                opts.Retention.Interval = TimeSpan.FromMinutes(1);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() =>
            sp.GetRequiredService<IOptions<EngineSettings>>().Value
        );

        Assert.Contains("BatchSize", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsNegativeRetentionInterval_WhenDefaultsBypassed()
    {
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10);
                opts.HeartbeatInterval = TimeSpan.FromSeconds(5);
                opts.StaleWorkflowThreshold = TimeSpan.FromSeconds(10);
                opts.Retention.RetentionPeriod = TimeSpan.FromDays(7);
                opts.Retention.CompletedStateRetentionPeriod = TimeSpan.FromDays(1);
                opts.Retention.BatchSize = 100;
                opts.Retention.Interval = TimeSpan.FromSeconds(-1);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() =>
            sp.GetRequiredService<IOptions<EngineSettings>>().Value
        );

        Assert.Contains("Interval", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyConfig_ThrottlingDefaultsApplied()
    {
        var settings = Resolve("""{ "EngineSettings": {} }""");

        Assert.False(settings.Throttling.Enabled);
        Assert.Equal(50, settings.Throttling.MinRequeuedWorkflows);
        Assert.Equal(0.5, settings.Throttling.MinRequeuedRatio);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.Throttling.SweepInterval);
        Assert.Equal(3, settings.Throttling.CanaryCount);
        Assert.Equal(TimeSpan.FromMinutes(10), settings.Throttling.InitialWindow);
        Assert.Equal(TimeSpan.FromHours(1), settings.Throttling.MaxWindow);
    }

    [Fact]
    public void ThrottlingConfig_ProvidedValuesHonored_RestDefaulted()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Throttling": {
                  "Enabled": true,
                  "MinRequeuedWorkflows": 100,
                  "MinRequeuedRatio": 0.25,
                  "SweepInterval": "00:01:00",
                  "CanaryCount": 5,
                  "InitialWindow": "00:05:00",
                  "MaxWindow": "02:00:00"
                }
              }
            }
            """
        );

        Assert.True(settings.Throttling.Enabled);
        Assert.Equal(100, settings.Throttling.MinRequeuedWorkflows);
        Assert.Equal(0.25, settings.Throttling.MinRequeuedRatio);
        Assert.Equal(TimeSpan.FromMinutes(1), settings.Throttling.SweepInterval);
        Assert.Equal(5, settings.Throttling.CanaryCount);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.Throttling.InitialWindow);
        Assert.Equal(TimeSpan.FromHours(2), settings.Throttling.MaxWindow);
    }

    [Fact]
    public void ThrottlingZeroValues_GetDefaulted_NotRejected()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Throttling": {
                  "MinRequeuedWorkflows": 0,
                  "MinRequeuedRatio": 0,
                  "SweepInterval": "00:00:00",
                  "CanaryCount": 0,
                  "InitialWindow": "00:00:00",
                  "MaxWindow": "00:00:00"
                }
              }
            }
            """
        );

        Assert.Equal(50, settings.Throttling.MinRequeuedWorkflows);
        Assert.Equal(0.5, settings.Throttling.MinRequeuedRatio);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.Throttling.SweepInterval);
        Assert.Equal(3, settings.Throttling.CanaryCount);
        Assert.Equal(TimeSpan.FromMinutes(10), settings.Throttling.InitialWindow);
        Assert.Equal(TimeSpan.FromHours(1), settings.Throttling.MaxWindow);
    }

    [Fact]
    public void Validation_RejectsThrottlingRatioAboveOne_ThroughFullPipeline()
    {
        // PostConfigure only patches non-positive values, so an out-of-range ratio must be
        // rejected at boot even when the full defaults pipeline runs.
        var ex = Assert.Throws<OptionsValidationException>(() =>
            Resolve("""{ "EngineSettings": { "Throttling": { "MinRequeuedRatio": 1.5 } } }""")
        );

        Assert.Contains("MinRequeuedRatio", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsThrottlingInitialWindowAboveMaxWindow_ThroughFullPipeline()
    {
        var ex = Assert.Throws<OptionsValidationException>(() =>
            Resolve(
                """
                {
                  "EngineSettings": {
                    "Throttling": { "InitialWindow": "02:00:00", "MaxWindow": "01:00:00" }
                  }
                }
                """
            )
        );

        Assert.Contains("InitialWindow", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.0, "MinRequeuedRatio")]
    [InlineData(-0.5, "MinRequeuedRatio")]
    [InlineData(1.01, "MinRequeuedRatio")]
    public void Validation_RejectsOutOfRangeThrottlingRatio_WhenDefaultsBypassed(double ratio, string expectedInMessage)
    {
        var ex = ResolveThrottlingValidationError(opts => opts.Throttling.MinRequeuedRatio = ratio);

        Assert.Contains(expectedInMessage, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsZeroThrottlingCanaryCount_WhenDefaultsBypassed()
    {
        var ex = ResolveThrottlingValidationError(opts => opts.Throttling.CanaryCount = 0);

        Assert.Contains("CanaryCount", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsNonPositiveThrottlingSweepInterval_WhenDefaultsBypassed()
    {
        var ex = ResolveThrottlingValidationError(opts => opts.Throttling.SweepInterval = TimeSpan.Zero);

        Assert.Contains("SweepInterval", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsNonPositiveThrottlingInitialWindow_WhenDefaultsBypassed()
    {
        var ex = ResolveThrottlingValidationError(opts => opts.Throttling.InitialWindow = TimeSpan.Zero);

        Assert.Contains("InitialWindow", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_RejectsThrottlingInitialWindowAboveMaxWindow_WhenDefaultsBypassed()
    {
        var ex = ResolveThrottlingValidationError(opts =>
        {
            opts.Throttling.InitialWindow = TimeSpan.FromHours(2);
            opts.Throttling.MaxWindow = TimeSpan.FromHours(1);
        });

        Assert.Contains("InitialWindow", ex.Message, StringComparison.Ordinal);
        Assert.Contains("MaxWindow", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs validation without the defaults pipeline, with all non-throttling settings valid and
    /// throttling settings valid except for the caller's mutation, and returns the boot rejection.
    /// </summary>
    private static OptionsValidationException ResolveThrottlingValidationError(Action<EngineSettings> mutate)
    {
        var services = new ServiceCollection();
        services
            .AddOptions<EngineSettings>()
            .Configure(opts =>
            {
                opts.DefaultStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.MaxStepCommandTimeout = TimeSpan.FromSeconds(10);
                opts.DatabaseCommandTimeout = TimeSpan.FromSeconds(10);
                opts.HeartbeatInterval = TimeSpan.FromSeconds(5);
                opts.StaleWorkflowThreshold = TimeSpan.FromSeconds(10);
                opts.Retention.RetentionPeriod = TimeSpan.FromDays(7);
                opts.Retention.CompletedStateRetentionPeriod = TimeSpan.FromDays(1);
                opts.Retention.BatchSize = 100;
                opts.Retention.Interval = TimeSpan.FromMinutes(1);
                opts.Throttling.MinRequeuedWorkflows = 50;
                opts.Throttling.MinRequeuedRatio = 0.5;
                opts.Throttling.SweepInterval = TimeSpan.FromSeconds(30);
                opts.Throttling.CanaryCount = 3;
                opts.Throttling.InitialWindow = TimeSpan.FromMinutes(10);
                opts.Throttling.MaxWindow = TimeSpan.FromHours(1);
                mutate(opts);
            })
            .ValidateEngineSettings();

        using var sp = services.BuildServiceProvider();
        return Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<EngineSettings>>().Value);
    }

    private const string TraceUrlTemplateKey = "EngineSettings:Dashboard:TraceUrlTemplate";

    [Fact]
    public void DashboardTraceUrlTemplate_UnsetByDefault()
    {
        var settings = Resolve("""{ "EngineSettings": {} }""");

        Assert.Null(settings.Dashboard.TraceUrlTemplate);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void DashboardTraceUrlTemplate_EmptyOrWhitespace_BindsAsUnset(string value)
    {
        var settings = Resolve(envOverrides: new() { [TraceUrlTemplateKey] = value });

        Assert.Null(settings.Dashboard.TraceUrlTemplate);
    }

    [Fact]
    public void DashboardTraceUrlTemplate_Valid_IsKeptTrimmed()
    {
        var settings = Resolve(
            envOverrides: new() { [TraceUrlTemplateKey] = " http://localhost:18888/traces/detail/{traceId} " }
        );

        Assert.Equal("http://localhost:18888/traces/detail/{traceId}", settings.Dashboard.TraceUrlTemplate);
    }

    [Theory]
    [InlineData("http://localhost:18888/traces/detail/")]
    [InlineData("http://localhost:18888/traces/detail/{TraceId}")]
    [InlineData("/traces/detail/{traceId}")]
    [InlineData("ftp://traces.example.com/{traceId}")]
    public void Validation_RejectsInvalidDashboardTraceUrlTemplate(string value)
    {
        var ex = Assert.Throws<OptionsValidationException>(() =>
            Resolve(envOverrides: new() { [TraceUrlTemplateKey] = value })
        );

        Assert.Contains("TraceUrlTemplate", ex.Message, StringComparison.Ordinal);
        Assert.Contains("{traceId}", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetentionEnvironmentOverride_TakesPrecedence()
    {
        var settings = Resolve(
            """
            {
              "EngineSettings": {
                "Retention": { "BatchSize": 500 }
              }
            }
            """,
            envOverrides: new() { ["EngineSettings:Retention:BatchSize"] = "200" }
        );

        Assert.Equal(200, settings.Retention.BatchSize);
    }
}

/// <summary>
/// Helper to convert a JSON string to a stream for <c>ConfigurationBuilder.AddJsonStream</c>.
/// </summary>
internal static class JsonStreamHelper
{
    public static Stream ToJsonStream(this string json) => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
}
