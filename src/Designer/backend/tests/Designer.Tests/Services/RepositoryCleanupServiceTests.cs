using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Middleware.UserRequestSynchronization.Abstractions;
using Altinn.Studio.Designer.Middleware.UserRequestSynchronization.Services;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.Telemetry;
using Designer.Tests.TestAttributes;
using Medallion.Threading;
using Medallion.Threading.FileSystem;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public sealed class RepositoryCleanupServiceTests : IDisposable
{
    private readonly string _rootDirectory = Directory.CreateTempSubdirectory().FullName;
    private readonly DateTimeOffset _now = new(2026, 8, 11, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_KeepsRepositoriesWithARecentFile()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string staleRepository = CreateRepository("stale-app", _now.AddDays(-31));
        string activeRepository = CreateRepository("active-app", _now.AddDays(-31));
        string recentlyModifiedFile = Path.Combine(activeRepository, "App", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(recentlyModifiedFile)!);
        File.WriteAllText(recentlyModifiedFile, "{}");
        File.SetLastWriteTimeUtc(recentlyModifiedFile, _now.AddDays(-1).UtcDateTime);
        string nonGitDirectory = CreateNonGitDirectory("old-files", _now.AddDays(-60));
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.False(Directory.Exists(staleRepository));
        Assert.True(Directory.Exists(activeRepository));
        Assert.True(Directory.Exists(nonGitDirectory));
        Assert.Equal(new RepositoryCleanupResult(1, 1, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DoesNotCountNewPacksAsActivity()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string repositoryPath = CreateRepository("repacked-app", _now.AddDays(-31));
        string packFile = Path.Combine(repositoryPath, ".git", "objects", "pack", "pack-1.pack");
        Directory.CreateDirectory(Path.GetDirectoryName(packFile)!);
        File.WriteAllText(packFile, "");
        File.SetLastWriteTimeUtc(packFile, _now.UtcDateTime);
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.False(Directory.Exists(repositoryPath));
        Assert.Equal(new RepositoryCleanupResult(1, 1, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DoesNotUseParentDirectoryTimestamps()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string repositoryPath = CreateRepository("stale-app", _now.AddDays(-31));
        string organizationPath = Directory.GetParent(repositoryPath)!.FullName;
        string developerPath = Directory.GetParent(organizationPath)!.FullName;
        Directory.SetLastWriteTimeUtc(repositoryPath, _now.UtcDateTime);
        Directory.SetLastWriteTimeUtc(organizationPath, _now.UtcDateTime);
        Directory.SetLastWriteTimeUtc(developerPath, _now.UtcDateTime);
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.False(Directory.Exists(repositoryPath));
        Assert.Equal(new RepositoryCleanupResult(1, 1, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_RechecksFilesAfterAcquiringLock()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string repositoryPath = CreateRepository("became-active", _now.AddDays(-31));
        var context = AltinnRepoEditingContext.FromOrgRepoDeveloper("ttd", "became-active", "test-user");
        var handle = new Mock<IDistributedSynchronizationHandle>();
        var lockService = new Mock<ILockService>();
        lockService
            .Setup(service =>
                service.AcquireRepoUserWideLockAsync(context, It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>())
            )
            .Returns(() =>
            {
                string modifiedWhileWaiting = Path.Combine(repositoryPath, "modified-while-waiting.json");
                File.WriteAllText(modifiedWhileWaiting, "{}");
                File.SetLastWriteTimeUtc(modifiedWhileWaiting, _now.UtcDateTime);
                return new ValueTask<IDistributedSynchronizationHandle>(handle.Object);
            });
        var cleaner = new Mock<IRepositoryDirectoryCleaner>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            cleaner.Object,
            lockService.Object
        );

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.True(Directory.Exists(repositoryPath));
        Assert.Equal(new RepositoryCleanupResult(1, 0, 0, 1, 0, 0), result);
        cleaner.Verify(instance => instance.Delete(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DeletesEmptyOrganizationAndDeveloperDirectories()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string repositoryPath = CreateRepository("only-app", _now.AddDays(-31));
        string organizationPath = Directory.GetParent(repositoryPath)!.FullName;
        string developerPath = Directory.GetParent(organizationPath)!.FullName;
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.False(Directory.Exists(repositoryPath));
        Assert.False(Directory.Exists(organizationPath));
        Assert.False(Directory.Exists(developerPath));
        Assert.True(Directory.Exists(_rootDirectory));
        Assert.Equal(new RepositoryCleanupResult(1, 1, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_StopsAfterConfiguredCandidateLimit()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        settings.RepositoryCleanup.MaxRepositoriesPerRun = 1;
        string firstRepository = CreateRepository("first-app", _now.AddDays(-60));
        string secondRepository = CreateRepository("second-app", _now.AddDays(-45));
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.NotEqual(Directory.Exists(firstRepository), Directory.Exists(secondRepository));
        Assert.Equal(new RepositoryCleanupResult(1, 1, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_RetriesTransientDeleteFailures()
    {
        SchedulingSettings settings = CreateSettings();
        settings.RepositoryCleanup.DeletionRetryDelayMilliseconds = 1;
        TimeProvider timeProvider = TimeProvider.System;
        string repositoryPath = CreateRepository("retry-app", timeProvider.GetUtcNow().AddDays(-31));
        int attempts = 0;
        var cleaner = new Mock<IRepositoryDirectoryCleaner>();
        cleaner
            .Setup(instance => instance.Delete(repositoryPath))
            .Callback(() =>
            {
                attempts++;
                if (attempts < settings.RepositoryCleanup.DeletionRetryAttempts)
                {
                    throw new IOException("Mounted volume is temporarily unavailable.");
                }

                Directory.Delete(repositoryPath, recursive: true);
            });
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, cleaner.Object);

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.Equal(settings.RepositoryCleanup.DeletionRetryAttempts, attempts);
        Assert.False(Directory.Exists(repositoryPath));
        Assert.Equal(new RepositoryCleanupResult(1, 1, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DeletesLeftoversOnceTheirCutoffHasPassed()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string scheduledByTicks = CreateRepository(
            $"old-app_SCHEDULED_FOR_DELETE_{_now.AddHours(-37).UtcTicks}",
            _now.AddDays(-1)
        );
        string scheduledByUtcTime = CreateRepository(
            $"old-gitops_SCHEDULED_FOR_DELETE_{_now.AddHours(-25):yyyyMMddHHmmss}",
            _now.AddDays(-1)
        );
        string scheduledRecently = CreateRepository(
            $"new-app_SCHEDULED_FOR_DELETE_{_now.AddHours(-1).UtcTicks}",
            _now.AddDays(-1)
        );
        string oldBackup = CreateRepository($"old-app_REPLACED_BY_NEW_CLONE_{_now.AddDays(-31).UtcTicks}", _now);
        string recentBackup = CreateRepository($"new-app_REPLACED_BY_NEW_CLONE_{_now.AddDays(-29).UtcTicks}", _now);
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.False(Directory.Exists(scheduledByTicks));
        Assert.False(Directory.Exists(scheduledByUtcTime));
        Assert.True(Directory.Exists(scheduledRecently));
        Assert.False(Directory.Exists(oldBackup));
        Assert.True(Directory.Exists(recentBackup));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 3, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DeletesEmptyParentDirectoriesOfLeftovers()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string leftover = CreateRepository($"app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        string organizationPath = Directory.GetParent(leftover)!.FullName;
        string developerPath = Directory.GetParent(organizationPath)!.FullName;
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        await service.DeleteInactiveRepositoriesAsync();

        Assert.False(Directory.Exists(organizationPath));
        Assert.False(Directory.Exists(developerPath));
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_StopsAfterConfiguredLeftoverLimit()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        settings.RepositoryCleanup.MaxLeftoversPerRun = 1;
        string first = CreateRepository($"first-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        string second = CreateRepository($"second-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.NotEqual(Directory.Exists(first), Directory.Exists(second));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 1, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_LogsLeftoverDeletionFailuresOnce()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        CreateRepository($"first-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        CreateRepository($"second-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        var cleaner = new Mock<IRepositoryDirectoryCleaner>();
        cleaner
            .Setup(instance => instance.Delete(It.IsAny<string>()))
            .Throws(new UnauthorizedAccessException("Access denied."));
        var serviceLogger = new CapturingLogger<RepositoryCleanupService>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            cleaner.Object,
            serviceLogger: serviceLogger
        );

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 2), result);
        LogEntry warning = Assert.Single(serviceLogger.Entries, entry => entry.Level >= LogLevel.Warning);
        Assert.IsType<UnauthorizedAccessException>(warning.Exception);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_WarnsOnceAboutInvalidNamesAndNotAboutLeftovers()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        CreateRepository($"app_SCHEDULED_FOR_DELETE_{_now.AddHours(-1).UtcTicks}", _now.AddDays(-60));
        CreateRepository($"app_REPLACED_BY_NEW_CLONE_{_now.AddDays(-1).UtcTicks}", _now.AddDays(-60));
        string firstInvalidName = CreateRepository("Invalid_Name", _now.AddDays(-60));
        string secondInvalidName = CreateRepository("Another_Invalid_Name", _now.AddDays(-60));
        var sourceLogger = new CapturingLogger<RepositoryCleanupCandidateSource>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            CreateDirectoryCleaner(),
            sourceLogger: sourceLogger
        );

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.True(Directory.Exists(firstInvalidName));
        Assert.True(Directory.Exists(secondInvalidName));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
        LogEntry entry = Assert.Single(sourceLogger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Null(entry.Exception);
        Assert.Contains("Skipped 2 ", entry.Message);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_KeepsTicksLeftoversUntilTheGracePeriodHasPassedInEveryTimeZone()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string leftover = CreateRepository($"app_SCHEDULED_FOR_DELETE_{_now.AddHours(-30).UtcTicks}", _now);
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.True(Directory.Exists(leftover));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DoesNotTouchTheTemplateCache()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string cachedTemplate = Path.Combine(
            _rootDirectory,
            ".template-cache",
            "ttd",
            $"template_SCHEDULED_FOR_DELETE_{_now.AddDays(-2):yyyyMMddHHmmss}"
        );
        Directory.CreateDirectory(cachedTemplate);
        var sourceLogger = new CapturingLogger<RepositoryCleanupCandidateSource>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            CreateDirectoryCleaner(),
            sourceLogger: sourceLogger
        );

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.True(Directory.Exists(cachedTemplate));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
        Assert.Empty(sourceLogger.Entries);
    }

    [SkipOnOsPlatformsTheory("WINDOWS")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteInactiveRepositoriesAsync_DoesNotFollowDeveloperOrOrganizationLinks(bool linkDeveloper)
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string externalDirectory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string externalOrganization = linkDeveloper ? Path.Combine(externalDirectory, "ttd") : externalDirectory;
            string externalLeftover = Path.Combine(
                externalOrganization,
                $"app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2):yyyyMMddHHmmss}"
            );
            string externalRepository = Path.Combine(externalOrganization, "stale-app");
            Directory.CreateDirectory(externalLeftover);
            Directory.CreateDirectory(Path.Combine(externalRepository, ".git"));
            File.SetLastWriteTimeUtc(Path.Combine(externalRepository, ".git"), _now.AddDays(-60).UtcDateTime);
            if (linkDeveloper)
            {
                Directory.CreateSymbolicLink(Path.Combine(_rootDirectory, "test-user"), externalDirectory);
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(_rootDirectory, "test-user"));
                Directory.CreateSymbolicLink(Path.Combine(_rootDirectory, "test-user", "ttd"), externalDirectory);
            }

            RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

            RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

            Assert.True(Directory.Exists(externalLeftover));
            Assert.True(Directory.Exists(externalRepository));
            Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
        }
        finally
        {
            Directory.Delete(externalDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_CountsLeftoverLookalikesAsInvalidNames()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string lookalike = CreateRepository("_REPLACED_BY_NEW_CLONE_1", _now);
        var sourceLogger = new CapturingLogger<RepositoryCleanupCandidateSource>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            CreateDirectoryCleaner(),
            sourceLogger: sourceLogger
        );

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.True(Directory.Exists(lookalike));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
        LogEntry entry = Assert.Single(sourceLogger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Skipped 1 ", entry.Message);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_PutsTheLeftoversStillDueOnTheJobSpan()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        settings.RepositoryCleanup.MaxLeftoversPerRun = 1;
        CreateRepository($"first-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        CreateRepository($"second-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        CreateRepository($"third-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        CreateRepository($"recent-app_SCHEDULED_FOR_DELETE_{_now.AddHours(-1).UtcTicks}", _now);
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());
        using var jobSpan = new Activity("Quartz.Job.Execute").Start();

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 1, 0), result);
        Assert.Equal(2, jobSpan.GetTagItem(ServiceTelemetry.Attributes.RepositoryCleanup.LeftoversRemaining));
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_CountsLeftoversThatFailedToDeleteAsStillDue()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        CreateRepository($"first-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        CreateRepository($"second-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        var cleaner = new Mock<IRepositoryDirectoryCleaner>();
        cleaner.Setup(instance => instance.Delete(It.IsAny<string>())).Throws(new IOException("The folder is in use."));
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, cleaner.Object);
        using var jobSpan = new Activity("Quartz.Job.Execute").Start();

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 2), result);
        Assert.Equal(2, jobSpan.GetTagItem(ServiceTelemetry.Attributes.RepositoryCleanup.LeftoversRemaining));
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DoesNotCountFailedLeftoversTowardTheLimit()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        settings.RepositoryCleanup.MaxLeftoversPerRun = 1;
        string[] leftovers =
        [
            CreateRepository($"first-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now),
            CreateRepository($"second-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now),
        ];
        RepositoryDirectoryCleaner directoryCleaner = CreateDirectoryCleaner();
        int deleteCalls = 0;
        var cleaner = new Mock<IRepositoryDirectoryCleaner>();
        cleaner
            .Setup(instance => instance.Delete(It.IsAny<string>()))
            .Callback<string>(path =>
            {
                deleteCalls++;
                if (deleteCalls == 1)
                {
                    throw new IOException("The folder is in use.");
                }

                directoryCleaner.Delete(path);
            });
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, cleaner.Object);

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 1, 1), result);
        Assert.Single(leftovers, Directory.Exists);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_PutsEachPassCountsOnTheJobSpanWhenCancelled()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        CreateRepository("stale-app", _now.AddDays(-31));
        CreateRepository($"first-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        CreateRepository($"second-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now);
        using var cancellation = new CancellationTokenSource();
        RepositoryDirectoryCleaner directoryCleaner = CreateDirectoryCleaner();
        var cleaner = new Mock<IRepositoryDirectoryCleaner>();
        cleaner
            .Setup(instance => instance.Delete(It.IsAny<string>()))
            .Callback<string>(path =>
            {
                directoryCleaner.Delete(path);
                if (path.Contains("_SCHEDULED_FOR_DELETE_"))
                {
                    cancellation.Cancel();
                }
            });
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, cleaner.Object);
        using var jobSpan = new Activity("Quartz.Job.Execute").Start();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DeleteInactiveRepositoriesAsync(cancellation.Token)
        );

        Assert.Equal(1, jobSpan.GetTagItem(ServiceTelemetry.Attributes.RepositoryCleanup.Deleted));
        Assert.Equal(1, jobSpan.GetTagItem(ServiceTelemetry.Attributes.RepositoryCleanup.LeftoversDeleted));
        Assert.Null(jobSpan.GetTagItem(ServiceTelemetry.Attributes.RepositoryCleanup.LeftoversRemaining));
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_StopsScanningEmptyFoldersWhenCancelled()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        Directory.CreateDirectory(Path.Combine(_rootDirectory, "test-user", "ttd"));
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DeleteInactiveRepositoriesAsync(new CancellationToken(canceled: true))
        );
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_StopsDeletingLeftoversWhenCancelled()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string[] leftovers =
        [
            CreateRepository($"first-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now),
            CreateRepository($"second-app_SCHEDULED_FOR_DELETE_{_now.AddDays(-2).UtcTicks}", _now),
        ];
        using var cancellation = new CancellationTokenSource();
        RepositoryDirectoryCleaner directoryCleaner = CreateDirectoryCleaner();
        var cleaner = new Mock<IRepositoryDirectoryCleaner>();
        cleaner
            .Setup(instance => instance.Delete(It.IsAny<string>()))
            .Callback<string>(path =>
            {
                directoryCleaner.Delete(path);
                cancellation.Cancel();
            });
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, cleaner.Object);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DeleteInactiveRepositoriesAsync(cancellation.Token)
        );

        Assert.Single(leftovers, Directory.Exists);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_DoesNotTouchAConfiguredTemplateCache()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        var templateSettings = new CustomTemplateSettings { Cache = { LocalCacheFolder = "templates" } };
        string cachedTemplate = Path.Combine(
            _rootDirectory,
            "templates",
            "ttd",
            $"template_SCHEDULED_FOR_DELETE_{_now.AddDays(-2):yyyyMMddHHmmss}"
        );
        Directory.CreateDirectory(cachedTemplate);
        var sourceLogger = new CapturingLogger<RepositoryCleanupCandidateSource>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            CreateDirectoryCleaner(),
            sourceLogger: sourceLogger,
            templateSettings: templateSettings
        );

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.True(Directory.Exists(cachedTemplate));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
        Assert.Empty(sourceLogger.Entries);
    }

    [Fact]
    public async Task DeleteInactiveRepositoriesAsync_KeepsRepositoriesModifiedExactlyAtTheCutoff()
    {
        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string repositoryPath = CreateRepository("edge-app", _now.AddDays(-settings.RepositoryCleanup.RetentionDays));
        RepositoryCleanupService service = CreateCleanupService(settings, timeProvider, CreateDirectoryCleaner());

        RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

        Assert.True(Directory.Exists(repositoryPath));
        Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
    }

    [SkipOnOsPlatformsFact("WINDOWS")]
    public async Task DeleteInactiveRepositoriesAsync_StopsReadingARepositoryAtItsFirstRecentFile()
    {
        // The scan reads a folder's files before its subfolders, so it meets the recent file in the repository's
        // root before the subfolder it can't read. The root user is never denied, so the test has nothing to check
        // as root.
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return;
        }

        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string repositoryPath = CreateRepository("active-app", _now.AddDays(-1));
        string unreadableFolder = Path.Combine(repositoryPath, "unreadable");
        Directory.CreateDirectory(unreadableFolder);
        var scannerLogger = new CapturingLogger<RepositoryFileTimestampScanner>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            CreateDirectoryCleaner(),
            scannerLogger: scannerLogger
        );
        File.SetUnixFileMode(unreadableFolder, UnixFileMode.None);
        try
        {
            RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

            Assert.True(Directory.Exists(repositoryPath));
            Assert.Equal(new RepositoryCleanupResult(0, 0, 0, 0, 0, 0), result);
            Assert.Empty(scannerLogger.Entries);
        }
        finally
        {
            File.SetUnixFileMode(
                unreadableFolder,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }

    [SkipOnOsPlatformsFact("WINDOWS")]
    public async Task DeleteInactiveRepositoriesAsync_SkipsFoldersItCannotInspectAndContinues()
    {
        // Without search permission on the developer folder, its organization folders can be listed but not
        // inspected. The root user is never denied, so the test has nothing to check as root.
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return;
        }

        var timeProvider = new FakeTimeProvider(_now);
        SchedulingSettings settings = CreateSettings();
        string unreadableDeveloper = Path.Combine(_rootDirectory, "locked-user");
        Directory.CreateDirectory(Path.Combine(unreadableDeveloper, "ttd"));
        string staleRepository = CreateRepository("stale-app", _now.AddDays(-31));
        var sourceLogger = new CapturingLogger<RepositoryCleanupCandidateSource>();
        RepositoryCleanupService service = CreateCleanupService(
            settings,
            timeProvider,
            CreateDirectoryCleaner(),
            sourceLogger: sourceLogger
        );
        File.SetUnixFileMode(unreadableDeveloper, UnixFileMode.UserRead);
        try
        {
            RepositoryCleanupResult result = await service.DeleteInactiveRepositoriesAsync();

            Assert.False(Directory.Exists(staleRepository));
            Assert.Equal(new RepositoryCleanupResult(1, 1, 0, 0, 0, 0), result);
            Assert.Contains(
                sourceLogger.Entries,
                entry => entry.Level == LogLevel.Warning && entry.Exception is not null
            );
        }
        finally
        {
            File.SetUnixFileMode(
                unreadableDeveloper,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }

    public void Dispose()
    {
        Directory.Delete(_rootDirectory, recursive: true);
    }

    private static SchedulingSettings CreateSettings()
    {
        return new SchedulingSettings
        {
            RepositoryCleanup = new RepositoryCleanupSettings
            {
                Enabled = true,
                RetentionDays = 30,
                MaxRepositoriesPerRun = 50,
                DeletionRetryAttempts = 3,
                DeletionRetryDelayMilliseconds = 1,
                LockTimeoutSeconds = 1,
            },
        };
    }

    private RepositoryCleanupService CreateCleanupService(
        SchedulingSettings settings,
        TimeProvider timeProvider,
        IRepositoryDirectoryCleaner cleaner,
        ILockService lockService = null,
        ILogger<RepositoryCleanupCandidateSource> sourceLogger = null,
        ILogger<RepositoryCleanupService> serviceLogger = null,
        CustomTemplateSettings templateSettings = null,
        ILogger<RepositoryFileTimestampScanner> scannerLogger = null
    )
    {
        if (lockService is null)
        {
            string lockDirectory = Path.Combine(_rootDirectory, "locks");
            Directory.CreateDirectory(lockDirectory);
            var lockProvider = new FileDistributedSynchronizationProvider(new DirectoryInfo(lockDirectory));
            lockService = new LockService(lockProvider);
        }

        var timestampScanner = new RepositoryFileTimestampScanner(
            scannerLogger ?? NullLogger<RepositoryFileTimestampScanner>.Instance
        );
        var candidateSource = new RepositoryCleanupCandidateSource(
            new ServiceRepositorySettings { RepositoryLocation = _rootDirectory },
            templateSettings ?? new CustomTemplateSettings(),
            timestampScanner,
            sourceLogger ?? NullLogger<RepositoryCleanupCandidateSource>.Instance
        );
        var candidateProcessor = new RepositoryCleanupCandidateProcessor(
            settings,
            timeProvider,
            timestampScanner,
            cleaner,
            lockService,
            NullLogger<RepositoryCleanupCandidateProcessor>.Instance
        );
        return new RepositoryCleanupService(
            settings,
            timeProvider,
            candidateSource,
            candidateProcessor,
            serviceLogger ?? NullLogger<RepositoryCleanupService>.Instance
        );
    }

    private RepositoryDirectoryCleaner CreateDirectoryCleaner() =>
        new(new ServiceRepositorySettings { RepositoryLocation = _rootDirectory });

    private string CreateRepository(string repository, DateTimeOffset lastModified)
    {
        string repositoryPath = Path.Combine(_rootDirectory, "test-user", "ttd", repository);
        string gitConfigPath = Path.Combine(repositoryPath, ".git", "config");
        string contentPath = Path.Combine(repositoryPath, "content.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(gitConfigPath)!);
        File.WriteAllText(gitConfigPath, "[core]");
        File.WriteAllText(contentPath, "content");
        File.SetLastWriteTimeUtc(gitConfigPath, lastModified.UtcDateTime);
        File.SetLastWriteTimeUtc(contentPath, lastModified.UtcDateTime);
        return repositoryPath;
    }

    private string CreateNonGitDirectory(string repository, DateTimeOffset lastModified)
    {
        string directoryPath = Path.Combine(_rootDirectory, "test-user", "ttd", repository);
        Directory.CreateDirectory(directoryPath);
        string filePath = Path.Combine(directoryPath, "content.txt");
        File.WriteAllText(filePath, "content");
        File.SetLastWriteTimeUtc(filePath, lastModified.UtcDateTime);
        return directoryPath;
    }

    private sealed record LogEntry(LogLevel Level, Exception Exception, string Message);

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        ) => Entries.Add(new LogEntry(logLevel, exception, formatter(state, exception)));
    }
}
