using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Infrastructure.Models;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Repository.Models.AppScope;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Enums;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Models;
using Altinn.Studio.Designer.ViewModels.Request;
using Altinn.Studio.Designer.ViewModels.Response;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Rest.TransientFaultHandling;
using Moq;
using Newtonsoft.Json;
using Xunit;

namespace Designer.Tests.Services;

public class ReleaseServiceTest
{
    private readonly Mock<IHttpContextAccessor> _httpContextAccessor;
    private readonly Mock<IReleaseRepository> _releaseRepository;
    private readonly Mock<IAppScopesService> _appScopesService;
    private const string Spec = """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}}""";
    private const string Sha = "eec136ac2d31cf984d2053df79f181b99c3b4db5";

    private readonly Mock<IReleaseAcceptor> _releaseAcceptor = new();
    private readonly Mock<IApplicationMetadataService> _applicationMetadataService = new(MockBehavior.Strict);
    private readonly Mock<IAzureDevOpsBuildClient> _azureDevOpsBuildClient;
    private readonly Mock<IApiKeyService> _apiKeyService;
    private readonly GeneralSettings _generalSettings;
    private readonly FakeTimeProvider _fakeTimeProvider = new();
    private readonly string _org = "udi";
    private readonly string _app = "kjaerestebesok";
    private const string ExpectedDefaultMaskinportenScopes =
        "[\"altinn:serviceowner\",\"altinn:serviceowner/instances.read\",\"altinn:serviceowner/instances.write\"]";
    private static readonly List<string> ExpectedDefaultMaskinportenScopeList =
    [
        DefaultMaskinportenScopes.ServiceOwner,
        DefaultMaskinportenScopes.ServiceOwnerInstancesRead,
        DefaultMaskinportenScopes.ServiceOwnerInstancesWrite,
    ];

    public ReleaseServiceTest()
    {
        _httpContextAccessor = AuthenticationUtil.GetAuthenticatedHttpContextAccessor();
        _releaseRepository = new Mock<IReleaseRepository>();
        _appScopesService = new Mock<IAppScopesService>();
        _azureDevOpsBuildClient = new Mock<IAzureDevOpsBuildClient>();
        _apiKeyService = new Mock<IApiKeyService>();
        _generalSettings = new GeneralSettings();

        _releaseAcceptor
            .Setup(r =>
                r.Accept(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new AcceptedCommit(Sha, AcceptedReleases.Of("8.11.0")));
        _applicationMetadataService
            .Setup(s =>
                s.GetApplicationMetadataJsonFromSpecificReference(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync("{}");
    }

    [Fact]
    public async Task CreateAsync_PassesTheRuntimeVersionAndBaseImageLineToTheBuildAndRecordsTheRuntimeVersion()
    {
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };
        _releaseAcceptor
            .Setup(r => r.Accept(_org, _app, releaseEntity.TargetCommitish, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcceptedCommit(Sha, AcceptedReleases.Of("9.0.0", dockerfile: false)));
        _releaseRepository
            .Setup(r =>
                r.Get(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<List<string>>()
                )
            )
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        await CreateReleaseService().CreateAsync(releaseEntity);

        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p =>
                        p.AppRuntimeVersion == "9"
                        && p.AppFormsAppLibraryVersion == "9.0.0"
                        && p.AppSpec == Spec
                        && p.AppFormsAppBaseImageLine == "9-11.0"
                    ),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _releaseRepository.Verify(
            r =>
                r.Create(
                    It.Is<ReleaseEntity>(release =>
                        release.BuildInputs.ReleaseRecord["studio.altinn.app-runtime.version"] == "9"
                        && release.BuildInputs.ReleaseRecord["studio.altinn.forms-app.library.version"] == "9.0.0"
                        && release.BuildInputs.ReleaseRecord["studio.altinn.app.spec"] == Spec
                    )
                ),
            Times.Once
        );
    }

    // A branch can move between accepting the release and building it, so both use the commit it names when accepted.
    [Fact]
    public async Task CreateAsync_BuildsAndRecordsTheCommitTheTargetNamed()
    {
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "master",
            Org = _org,
            App = _app,
        };
        _releaseAcceptor
            .Setup(r => r.Accept(_org, _app, "master", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcceptedCommit(Sha, AcceptedReleases.Of("9.0.0")));
        _releaseRepository
            .Setup(r =>
                r.Get(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<List<string>>()
                )
            )
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        await CreateReleaseService().CreateAsync(releaseEntity);

        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    // The app has its own Dockerfile, so the build gets no line.
                    It.Is<QueueBuildParameters>(p =>
                        p.AppCommitId == Sha && p.AppFormsAppBaseImageLine == string.Empty
                    ),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _releaseRepository.Verify(
            r => r.Create(It.Is<ReleaseEntity>(release => release.TargetCommitish == Sha)),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_PassesAReleaseWithoutRuntimeVersionToTheBuildWithoutSpec()
    {
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };
        _releaseRepository
            .Setup(r =>
                r.Get(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<List<string>>()
                )
            )
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        await CreateReleaseService().CreateAsync(releaseEntity);

        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p =>
                        p.AppRuntimeVersion == string.Empty
                        && p.AppFormsAppLibraryVersion == "8.11.0"
                        && p.AppSpec == string.Empty
                        && p.AppFormsAppBaseImageLine == string.Empty
                    ),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _releaseRepository.Verify(
            r =>
                r.Create(
                    It.Is<ReleaseEntity>(release =>
                        release.BuildInputs.ReleaseRecord.Count == 1
                        && release.BuildInputs.ReleaseRecord["studio.altinn.forms-app.library.version"] == "8.11.0"
                    )
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_DoesNotQueueABuildWhenTheRuntimeVersionIsUnclear()
    {
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };
        _releaseAcceptor
            .Setup(r => r.Accept(_org, _app, releaseEntity.TargetCommitish, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ReleaseRefusedException(ReleaseErrorCodes.RuntimeVersionUnclear, []));
        _releaseRepository
            .Setup(r =>
                r.Get(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<List<string>>()
                )
            )
            .ReturnsAsync(new List<ReleaseEntity>());

        await Assert.ThrowsAsync<ReleaseRefusedException>(() => CreateReleaseService().CreateAsync(releaseEntity));

        _azureDevOpsBuildClient.Verify(
            b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task CreateAsync_OK()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync((AppScopesEntity)null);

        ReleaseService releaseService = CreateReleaseService();

        // Act
        ReleaseEntity result = await releaseService.CreateAsync(releaseEntity);

        // Assert
        Assert.NotNull(result);

        var properties = result.GetType().GetProperties();
        foreach (var property in properties)
        {
            Assert.NotNull(property.GetValue(result));
        }

        _releaseRepository.Verify(
            r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult),
            Times.Once
        );
        _releaseRepository.Verify(r => r.Create(It.IsAny<ReleaseEntity>()), Times.Once);
        _azureDevOpsBuildClient.Verify(
            b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_Exception()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(GetReleases("createdRelease.json"));
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync((AppScopesEntity)null);

        ReleaseService releaseService = CreateReleaseService();

        // Act
        HttpRequestWithStatusException resultException = null;
        try
        {
            await releaseService.CreateAsync(releaseEntity);
        }
        catch (HttpRequestWithStatusException e)
        {
            resultException = e;
        }

        // Assert
        Assert.NotNull(resultException);
        Assert.Equal(HttpStatusCode.Conflict, resultException.StatusCode);
    }

    [Fact]
    public async Task GetAsync_OK()
    {
        // Arrange
        _releaseRepository
            .Setup(r => r.Get(_org, _app, It.IsAny<DocumentQueryModel>()))
            .ReturnsAsync(GetReleases("completedReleases.json"));

        ReleaseService releaseService = CreateReleaseService();

        // Act
        SearchResults<ReleaseEntity> results = await releaseService.GetAsync(_org, _app, new DocumentQueryModel());

        // Assert
        Assert.Equal(5, results.Results.Count());
        _releaseRepository.Verify(r => r.Get(_org, _app, It.IsAny<DocumentQueryModel>()), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_OK()
    {
        // Arrange
        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("createdRelease.json"));
        _releaseRepository.Setup(r => r.Update(It.IsAny<ReleaseEntity>())).Returns(Task.CompletedTask);

        ReleaseService releaseService = CreateReleaseService();

        _azureDevOpsBuildClient
            .Setup(adob => adob.Get(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First().Build);

        // Act
        await releaseService.UpdateAsync(GetReleases("createdRelease.json").First().Build.Id, "ttd");

        // Assert
        _releaseRepository.Verify(r => r.Get(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        _releaseRepository.Verify(r => r.Update(It.IsAny<ReleaseEntity>()), Times.Once);
    }

    private static List<ReleaseEntity> GetReleases(string filename)
    {
        string unitTestFolder = Path.GetDirectoryName(new Uri(typeof(ReleaseServiceTest).Assembly.Location).LocalPath);
        string path = Path.Combine(unitTestFolder, "..", "..", "..", "_TestData", "ReleasesCollection", filename);
        if (File.Exists(path))
        {
            string releases = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<List<ReleaseEntity>>(releases);
        }

        return null;
    }

    private static Build GetBuild()
    {
        return new Build
        {
            Id = 1,
            Status = BuildStatus.None,
            StartTime = DateTime.Now,
        };
    }

    private static AzureDevOpsSettings GetAzureDevOpsSettings()
    {
        return new AzureDevOpsSettings
        {
            BaseUri = "https://dev.azure.com/brreg/altinn-studio/_apis/",
            BuildDefinitionId = 69,
        };
    }

    private ReleaseService CreateReleaseService()
    {
        return new ReleaseService(
            _httpContextAccessor.Object,
            _azureDevOpsBuildClient.Object,
            _releaseRepository.Object,
            _appScopesService.Object,
            _releaseAcceptor.Object,
            AcceptedReleases.Contract,
            _applicationMetadataService.Object,
            GetAzureDevOpsSettings(),
            _generalSettings,
            _apiKeyService.Object,
            _fakeTimeProvider
        );
    }

    private void SetupAppLibVersion(string version, bool includeUtf8Bom = false)
    {
        _releaseAcceptor
            .Setup(r =>
                r.Accept(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new AcceptedCommit(Sha, AcceptedReleases.Of(version, includeUtf8Bom)));
    }

    [Theory]
    [InlineData(null, "master")]
    [InlineData("feature/new-layout", "feature/new-layout")]
    public async Task CreateAsync_WithAppStatus_CommitsTheStatusToTheBuiltBranch_AndBuildsThatCommit(
        string branch,
        string expectedBranch
    )
    {
        // Arrange
        const string BaseCommitId = "eec136ac2d31cf984d2053df79f181b99c3b4db5";
        const string StatusCommitId = "5b0e8d6f1c2a3b4c5d6e7f8091a2b3c4d5e6f708";
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = BaseCommitId,
            Branch = branch,
            Org = _org,
            App = _app,
        };
        SetupSuccessfulBuild();
        _applicationMetadataService
            .Setup(s =>
                s.CommitAppStatusAsync(
                    _org,
                    _app,
                    expectedBranch,
                    BaseCommitId,
                    AppStatus.Completed,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(StatusCommitId);
        _releaseAcceptor
            .Setup(r => r.Accept(_org, _app, StatusCommitId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcceptedCommit(StatusCommitId, AcceptedReleases.Of("8.11.0")));

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity, AppStatus.Completed);

        // Assert
        _applicationMetadataService.Verify(
            s =>
                s.CommitAppStatusAsync(
                    _org,
                    _app,
                    expectedBranch,
                    BaseCommitId,
                    AppStatus.Completed,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.AppCommitId == StatusCommitId),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _releaseRepository.Verify(
            r =>
                r.Create(
                    It.Is<ReleaseEntity>(release =>
                        release.TargetCommitish == StatusCommitId && release.AppStatus == AppStatus.Completed
                    )
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_WithoutAppStatus_BuildsTheRequestedCommit()
    {
        // Arrange
        const string BaseCommitId = "eec136ac2d31cf984d2053df79f181b99c3b4db5";
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = BaseCommitId,
            Org = _org,
            App = _app,
        };
        SetupSuccessfulBuild();

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _applicationMetadataService.Verify(
            s =>
                s.CommitAppStatusAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.AppCommitId == BaseCommitId),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData("""{"status": "Completed"}""", AppStatus.Completed)]
    [InlineData("""{"status": "UnderDevelopment"}""", AppStatus.UnderDevelopment)]
    [InlineData("""{"status": "Deprecated"}""", AppStatus.Deprecated)]
    [InlineData("""{"status": "completed"}""", AppStatus.Completed)]
    [InlineData("""{"status": null}""", null)]
    [InlineData("{}", null)]
    public async Task CreateAsync_WithoutAppStatus_StoresTheCommittedStatusOnTheRelease(
        string appMetadataJson,
        AppStatus? expectedAppStatus
    )
    {
        // Arrange
        const string BaseCommitId = "eec136ac2d31cf984d2053df79f181b99c3b4db5";
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = BaseCommitId,
            Org = _org,
            App = _app,
        };
        SetupSuccessfulBuild();
        _applicationMetadataService
            .Setup(s => s.GetApplicationMetadataJsonFromSpecificReference(_org, _app, BaseCommitId))
            .ReturnsAsync(appMetadataJson);

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _releaseRepository.Verify(
            r => r.Create(It.Is<ReleaseEntity>(release => release.AppStatus == expectedAppStatus)),
            Times.Once
        );
    }

    [Theory]
    [InlineData("""{"status": "Done"}""", "Done")]
    [InlineData("""{"status": "Withdrawn"}""", "Withdrawn")]
    [InlineData("""{"status": "1"}""", "1")]
    [InlineData("""{"status": 123}""", "123")]
    [InlineData("""{"Id": "ttd/app", "Status": "Done"}""", "Done")]
    [InlineData("""{"id": "ttd/app", "Status": "Withdrawn"}""", "Withdrawn")]
    [InlineData("""{"Id": "ttd/app", "status": "Done"}""", "Done")]
    [InlineData("""{"id": "ttd/app", "Status": "Completed", "status": "Withdrawn"}""", "Withdrawn")]
    [InlineData("""{"id": "ttd/app", "Status": "Done", "status": "Completed"}""", "Done")]
    public async Task CreateAsync_WithoutAppStatus_WhenTheCommittedStatusIsInvalid_RefusesTheRelease(
        string appMetadataJson,
        string expectedValue
    )
    {
        // Arrange
        const string BaseCommitId = "eec136ac2d31cf984d2053df79f181b99c3b4db5";
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = BaseCommitId,
            Org = _org,
            App = _app,
        };
        SetupSuccessfulBuild();
        _applicationMetadataService
            .Setup(s => s.GetApplicationMetadataJsonFromSpecificReference(_org, _app, BaseCommitId))
            .ReturnsAsync(appMetadataJson);

        ReleaseService releaseService = CreateReleaseService();

        // Act
        ReleaseRefusedException exception = await Assert.ThrowsAsync<ReleaseRefusedException>(() =>
            releaseService.CreateAsync(releaseEntity)
        );

        // Assert
        Assert.Equal(ReleaseErrorCodes.AppStatusInvalid, exception.Code);
        ReleaseProblem problem = Assert.Single(exception.Problems);
        Assert.Equal("InvalidAppStatus", problem.Kind);
        Assert.Equal("App/config/applicationmetadata.json", problem.Values["file"]);
        Assert.Equal(expectedValue, problem.Values["value"]);
        Assert.Equal(
            ["UnderDevelopment", "Completed", "Deprecated"],
            Assert.IsAssignableFrom<IEnumerable<string>>(problem.Values["allowed"])
        );
        _azureDevOpsBuildClient.Verify(
            b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        _apiKeyService.VerifyNoOtherCalls();
        _releaseRepository.Verify(r => r.Create(It.IsAny<ReleaseEntity>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WithoutAppStatus_WhenTheStatusCannotBeRead_DoesNotBuild()
    {
        // Arrange
        const string BaseCommitId = "eec136ac2d31cf984d2053df79f181b99c3b4db5";
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = BaseCommitId,
            Org = _org,
            App = _app,
        };
        SetupSuccessfulBuild();
        _applicationMetadataService
            .Setup(s => s.GetApplicationMetadataJsonFromSpecificReference(_org, _app, BaseCommitId))
            .ThrowsAsync(new InvalidOperationException("Invalid JSON input"));

        ReleaseService releaseService = CreateReleaseService();

        // Act and assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => releaseService.CreateAsync(releaseEntity));
        _azureDevOpsBuildClient.Verify(
            b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        _releaseRepository.Verify(r => r.Create(It.IsAny<ReleaseEntity>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WithAppStatus_WhenReleaseAlreadyExists_DoesNotCommitTheStatus()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };
        _releaseRepository
            .Setup(r =>
                r.Get(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<List<string>>()
                )
            )
            .ReturnsAsync(new List<ReleaseEntity> { new() });

        ReleaseService releaseService = CreateReleaseService();

        // Act
        HttpRequestWithStatusException exception = await Assert.ThrowsAsync<HttpRequestWithStatusException>(() =>
            releaseService.CreateAsync(releaseEntity, AppStatus.Completed)
        );

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        _applicationMetadataService.VerifyNoOtherCalls();
    }

    private void SetupSuccessfulBuild()
    {
        _releaseRepository
            .Setup(r =>
                r.Get(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<List<string>>()
                )
            )
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync((ReleaseEntity release) => release);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());
        _appScopesService
            .Setup(r => r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AppScopesEntity)null);
    }

    [Fact]
    public async Task CreateAsync_WithAppScopes_PassesScopesToQueueBuildParameters()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        var appScopes = new AppScopesEntity
        {
            Org = _org,
            App = _app,
            Scopes = new HashSet<MaskinPortenScopeEntity>
            {
                new()
                {
                    Scope = DefaultMaskinportenScopes.ServiceOwner,
                    Description = "Brukes til å indikere at klienten er et tjenesteeiersystem.",
                },
                new()
                {
                    Scope = DefaultMaskinportenScopes.ServiceOwnerInstancesRead,
                    Description = "Klienter kan lese data knyttet til alle appene til tjenesteeieren.",
                },
                new()
                {
                    Scope = DefaultMaskinportenScopes.ServiceOwnerInstancesWrite,
                    Description = "Klienter kan skrive data for alle deres apper.",
                },
            },
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync(appScopes);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _appScopesService.Verify(
            r =>
                r.AddDefaultMaskinportenScopesAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.AppMaskinportenScopes == ExpectedDefaultMaskinportenScopes),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _releaseRepository.Verify(
            r =>
                r.Create(
                    It.Is<ReleaseEntity>(release =>
                        release.BuildInputs.MaskinportenScopes.SequenceEqual(ExpectedDefaultMaskinportenScopeList)
                    )
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_WithEmptyAppScopes_PassesEmptyArray()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        var appScopes = new AppScopesEntity
        {
            Org = _org,
            App = _app,
            Scopes = new HashSet<MaskinPortenScopeEntity>(),
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync(appScopes);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _appScopesService.Verify(
            r =>
                r.AddDefaultMaskinportenScopesAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.AppMaskinportenScopes == "[]"),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _releaseRepository.Verify(
            r => r.Create(It.Is<ReleaseEntity>(release => release.BuildInputs.MaskinportenScopes.Count == 0)),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_WithNullAppScopes_PassesEmptyArray()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync((AppScopesEntity)null);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _appScopesService.Verify(
            r =>
                r.AddDefaultMaskinportenScopesAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.AppMaskinportenScopes == "[]"),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _releaseRepository.Verify(
            r => r.Create(It.Is<ReleaseEntity>(release => release.BuildInputs.MaskinportenScopes.Count == 0)),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_WithUtf8BomAppLibVersion9PreviewAndNullAppScopes_AddsDefaultMaskinportenScopes()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync((AppScopesEntity)null);
        var defaultAppScopes = new AppScopesEntity
        {
            Org = _org,
            App = _app,
            Scopes = new HashSet<MaskinPortenScopeEntity>
            {
                new() { Scope = DefaultMaskinportenScopes.ServiceOwner },
                new() { Scope = DefaultMaskinportenScopes.ServiceOwnerInstancesRead },
                new() { Scope = DefaultMaskinportenScopes.ServiceOwnerInstancesWrite },
            },
        };
        _appScopesService
            .Setup(r =>
                r.AddDefaultMaskinportenScopesAsync(It.IsAny<AltinnRepoEditingContext>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(defaultAppScopes);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());
        SetupAppLibVersion("9.0.0-preview.1", includeUtf8Bom: true);

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _appScopesService.Verify(
            r =>
                r.AddDefaultMaskinportenScopesAsync(
                    It.Is<AltinnRepoEditingContext>(context =>
                        context.Org == _org && context.Repo == _app && context.Developer == "testUser"
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p =>
                        p.AppMaskinportenScopes.Contains(DefaultMaskinportenScopes.ServiceOwner)
                        && p.AppMaskinportenScopes.Contains(DefaultMaskinportenScopes.ServiceOwnerInstancesRead)
                        && p.AppMaskinportenScopes.Contains(DefaultMaskinportenScopes.ServiceOwnerInstancesWrite)
                    ),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_WithAppLibVersion9AndExistingDefaultMaskinportenScopes_DoesNotAddDefaults()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        var appScopes = new AppScopesEntity
        {
            Org = _org,
            App = _app,
            Scopes = new HashSet<MaskinPortenScopeEntity>
            {
                new() { Scope = DefaultMaskinportenScopes.ServiceOwner },
                new() { Scope = DefaultMaskinportenScopes.ServiceOwnerInstancesRead },
                new() { Scope = DefaultMaskinportenScopes.ServiceOwnerInstancesWrite },
            },
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync(appScopes);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());
        SetupAppLibVersion("9.0.0");

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _appScopesService.Verify(
            r =>
                r.AddDefaultMaskinportenScopesAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task CreateAsync_WithAppLibVersion83AndNullAppScopes_PassesEmptyArray()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync((AppScopesEntity)null);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());
        SetupAppLibVersion("8.3.0");

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _appScopesService.Verify(
            r =>
                r.AddDefaultMaskinportenScopesAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.AppMaskinportenScopes == "[]"),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_WithoutAnExactAppLibVersionAndNullAppScopes_PassesEmptyArray()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync((AppScopesEntity)null);
        SetupAppLibVersion("8.*");
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _appScopesService.Verify(
            r =>
                r.AddDefaultMaskinportenScopesAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.AppMaskinportenScopes == "[]"),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_WithStudioOidcEnabled_UsesApiKeyAndAuthHeader()
    {
        // Arrange
        ReleaseEntity releaseEntity = new()
        {
            TagName = "1",
            Name = "1",
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };

        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        _releaseRepository
            .Setup(r => r.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), buildStatus, buildResult))
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _appScopesService
            .Setup(r =>
                r.GetAppScopesAsync(It.IsAny<AltinnRepoContext>(), It.IsAny<System.Threading.CancellationToken>())
            )
            .ReturnsAsync((AppScopesEntity)null);
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        string expectedApiKey = "generated-api-key";
        _apiKeyService
            .Setup(s =>
                s.CreateAsync(
                    It.IsAny<string>(),
                    It.Is<string>(n => n.StartsWith("release-")),
                    Altinn.Studio.Designer.Models.ApiKey.ApiKeyType.System,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((expectedApiKey, new Altinn.Studio.Designer.Models.ApiKey.ApiKey()));

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(releaseEntity);

        // Assert
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p =>
                        p.AppDeployToken == expectedApiKey && p.AppAuthHeaderName == "X-Api-Key"
                    ),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        _apiKeyService.Verify(
            s =>
                s.CreateAsync(
                    It.IsAny<string>(),
                    It.Is<string>(n => n.StartsWith("release-")),
                    Altinn.Studio.Designer.Models.ApiKey.ApiKeyType.System,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_TwoReleasesAtTheSameTime_CreateApiKeysWithDifferentNames()
    {
        // Arrange
        _releaseRepository
            .Setup(r =>
                r.Get(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<List<string>>()
                )
            )
            .ReturnsAsync(new List<ReleaseEntity>());
        _releaseRepository
            .Setup(r => r.Create(It.IsAny<ReleaseEntity>()))
            .ReturnsAsync(GetReleases("createdRelease.json").First());
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        List<string> apiKeyNames = [];
        _apiKeyService
            .Setup(s =>
                s.CreateAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    Altinn.Studio.Designer.Models.ApiKey.ApiKeyType.System,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    string _,
                    string name,
                    Altinn.Studio.Designer.Models.ApiKey.ApiKeyType _,
                    DateTimeOffset _,
                    string _,
                    CancellationToken _
                ) => apiKeyNames.Add(name)
            )
            .ReturnsAsync(("generated-api-key", new Altinn.Studio.Designer.Models.ApiKey.ApiKey()));

        ReleaseService releaseService = CreateReleaseService();

        // Act
        await releaseService.CreateAsync(CreateReleaseEntity("1"));
        await releaseService.CreateAsync(CreateReleaseEntity("2"));

        // Assert
        Assert.Equal(2, apiKeyNames.Count);
        Assert.All(apiKeyNames, name => Assert.StartsWith("release-", name));
        Assert.NotEqual(apiKeyNames[0], apiKeyNames[1]);
    }

    private ReleaseEntity CreateReleaseEntity(string tagName) =>
        new()
        {
            TagName = tagName,
            Name = tagName,
            Body = "test-app",
            TargetCommitish = "eec136ac2d31cf984d2053df79f181b99c3b4db5",
            Org = _org,
            App = _app,
        };
}
