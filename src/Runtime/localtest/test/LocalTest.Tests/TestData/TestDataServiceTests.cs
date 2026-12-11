using System.Security.Claims;
using System.Text.Json;
using LocalTest.Clients.CdnAltinnOrgs;
using LocalTest.Configuration;
using LocalTest.Services.LocalApp.Implementation;
using LocalTest.Services.LocalApp.Interface;
using LocalTest.Services.TestData;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace LocalTest.Tests.TestData;

public sealed class TestDataServiceTests : IDisposable
{
    private readonly string _root = Path.Join(Path.GetTempPath(), $"localtest-testdata-{Guid.NewGuid():N}");

    [Fact]
    public async Task GetTestData_CallerCancels_CachesNothing()
    {
        var appData = JsonSerializer.Deserialize<AppTestDataModel>(
            """
            {
              "persons": [{ "partyId": 501337, "ssn": "01017001337", "firstName": "Ola", "lastName": "Nordmann", "userId": 1337 }],
              "orgs": [],
              "systems": []
            }
            """,
            LocalAppHttp.JSON_OPTIONS
        );
        var localApp = new Mock<ILocalApp>();
        localApp
            .Setup(app => app.GetTestDataWithMetadata(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(
                (string? _, CancellationToken token) =>
                    token.IsCancellationRequested
                        ? Task.FromCanceled<ILocalApp.TestDataResult>(token)
                        : Task.FromResult(new ILocalApp.TestDataResult(appData, AllAppsHaveData: true))
            );
        var service = CreateService(localApp.Object);

        // Treating the cancellation as a failing app would cache the built-in users alone
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetTestData(new CancellationToken(canceled: true))
        );
        var testData = await service.GetTestData();

        Assert.Contains("1337", testData.Profile.User.Keys);
    }

    [Fact]
    public async Task GetTestData_AppsHaveOwnTestData_HasAPartyForEveryServiceOwner()
    {
        var service = CreateService(AppWithTestData("""{ "persons": [], "orgs": [], "systems": [] }"""));

        var testData = await service.GetTestData();

        var digdir = Assert.Single(testData.Register.Party.Values, party => party.OrgNumber == "991825827");
        Assert.Equal(991825827, digdir.PartyId);
        Assert.Equal("Digitaliseringsdirektoratet", digdir.Name);
        Assert.Contains(testData.Register.Party.Values, party => party.OrgNumber == "974761076");
        Assert.Equal("Skatteetaten", testData.Register.Org["974761076"].Name);
    }

    [Fact]
    public async Task GetTestData_TestDataHasTheServiceOwner_KeepsItsParty()
    {
        var service = CreateService(
            AppWithTestData(
                """
                {
                  "persons": [],
                  "orgs": [{ "partyId": 512345, "orgNumber": "974761076", "name": "Skatt i test" }],
                  "systems": []
                }
                """
            )
        );

        var testData = await service.GetTestData();

        var skd = Assert.Single(testData.Register.Party.Values, party => party.OrgNumber == "974761076");
        Assert.Equal(512345, skd.PartyId);
        Assert.Equal("Skatt i test", skd.Name);
    }

    [Fact]
    public async Task GetTestData_CdnUnreachable_UsesTheTestDataAsItIs()
    {
        var service = CreateService(
            AppWithTestData("""{ "persons": [], "orgs": [], "systems": [] }"""),
            FakeAltinnOrgs.Client(json: null)
        );

        var testData = await service.GetTestData();

        Assert.Empty(testData.Register.Party);
    }

    [Fact]
    public async Task GetTestData_RequestLoggedInToAnApp_SeesOnlyThatAppsTestData()
    {
        var localApp = new Mock<ILocalApp>();
        localApp
            .Setup(app => app.GetTestDataWithMetadata("ttd/app-a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ILocalApp.TestDataResult(Person("Nordmann"), AllAppsHaveData: true));
        localApp
            .Setup(app => app.GetTestDataWithMetadata("ttd/app-b", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ILocalApp.TestDataResult(Person("Salt"), AllAppsHaveData: true));
        var request = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        request.HttpContext.User = LoggedInTo("ttd/app-b");
        var service = CreateService(localApp.Object, httpContextAccessor: request);

        var testData = await service.GetTestData();

        Assert.Equal("Salt", testData.Register.Person.Values.Single().LastName);
    }

    [Fact]
    public async Task GetTestData_PageChoseNoApp_SeesAllApps()
    {
        var localApp = new Mock<ILocalApp>();
        localApp
            .Setup(app => app.GetTestDataWithMetadata(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ILocalApp.TestDataResult(Person("Nordmann"), AllAppsHaveData: true));
        var request = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        request.HttpContext.User = LoggedInTo("ttd/app-b");
        var service = CreateService(localApp.Object, httpContextAccessor: request);

        TestDataApp.Choose(request.HttpContext, appId: null);
        var testData = await service.GetTestData();

        Assert.Equal("Nordmann", testData.Register.Person.Values.Single().LastName);
    }

    private static ClaimsPrincipal LoggedInTo(string appId)
    {
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(TestDataApp.ClaimType, appId)], "test"));
    }

    private static AppTestDataModel Person(string lastName)
    {
        var json = $$"""
            {
              "persons": [{ "partyId": 501337, "ssn": "01017001337", "firstName": "Ola", "lastName": "{{lastName}}", "userId": 1337 }],
              "orgs": [],
              "systems": []
            }
            """;
        return JsonSerializer.Deserialize<AppTestDataModel>(json, LocalAppHttp.JSON_OPTIONS)!;
    }

    private static ILocalApp AppWithTestData(string json)
    {
        var appData = JsonSerializer.Deserialize<AppTestDataModel>(json, LocalAppHttp.JSON_OPTIONS);
        var localApp = new Mock<ILocalApp>();
        localApp
            .Setup(app => app.GetTestDataWithMetadata(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ILocalApp.TestDataResult(appData, AllAppsHaveData: true));
        return localApp.Object;
    }

    private TestDataService CreateService(
        ILocalApp localApp,
        AltinnOrgsClient? orgsClient = null,
        IHttpContextAccessor? httpContextAccessor = null
    )
    {
        orgsClient ??= FakeAltinnOrgs.Client();
        // The built-in test data, empty
        string staticTestData = Path.Join(_root, "testdata");
        foreach (
            string folder in new[]
            {
                "authorization/claims",
                "authorization/partylist",
                "authorization/roles",
                "authorization/systems",
                "Profile/User",
                "Register/Org",
                "Register/Party",
                "Register/Person",
            }
        )
        {
            Directory.CreateDirectory(Path.Join(staticTestData, folder));
        }

        var settings = Options.Create(
            new LocalPlatformSettings
            {
                LocalTestingStorageBasePath = Path.Join(_root, "storage"),
                LocalTestingStaticTestDataPath = staticTestData,
            }
        );
        return new TestDataService(
            localApp,
            new TenorDataRepository(settings),
            settings,
            new MemoryCache(new MemoryCacheOptions()),
            orgsClient,
            httpContextAccessor ?? new HttpContextAccessor(),
            NullLogger<TestDataService>.Instance
        );
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
