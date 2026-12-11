using LocalTest.Clients.CdnAltinnOrgs;
using LocalTest.Configuration;
using LocalTest.Services.LocalApp.Interface;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace LocalTest.Services.TestData;

public class TestDataService
{
    private readonly ILocalApp _localApp;
    private readonly TenorDataRepository _tenorDataRepository;
    private readonly IMemoryCache _cache;
    private readonly LocalPlatformSettings _settings;
    private readonly AltinnOrgsClient _orgsClient;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<TestDataService> _logger;

    public TestDataService(ILocalApp localApp, TenorDataRepository tenorDataRepository, IOptions<LocalPlatformSettings> settings, IMemoryCache memoryCache, AltinnOrgsClient orgsClient, IHttpContextAccessor httpContextAccessor, ILogger<TestDataService> logger)
    {
        _localApp = localApp;
        _httpContextAccessor = httpContextAccessor;
        _orgsClient = orgsClient;
        _tenorDataRepository = tenorDataRepository;
        _cache = memoryCache;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>
    /// The test data of the app the current request is for, as <see cref="TestDataApp"/> finds it.
    /// </summary>
    public Task<TestDataModel> GetTestData(CancellationToken cancellationToken = default)
    {
        return GetTestData(TestDataApp.Of(_httpContextAccessor.HttpContext), cancellationToken);
    }

    /// <summary>
    /// The test data <paramref name="appId"/> sees when it runs alone, or that of all running apps when it is null.
    /// </summary>
    public async Task<TestDataModel> GetTestData(string? appId, CancellationToken cancellationToken = default)
    {
        return (await _cache.GetOrCreateAsync(appId is null ? "TEST_DATA" : $"TEST_DATA:{appId}",
            async (entry) =>
            {
                entry.SlidingExpiration = TimeSpan.FromSeconds(5);
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);

                var model = await ReadTestData(appId, cancellationToken);
                await AddServiceOwnerParties(model);
                return model;
            }))!;
    }

    /// <summary>
    /// Apps act as their service owner, so every service owner has a party, in addition to the test data in use.
    /// Without the CDN's list, as when offline, the test data is used as it is.
    /// </summary>
    private async Task AddServiceOwnerParties(TestDataModel model)
    {
        try
        {
            ServiceOwnerParties.AddTo(model, await _orgsClient.GetCdnOrgs());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(e, "Could not get the service owners from the CDN, so they have no parties.");
        }
    }

    private async Task<TestDataModel> ReadTestData(string? appId, CancellationToken cancellationToken)
    {
        var diskModel = await TestDataDiskReader.ReadFromDisk(_settings.LocalTestingStaticTestDataPath);

        try
        {
            var appResult = await _localApp.GetTestDataWithMetadata(appId, cancellationToken);
            if (appResult.Data is not null)
            {
                var appModel = appResult.Data.GetTestDataModel();

                // If ALL apps provided testData, use ONLY that testData (no built-in users)
                // If ANY app lacks testData, merge app data INTO disk data (built-in users included)
                if (appResult.AllAppsHaveData)
                {
                    _logger.LogInformation("Using only app-provided test data (no built-in users)");
                    return appModel;
                }

                _logger.LogInformation("Merging app test data with built-in users");
                TestDataMerger.MergeTestData(appModel, diskModel, "app testData");
                return diskModel;
            }
        }
        // A cancelled caller is not a failing app: falling back here would cache the built-in users alone
        catch (Exception e) when (
            e is HttpRequestException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        )
        {
            _logger.LogInformation(e, "Fetching Test data from app failed.");
        }

        var tenorUsers = await _tenorDataRepository.GetAppTestDataModel();
        if (tenorUsers is not null && !tenorUsers.IsEmpty())
        {
            // Merge tenor users INTO disk data
            var tenorModel = tenorUsers.GetTestDataModel();
            TestDataMerger.MergeTestData(tenorModel, diskModel, "Tenor users");
            return diskModel;
        }

        // Return built-in users (Ola Nordmann, Sofie Salt, etc.) if no other users are available
        return diskModel;
    }

    public void InvalidateCache()
    {
        _cache.Remove("TEST_DATA");
    }
}
