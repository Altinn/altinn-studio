using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;


using LocalTest.Configuration;

using LocalTest.Services.TestData;
using Microsoft.AspNetCore.Authorization;

namespace LocalTest.Controllers;

[Route("Home/[controller]/[action]")]
public class DebugUsersController : Controller
{
    private readonly LocalPlatformSettings _localPlatformSettings;
    private readonly TenorDataRepository _tenorDataRepository;
    private readonly TestDataService _testDataService;

    public DebugUsersController(
        IOptions<LocalPlatformSettings> localPlatformSettings,
        TenorDataRepository tenorDataRepository,
        TestDataService testDataService)
    {
        _localPlatformSettings = localPlatformSettings.Value;
        _tenorDataRepository = tenorDataRepository;
        _testDataService = testDataService;
    }

    // Debugging endpoint
    [AllowAnonymous]
    public async Task<IActionResult> LocalTestUsersRaw()
    {
        var localData = await TestDataDiskReader.ReadFromDisk(_localPlatformSettings.LocalTestingStaticTestDataPath);

        return Json(localData);
    }

    /// <summary>
    /// The built-in test users, or with <paramref name="app"/> the test users that app sees.
    /// </summary>
    [AllowAnonymous]
    public async Task<IActionResult> LocalTestUsers([FromQuery] string? app = null, CancellationToken cancellationToken = default)
    {
        var localData = string.IsNullOrWhiteSpace(app)
            ? await TestDataDiskReader.ReadFromDisk(_localPlatformSettings.LocalTestingStaticTestDataPath)
            : await _testDataService.GetTestData(app, cancellationToken);
        var constructedAppData = AppTestDataModel.FromTestDataModel(localData);

        return Json(constructedAppData);
    }

    // Debugging endpoint
    [AllowAnonymous]
    public async Task<IActionResult> LocalTestUsersRoundTrip()
    {
        var localData = await TestDataDiskReader.ReadFromDisk(_localPlatformSettings.LocalTestingStaticTestDataPath);
        var constructedAppData = AppTestDataModel.FromTestDataModel(localData);

        return Json(constructedAppData.GetTestDataModel());
    }

    // Debugging endpoint
    [AllowAnonymous]
    public async Task<IActionResult> ShowTenorUsers()
    {
        var localData = await _tenorDataRepository.GetAppTestDataModel();

        return Json(localData);
    }
}