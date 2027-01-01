using System.Text;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.ExternalApi;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Internal.App;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Tests.Internal.App;

public sealed class AppFilesHostedServiceTests : IDisposable
{
    private readonly DirectoryInfo _appDir = Directory.CreateTempSubdirectory("AppFilesHostedService-");
    private readonly FakeTimeProvider _timeProvider = new();
    private DateTime _lastWriteTimeUtc = DateTime.UtcNow;

    public void Dispose() => _appDir.Delete(recursive: true);

    private void WriteFile(string relativePath, string content)
    {
        string path = Path.Join(_appDir.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        // Some file systems only keep whole seconds, so move the clock on to make every write visible in the stamp
        _lastWriteTimeUtc = _lastWriteTimeUtc.AddMinutes(1);
        File.SetLastWriteTimeUtc(path, _lastWriteTimeUtc);
    }

    private (AppFilesAccessor Accessor, AppFilesHostedService Service) Start(
        string environment = "Development",
        ILogger<AppFilesHostedService>? logger = null,
        IFrontendFeatures? frontendFeatures = null,
        IExternalApiFactory? externalApiFactory = null,
        AppFilesAccessor? accessor = null
    )
    {
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns(environment);
        env.SetupGet(e => e.ContentRootPath).Returns(_appDir.FullName);
        // Tests that don't poll the disk give the service an accessor of files in memory
        accessor ??= new AppFilesAccessor(AppFilesLoader.Load(_appDir.FullName));
        return (
            accessor,
            new AppFilesHostedService(
                accessor,
                env.Object,
                logger ?? NullLogger<AppFilesHostedService>.Instance,
                _timeProvider,
                frontendFeatures,
                externalApiFactory
            )
        );
    }

    [Fact]
    public async Task Starting_parses_the_application_metadata_with_the_runtime_values()
    {
        var frontendFeatures = new Mock<IFrontendFeatures>();
        frontendFeatures.Setup(f => f.GetDictionary()).Returns(new Dictionary<string, bool> { ["footer"] = true });
        var externalApiFactory = new Mock<IExternalApiFactory>();
        externalApiFactory.Setup(f => f.GetAllExternalApiIds()).Returns(["api"]);
        var (accessor, service) = Start(
            "Production",
            null,
            frontendFeatures.Object,
            externalApiFactory.Object,
            TestApp.Files().Accessor()
        );
        Assert.Empty(accessor.Parsed.ApplicationMetadata.Features);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        var application = accessor.Parsed.ApplicationMetadata;
        Assert.True(application.Features["footer"]);
        Assert.Equal<string>(["api"], application.ExternalApiIds);
        Assert.Equal("new-instance", application.OnEntry?.Show);
    }

    [Fact]
    public void Changed_feature_flags_parse_the_files_again()
    {
        var flags = new Dictionary<string, bool> { ["footer"] = true };
        var frontendFeatures = new Mock<IFrontendFeatures>();
        // A new dictionary on every read, as an app's own IFrontendFeatures might return
        frontendFeatures.Setup(f => f.GetDictionary()).Returns(() => new Dictionary<string, bool>(flags));
        var (accessor, service) = Start(
            frontendFeatures: frontendFeatures.Object,
            accessor: TestApp.Files().Accessor()
        );
        service.PollFeatures();
        var parsed = accessor.Parsed;

        service.PollFeatures();
        Assert.Same(parsed, accessor.Parsed);

        flags["footer"] = false;
        service.PollFeatures();
        Assert.NotSame(parsed, accessor.Parsed);
        Assert.False(accessor.Parsed.ApplicationMetadata.Features["footer"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Starting_sets_RequiredValidation_from_the_app_settings(bool requiredValidation)
    {
        var accessor = TestApp.Files().Accessor();
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns("Production");
        var service = new AppFilesHostedService(
            accessor,
            env.Object,
            NullLogger<AppFilesHostedService>.Instance,
            _timeProvider,
            appSettings: Microsoft.Extensions.Options.Options.Create(
                new Altinn.App.Core.Configuration.AppSettings { RequiredValidation = requiredValidation }
            )
        );

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(requiredValidation, accessor.RuntimeValues.RequiredValidation);
    }

    [Fact]
    public async Task Feature_flags_that_cannot_be_read_keep_the_snapshot_and_the_polling_goes_on()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        WriteFile("ui/footer.json", """{ "footer": [] }""");
        var fail = false;
        var frontendFeatures = new Mock<IFrontendFeatures>();
        frontendFeatures
            .Setup(f => f.GetDictionary())
            .Returns(() =>
                fail
                    ? throw new InvalidOperationException("broken configuration")
                    : new Dictionary<string, bool> { ["footer"] = true }
            );
        var logger = new FakeLogger<AppFilesHostedService>();
        var (accessor, service) = Start(logger: logger, frontendFeatures: frontendFeatures.Object);
        await service.StartAsync(CancellationToken.None);
        var parsed = accessor.Parsed;

        fail = true;
        service.PollFeatures();
        Assert.Same(parsed, accessor.Parsed);
        Assert.Contains(logger.Collector.GetSnapshot(), r => r.Exception?.Message == "broken configuration");

        // The loop polls the files after the flags failed
        WriteFile("ui/footer.json", """{ "footer": [1] }""");
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Reloaded, await NextOutcomeAfterChange(service));
        Assert.True(accessor.Parsed.ApplicationMetadata.Features["footer"]);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void A_poll_replaces_the_snapshot_only_when_the_files_changed()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        WriteFile("ui/footer.json", """{ "footer": [] }""");
        var (accessor, service) = Start();
        var initial = accessor.Current;

        Assert.Equal(AppFilesHostedService.ReloadOutcome.Unchanged, service.Poll());
        Assert.Same(initial, accessor.Current);

        WriteFile("ui/footer.json", """{ "footer": [1] }""");
        WriteFile("options/land.json", "[]");
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Reloaded, service.Poll());

        Assert.Equal("""{ "footer": [1] }""", Footer(accessor));
        Assert.Equal(["land"], accessor.Current.GetOptionIds());
        // The previous snapshot is untouched, so a request that is using it sees consistent files
        Assert.Equal("""{ "footer": [] }""", Encoding.UTF8.GetString(initial.Ui.Footer!.Value.Span));
    }

    [Fact]
    public void A_broken_change_keeps_the_previous_snapshot_and_is_not_retried_until_the_files_change_again()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        WriteFile("ui/footer.json", """{ "footer": [] }""");
        var (accessor, service) = Start();

        WriteFile("ui/footer.json", """{ "footer": [ }""");
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Failed, service.Poll());
        Assert.Equal("""{ "footer": [] }""", Footer(accessor));

        // The same broken state is not retried, so the log is not spammed on every poll
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Unchanged, service.Poll());

        WriteFile("ui/footer.json", """{ "footer": [2] }""");
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Reloaded, service.Poll());
        Assert.Equal("""{ "footer": [2] }""", Footer(accessor));
    }

    [Fact]
    public void Deleting_the_application_metadata_file_keeps_the_previous_snapshot()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        var (accessor, service) = Start();

        File.Delete(Path.Join(_appDir.FullName, "config/applicationmetadata.json"));

        Assert.Equal(AppFilesHostedService.ReloadOutcome.Failed, service.Poll());
        Assert.Equal(
            """{ "id": "ttd/app", "org": "ttd" }""",
            Encoding.UTF8.GetString(accessor.Current.ApplicationMetadata.Span)
        );
    }

    [Fact]
    public async Task Singleton_services_see_the_reloaded_files()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd", "title": { "nb": "Før" } }""");
        WriteFile("options/land.json", """[{ "value": "NO", "label": "Norge" }]""");
        var (accessor, service) = Start();
        var appFiles = new AppFilesService(accessor);
        var options = new AppOptionsFileHandler(accessor);
        Assert.Equal("Før", appFiles.ApplicationMetadata.Title["nb"]);
        Assert.Equal("Norge", Assert.Single((await options.ReadOptionsFromFile("land"))!).Label);

        WriteFile(
            "config/applicationmetadata.json",
            """{ "id": "ttd/app", "org": "ttd", "title": { "nb": "Etter" } }"""
        );
        WriteFile("options/land.json", """[{ "value": "SE", "label": "Sverige" }]""");
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Reloaded, service.Poll());

        // IAppFiles serves what was parsed from the snapshot that is current
        Assert.Equal("Etter", appFiles.ApplicationMetadata.Title["nb"]);
        Assert.Equal("Sverige", Assert.Single((await options.ReadOptionsFromFile("land"))!).Label);
    }

    [Fact]
    public async Task The_background_service_polls_on_the_interval()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        WriteFile("ui/footer.json", """{ "footer": [] }""");
        var (accessor, service) = Start();
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(AppFilesHostedService.ReloadOutcome.Unchanged, await NextOutcome(service));

        WriteFile("ui/footer.json", """{ "footer": [1] }""");
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Reloaded, await NextOutcomeAfterChange(service));
        Assert.Equal("""{ "footer": [1] }""", Footer(accessor));

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void A_reload_replaces_the_parsed_files_and_the_current_snapshot_together()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        WriteFile("ui/footer.json", """{ "footer": [] }""");
        var (accessor, service) = Start();
        var initial = accessor.Parsed;

        WriteFile("ui/footer.json", """{ "footer": [1] }""");
        Assert.Equal(AppFilesHostedService.ReloadOutcome.Reloaded, service.Poll());

        Assert.NotSame(initial, accessor.Parsed);
        Assert.Same(accessor.Current, accessor.Parsed.Files);
        Assert.Equal("""{ "footer": [1] }""", Footer(accessor));
    }

    [Fact]
    public async Task Outside_development_the_service_starts_and_never_polls()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        WriteFile("ui/footer.json", """{ "footer": [] }""");
        var (accessor, service) = Start("Production");

        await service.StartAsync(CancellationToken.None);
        WriteFile("ui/footer.json", """{ "footer": [1] }""");
        _timeProvider.Advance(AppFilesHostedService.PollInterval * 5);

        // The poll loop returns at once, which completes the outcomes without a single poll
        await service.Outcomes.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(service.Outcomes.TryRead(out _));
        Assert.Equal("""{ "footer": [] }""", Footer(accessor));

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Starting_logs_nothing_for_a_snapshot_without_diagnostics()
    {
        var logger = new FakeLogger<AppFilesHostedService>();
        var (_, service) = Start("Production", logger, accessor: TestApp.Files().Accessor());

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Empty(logger.Collector.GetSnapshot());
    }

    [Fact]
    public void LogDiagnostics_logs_each_diagnostic_at_its_level()
    {
        // No parser reports diagnostics yet, so the parsed files are built with the test constructor
        var files = TestApp.Files().Load();
        var parsed = new ParsedAppFiles(
            files,
            Immutable.ApplicationMetadata.Parse(files),
            [
                new AppFileDiagnostic(LogLevel.Information, "config/texts/resource.nb.json", "a"),
                new AppFileDiagnostic(LogLevel.Warning, "ui/footer.json", "b"),
            ]
        );
        var logger = new FakeLogger<AppFilesHostedService>();

        AppFilesHostedService.LogDiagnostics(logger, parsed);

        var records = logger.Collector.GetSnapshot();
        Assert.Equal(2, records.Count);
        Assert.Equal([LogLevel.Information, LogLevel.Warning], records.Select(r => r.Level));
        Assert.Equal(["config/texts/resource.nb.json: a", "ui/footer.json: b"], records.Select(r => r.Message));
        var state = records[1].StructuredState ?? throw new InvalidOperationException("No structured state");
        Assert.Contains(new KeyValuePair<string, string?>("file.path", "ui/footer.json"), state);
        Assert.Contains(new KeyValuePair<string, string?>("altinn.app_file.problem", "b"), state);
    }

    private static string Footer(AppFilesAccessor accessor) =>
        Encoding.UTF8.GetString(accessor.Current.Ui.Footer!.Value.Span);

    /// <summary>
    /// Advances the fake clock until the service has polled once. The poll loop starts asynchronously after
    /// StartAsync, so a single advance could happen before the timer exists.
    /// </summary>
    private async Task<AppFilesHostedService.ReloadOutcome> NextOutcome(AppFilesHostedService service)
    {
        var read = service.Outcomes.ReadAsync(CancellationToken.None).AsTask();
        for (int i = 0; i < 200 && !read.IsCompleted; i++)
        {
            _timeProvider.Advance(AppFilesHostedService.PollInterval);
            await Task.WhenAny(read, Task.Delay(25));
        }

        return await read.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Skips polls that ran before the change on disk was made.
    /// </summary>
    private async Task<AppFilesHostedService.ReloadOutcome> NextOutcomeAfterChange(AppFilesHostedService service)
    {
        for (int i = 0; i < 20; i++)
        {
            var outcome = await NextOutcome(service);
            if (outcome != AppFilesHostedService.ReloadOutcome.Unchanged)
            {
                return outcome;
            }
        }

        return AppFilesHostedService.ReloadOutcome.Unchanged;
    }
}
