using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Infrastructure.Models;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.GitOps;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Enums;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Models;
using Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway;
using Altinn.Studio.Designer.TypedHttpClients.Slack;
using Altinn.Studio.Designer.ViewModels.Request;
using Altinn.Studio.Designer.ViewModels.Response;
using Designer.Tests.Telemetry;
using Designer.Tests.Utils;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Newtonsoft.Json;
using Xunit;
using Xunit.Abstractions;

namespace Designer.Tests.Services;

public class DeploymentServiceTest : IDisposable
{
    private readonly AppDeployMetricsRecorder _metrics = new();
    private readonly Mock<IRuntimeGatewayClient> _runtimeGatewayClient = new(MockBehavior.Strict);

    public void Dispose() => _metrics.Dispose();

    private readonly Mock<IHttpContextAccessor> _httpContextAccessor;
    private readonly Mock<IDeploymentRepository> _deploymentRepository;
    private readonly Mock<IDeployEventRepository> _deployEventRepository;
    private readonly Mock<IReleaseRepository> _releaseRepository;
    private readonly Mock<IApplicationInformationService> _applicationInformationService;
    private readonly Mock<IEnvironmentsService> _environementsService;
    private readonly Mock<IAzureDevOpsBuildClient> _azureDevOpsBuildClient;
    private readonly Mock<IPublisher> _mediatrMock;
    private readonly Mock<IGitOpsConfigurationManager> _gitOpsConfigurationManager;
    private readonly GeneralSettings _generalSettings;
    private readonly FakeTimeProvider _fakeTimeProvider;
    private readonly Mock<IApiKeyService> _apiKeyService;
    private readonly Mock<INotificationService> _notificationService;
    private readonly Mock<IHostEnvironment> _hostEnvironment;

    public DeploymentServiceTest(ITestOutputHelper testOutputHelper)
    {
        _httpContextAccessor = AuthenticationUtil.GetAuthenticatedHttpContextAccessor();
        _deploymentRepository = new Mock<IDeploymentRepository>();
        _deployEventRepository = new Mock<IDeployEventRepository>();
        _releaseRepository = new Mock<IReleaseRepository>();
        _environementsService = new Mock<IEnvironmentsService>();
        _azureDevOpsBuildClient = new Mock<IAzureDevOpsBuildClient>();
        _environementsService.Setup(req => req.GetEnvironments()).ReturnsAsync(GetEnvironments("environments.json"));
        _applicationInformationService = new Mock<IApplicationInformationService>();
        _mediatrMock = new Mock<IPublisher>();
        _gitOpsConfigurationManager = new Mock<IGitOpsConfigurationManager>();
        _generalSettings = new GeneralSettings();
        _runtimeGatewayClient
            .Setup(client =>
                client.AppHelmReleaseExists(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AltinnEnvironment>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        _fakeTimeProvider = new FakeTimeProvider();
        _apiKeyService = new Mock<IApiKeyService>();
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
            .ReturnsAsync(("generated-api-key", new Altinn.Studio.Designer.Models.ApiKey.ApiKey()));
        _hostEnvironment = new Mock<IHostEnvironment>();
        _hostEnvironment.Setup(e => e.EnvironmentName).Returns(Environments.Staging);
        _notificationService = new Mock<INotificationService>();
        _notificationService
            .Setup(s =>
                s.NotifyInternalAsync(
                    It.IsAny<string>(),
                    It.IsAny<AltinnEnvironment>(),
                    It.IsAny<NotificationKind>(),
                    It.IsAny<NotificationPayload>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        _notificationService
            .Setup(s =>
                s.NotifyServiceOwnersAsync(
                    It.IsAny<string>(),
                    It.IsAny<AltinnEnvironment>(),
                    It.IsAny<NotificationKind>(),
                    It.IsAny<NotificationPayload>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
    }

    [Theory]
    [InlineData("ttd", "apps-test-tba")]
    [InlineData("ttd", "new-app")]
    public async Task CreateAsync_OK(string org, string app)
    {
        // Arrange
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());
        // Setup get deployments
        _deploymentRepository
            .Setup(r => r.Get(org, app, It.IsAny<DocumentQueryModel>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").Where(d => d.Org == org && d.App == app));

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        DeploymentEntity deploymentEntity = await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        // Assert
        Assert.NotNull(deploymentEntity);
        Assert.NotNull(deploymentEntity.TagName);
        Assert.NotNull(deploymentEntity.EnvName);
        Assert.NotNull(deploymentEntity.Org);
        Assert.NotNull(deploymentEntity.App);

        _releaseRepository.Verify(
            r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Once
        );
        _applicationInformationService.Verify(
            ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _applicationInformationService.Verify(
            ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                ),
            Times.Once
        );
        _azureDevOpsBuildClient.Verify(
            b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
        _deploymentRepository.Verify(r => r.Create(It.IsAny<DeploymentEntity>()), Times.Once);

        _mediatrMock.Verify(
            m =>
                m.Publish(
                    It.Is<DeploymentPipelineQueued>(n =>
                        n.EditingContext.Org == org
                        && n.EditingContext.Repo == app
                        && n.Environment == deploymentModel.EnvName
                        && n.PipelineType == PipelineType.Deploy
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        AssertQueued(org, "deploy", "at23", "manual");
    }

    [Theory]
    [InlineData("ttd", "apps-test-tba")]
    public async Task CreateAsync_QueuesPipelineWithDeploymentIdFromCreatedDeployment(string org, string app)
    {
        // Arrange
        const long DeploymentSequenceNo = 42;
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(
                (DeploymentEntity entity) =>
                {
                    entity.SequenceNo = DeploymentSequenceNo;
                    return entity;
                }
            );

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        // Assert
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(p => p.DeploymentId == DeploymentSequenceNo.ToString()),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAsync_TwoDeploysAtTheSameTime_CreateApiKeysWithDifferentNames()
    {
        // Arrange
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());
        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());
        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync((DeploymentEntity entity) => entity);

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

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
                "ttd",
                "apps-test-tba",
                "testUser",
                "dummyToken"
            );

        // Act
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        // Assert
        Assert.Equal(2, apiKeyNames.Count);
        Assert.All(apiKeyNames, name => Assert.StartsWith("deploy-", name));
        Assert.NotEqual(apiKeyNames[0], apiKeyNames[1]);
    }

    [Theory]
    [InlineData("ttd", "apps-test-tba")]
    public async Task CreateAsync_WhenResourceRegistryPublishFails_ContinuesPipelineAndRecordsFailedEvent(
        string org,
        string app
    )
    {
        // Arrange
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(false, "Validation errors: some error"));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(
                (DeploymentEntity entity) =>
                {
                    entity.SequenceNo = 1;
                    return entity;
                }
            );

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        DeploymentEntity deploymentEntity = await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        // Assert
        Assert.NotNull(deploymentEntity);
        Assert.NotNull(deploymentEntity.Build);

        _deploymentRepository.Verify(r => r.Create(It.IsAny<DeploymentEntity>()), Times.Once);

        _deployEventRepository.Verify(
            r =>
                r.AddBySequenceNoAsync(
                    It.Is<long>(seq => seq == deploymentEntity.SequenceNo),
                    It.Is<DeployEvent>(e => e.EventType == DeployEventType.ResourceRegistryPublishFailed),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        _deployEventRepository.Verify(
            r =>
                r.AddBySequenceNoAsync(
                    It.Is<long>(seq => seq == deploymentEntity.SequenceNo),
                    It.Is<DeployEvent>(e => e.EventType == DeployEventType.PipelineScheduled),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        _azureDevOpsBuildClient.Verify(
            b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ttd", "apps-test-tba")]
    public async Task CreateAsync_WhenResourceRegistryPublishSucceeds_QueuesPipelineAndRecordsBothEvents(
        string org,
        string app
    )
    {
        // Arrange
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(
                (DeploymentEntity entity) =>
                {
                    entity.SequenceNo = 1;
                    return entity;
                }
            );

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        DeploymentEntity deploymentEntity = await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        // Assert
        Assert.NotNull(deploymentEntity);
        Assert.NotNull(deploymentEntity.Build);

        _deployEventRepository.Verify(
            r =>
                r.AddBySequenceNoAsync(
                    It.Is<long>(seq => seq == deploymentEntity.SequenceNo),
                    It.Is<DeployEvent>(e => e.EventType == DeployEventType.ResourceRegistryPublishSucceeded),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _deployEventRepository.Verify(
            r =>
                r.AddBySequenceNoAsync(
                    It.Is<long>(seq => seq == deploymentEntity.SequenceNo),
                    It.Is<DeployEvent>(e => e.EventType == DeployEventType.PipelineScheduled),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        _azureDevOpsBuildClient.Verify(
            b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
        _deploymentRepository.Verify(r => r.Update(It.IsAny<DeploymentEntity>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WithW3cActivity_SetsAlwaysSamplingTag()
    {
        // Arrange
        const string Org = "ttd";
        const string App = "test-app";
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());
        _deploymentRepository
            .Setup(r => r.Get(Org, App, It.IsAny<DocumentQueryModel>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").Where(d => d.Org == Org && d.App == App));

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(Org, App, "testUser", "dummyToken");
        using var activity = new Activity("test-create");
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();

        // Act
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        // Assert
        Assert.Equal("always", activity.GetTagItem("altinn.studio.sampling"));
    }

    [Theory]
    [InlineData("ttd", "issue-6094")]
    public async Task GetAsync_OK(string org, string app)
    {
        // Arrange
        var environments = GetEnvironments("environments.json");
        _environementsService
            .Setup(e => e.GetOrganizationEnvironments(org, It.IsAny<CancellationToken>()))
            .ReturnsAsync(environments);
        var pipelineDeployments = GetDeployments("completedDeployments.json");
        _deploymentRepository
            .Setup(r => r.Get(org, app, It.IsAny<DocumentQueryModel>()))
            .ReturnsAsync(pipelineDeployments);

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        // Act
        SearchResults<DeploymentEntity> results = await deploymentService.GetAsync(org, app, new DocumentQueryModel());

        // Assert
        Assert.Equal(8, results.Results.Count());
        _deploymentRepository.Verify(r => r.Get(org, app, It.IsAny<DocumentQueryModel>()), Times.Once);
    }

    [Theory]
    [InlineData("ttd", "test-app")]
    public async Task CreateAsync_AppDoesNotExist_ShouldAddAppToGitOps_AndSetPushSyncRootImageTrue(
        string org,
        string app
    )
    {
        // Arrange
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        // Setup GitOps configuration manager - app does not exist
        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.EnsureGitOpsConfigurationExistsAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .Returns(Task.CompletedTask);

        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnRepoName>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .ReturnsAsync(false);

        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.AddAppToGitOpsConfigurationAsync(It.IsAny<AltinnRepoEditingContext>(), It.IsAny<AltinnEnvironment>())
            )
            .Returns(Task.CompletedTask);

        _gitOpsConfigurationManager.Setup(gm =>
            gm.PersistGitOpsConfiguration(It.IsAny<AltinnOrgEditingContext>(), It.IsAny<AltinnEnvironment>())
        );

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        _deploymentRepository
            .Setup(r => r.Get(org, app, It.IsAny<DocumentQueryModel>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").Where(d => d.Org == org && d.App == app));

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.EnsureGitOpsConfigurationExistsAsync(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnEnvironment>(env => env.Name == deploymentModel.EnvName)
                ),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnRepoName>(repo => repo.Name == app),
                    It.Is<AltinnEnvironment>(env => env.Name == deploymentModel.EnvName)
                ),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.AddAppToGitOpsConfigurationAsync(
                    It.Is<AltinnRepoEditingContext>(ctx => ctx.Org == org && ctx.Repo == app),
                    It.Is<AltinnEnvironment>(env => env.Name == deploymentModel.EnvName)
                ),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.PersistGitOpsConfiguration(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnEnvironment>(env => env.Name == deploymentModel.EnvName)
                ),
            Times.Once
        );

        var azureDevOpsSettings = GetAzureDevOpsSettings();
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(qbp => qbp.PushSyncRootGitopsImage == "true"),
                    azureDevOpsSettings.GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ttd", "test-app")]
    public async Task CreateAsync_AppAlreadyExists_ShouldNotAddAppToGitOps_AndSetPushSyncRootImageFalse(
        string org,
        string app
    )
    {
        // Arrange
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        // Setup GitOps configuration manager - app already exists
        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.EnsureGitOpsConfigurationExistsAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .Returns(Task.CompletedTask);

        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnRepoName>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .ReturnsAsync(true);

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        _deploymentRepository
            .Setup(r => r.Get(org, app, It.IsAny<DocumentQueryModel>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").Where(d => d.Org == org && d.App == app));

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.EnsureGitOpsConfigurationExistsAsync(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnEnvironment>(env => env.Name == deploymentModel.EnvName)
                ),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnRepoName>(repo => repo.Name == app),
                    It.Is<AltinnEnvironment>(env => env.Name == deploymentModel.EnvName)
                ),
            Times.Once
        );

        // Should NOT add app or persist since app already exists
        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.AddAppToGitOpsConfigurationAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                ),
            Times.Never
        );

        _gitOpsConfigurationManager.Verify(
            gm => gm.PersistGitOpsConfiguration(It.IsAny<AltinnOrgEditingContext>(), It.IsAny<AltinnEnvironment>()),
            Times.Never
        );

        // Should use GitOpsManagerDefinitionId when GitOps is enabled
        var azureDevOpsSettings = GetAzureDevOpsSettings();
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.Is<QueueBuildParameters>(qbp => qbp.PushSyncRootGitopsImage == "false"),
                    azureDevOpsSettings.GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task SendToSlackAsync_WhenInstallFailed_ShouldNotifyAboutTheDeployment()
    {
        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );
        var environment = AltinnEnvironment.FromName("tt02");

        await deploymentService.SendToSlackAsync(
            "ttd",
            environment,
            "test-app",
            DeployEventType.InstallFailed,
            "123",
            startedDate: null,
            CancellationToken.None
        );

        _notificationService.Verify(
            s =>
                s.NotifyInternalAsync(
                    "ttd",
                    environment,
                    NotificationKind.Deployment,
                    It.IsAny<NotificationPayload>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _notificationService.Verify(
            s =>
                s.NotifyServiceOwnersAsync(
                    "ttd",
                    environment,
                    NotificationKind.Deployment,
                    It.IsAny<NotificationPayload>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    private static List<ReleaseEntity> GetReleases(string filename)
    {
        string unitTestFolder = Path.GetDirectoryName(
            new Uri(typeof(DeploymentServiceTest).Assembly.Location).LocalPath
        );
        string path = Path.Combine(unitTestFolder, "..", "..", "..", "_TestData", "ReleasesCollection", filename);
        if (File.Exists(path))
        {
            string releases = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<List<ReleaseEntity>>(releases);
        }

        return null;
    }

    private static List<DeploymentEntity> GetDeployments(string filename)
    {
        string unitTestFolder = Path.GetDirectoryName(
            new Uri(typeof(DeploymentServiceTest).Assembly.Location).LocalPath
        );
        string path = Path.Combine(unitTestFolder, "..", "..", "..", "_TestData", "Deployments", filename);
        if (!File.Exists(path))
        {
            return null;
        }

        string deployments = File.ReadAllText(path);
        return JsonConvert.DeserializeObject<List<DeploymentEntity>>(deployments);
    }

    private static List<EnvironmentModel> GetEnvironments(string filename)
    {
        string unitTestFolder = Path.GetDirectoryName(
            new Uri(typeof(DeploymentServiceTest).Assembly.Location).LocalPath
        );
        string path = Path.Combine(
            unitTestFolder,
            "..",
            "..",
            "..",
            "..",
            "..",
            "..",
            "development",
            "azure-devops-mock",
            filename
        );
        if (File.Exists(path))
        {
            string environments = File.ReadAllText(path);
            EnvironmentsModel environmentsList = System.Text.Json.JsonSerializer.Deserialize<EnvironmentsModel>(
                environments
            );

            return environmentsList.Environments;
        }

        return null;
    }

    private static Build GetBuild()
    {
        return new Build
        {
            Id = 1,
            Status = BuildStatus.InProgress,
            StartTime = DateTime.Now,
        };
    }

    public static TheoryData<string, AppStatus?, AppStatus> AppStatusCases =>
        new()
        {
            // env, status committed in the release, expected status
            { "at23", null, AppStatus.UnderDevelopment },
            { "tt02", null, AppStatus.UnderDevelopment },
            { "production", null, AppStatus.Completed },
            { "tt02", AppStatus.Completed, AppStatus.Completed },
            { "production", AppStatus.UnderDevelopment, AppStatus.UnderDevelopment },
            // A release cannot carry Deprecated or Withdrawn, so a hand-written one falls back to the default
            { "tt02", AppStatus.Deprecated, AppStatus.UnderDevelopment },
            { "production", AppStatus.Deprecated, AppStatus.Completed },
            { "production", AppStatus.Withdrawn, AppStatus.Completed },
        };

    [Theory]
    [MemberData(nameof(AppStatusCases))]
    public async Task CreateAsync_SetsCommittedOrDefaultAppStatusInStorageAndResourceRegistry(
        string env,
        AppStatus? committedAppStatus,
        AppStatus expectedAppStatus
    )
    {
        // Arrange
        const string org = "ttd";
        const string app = "apps-test-tba";
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = env };

        ReleaseEntity release = GetReleases("updatedRelease.json").First();
        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(release);
        _applicationInformationService
            .Setup(ais => ais.GetAppStatusAsync(org, app, release.TargetCommitish))
            .ReturnsAsync(committedAppStatus);
        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));
        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());
        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync((DeploymentEntity entity) => entity);

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

        // Assert
        _applicationInformationService.Verify(
            ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    org,
                    app,
                    It.IsAny<string>(),
                    env,
                    expectedAppStatus,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _applicationInformationService.Verify(
            ais => ais.PublishToResourceRegistryAsync(org, app, It.IsAny<string>(), env, expectedAppStatus),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ttd", "test-app", "at23")]
    public async Task UndeployAsync_GitOpsConfigurationDoesNotExist_ShouldUseGitOpsManagerDefinitionId(
        string org,
        string app,
        string env
    )
    {
        // Arrange
        _gitOpsConfigurationManager
            .Setup(gm => gm.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()))
            .ReturnsAsync(false);

        _deploymentRepository
            .Setup(r => r.GetLastDeployed(org, app, env))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        _azureDevOpsBuildClient
            .Setup(b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(GetBuild());
        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        var azureDevOpsSettings = GetAzureDevOpsSettings();

        DeploymentService deploymentService = new(
            azureDevOpsSettings,
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.UndeployAsync(authenticatedContext, env);

        // Assert
        _gitOpsConfigurationManager.Verify(
            gm => gm.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnRepoName>(),
                    It.IsAny<AltinnEnvironment>()
                ),
            Times.Never
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.RemoveAppFromGitOpsEnvironmentConfigurationAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                ),
            Times.Never
        );

        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    azureDevOpsSettings.GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        _deploymentRepository.Verify(
            r => r.Create(It.Is<DeploymentEntity>(d => d.DeploymentType == DeploymentType.Decommission)),
            Times.Once
        );

        _mediatrMock.Verify(
            m =>
                m.Publish(
                    It.Is<DeploymentPipelineQueued>(n =>
                        n.EditingContext.Org == org
                        && n.EditingContext.Repo == app
                        && n.Environment == env
                        && n.PipelineType == PipelineType.Undeploy
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        AssertQueued(org, "undeploy", env, "manual");
    }

    [Theory]
    [InlineData("ttd", "test-app", "at23")]
    public async Task UndeployAsync_WithRecentPendingDecommission_ShouldSkip(string org, string app, string env)
    {
        // Arrange
        var now = new DateTimeOffset(2026, 02, 17, 12, 00, 00, TimeSpan.Zero);
        _fakeTimeProvider.SetUtcNow(now);

        _deploymentRepository
            .Setup(r => r.GetPendingDecommission(org, app, env))
            .ReturnsAsync(
                new DeploymentEntity
                {
                    Org = org,
                    App = app,
                    EnvName = env,
                    DeploymentType = DeploymentType.Decommission,
                    Created = now.AddMinutes(-5).UtcDateTime,
                    Build = new BuildEntity { Id = "123" },
                }
            );

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.UndeployAsync(authenticatedContext, env);

        // Assert
        _deploymentRepository.Verify(r => r.GetPendingDecommission(org, app, env), Times.Once);
        _gitOpsConfigurationManager.VerifyNoOtherCalls();
        _deploymentRepository.Verify(r => r.GetLastDeployed(org, app, env), Times.Never);
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _deploymentRepository.Verify(r => r.Create(It.IsAny<DeploymentEntity>()), Times.Never);
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.QueuedMetricName));
    }

    [Theory]
    [InlineData("ttd", "test-app", "at23", false)]
    [InlineData("ttd", "test-app", "at23", true)]
    public async Task UndeployAsync_WithStalePendingDecommission_ShouldProceed(
        string org,
        string app,
        string env,
        bool gitOpsConfigurationExists
    )
    {
        // Arrange
        var now = new DateTimeOffset(2026, 02, 17, 12, 00, 00, TimeSpan.Zero);
        _fakeTimeProvider.SetUtcNow(now);

        _deploymentRepository
            .Setup(r => r.GetPendingDecommission(org, app, env))
            .ReturnsAsync(
                new DeploymentEntity
                {
                    Org = org,
                    App = app,
                    EnvName = env,
                    DeploymentType = DeploymentType.Decommission,
                    Created = now.AddMinutes(-11).UtcDateTime,
                    Build = new BuildEntity { Id = "123" },
                }
            );

        _gitOpsConfigurationManager
            .Setup(gm => gm.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()))
            .ReturnsAsync(gitOpsConfigurationExists);

        _deploymentRepository
            .Setup(r => r.GetLastDeployed(org, app, env))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        _azureDevOpsBuildClient
            .Setup(b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        var azureDevOpsSettings = GetAzureDevOpsSettings();

        DeploymentService deploymentService = new(
            azureDevOpsSettings,
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.UndeployAsync(authenticatedContext, env);

        // Assert
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    azureDevOpsSettings.GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _deploymentRepository.Verify(r => r.Create(It.IsAny<DeploymentEntity>()), Times.Once);
    }

    [Theory]
    [InlineData("ttd", "test-app", "at23")]
    public async Task UndeployAsync_AppExistsInGitOps_ShouldRemoveAppAndUseGitOpsManagerDefinitionId(
        string org,
        string app,
        string env
    )
    {
        // Arrange
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, "testUser");

        _gitOpsConfigurationManager
            .Setup(gm => gm.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()))
            .ReturnsAsync(true);

        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnRepoName>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .ReturnsAsync(true);

        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.RemoveAppFromGitOpsEnvironmentConfigurationAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .Returns(Task.CompletedTask);

        _gitOpsConfigurationManager.Setup(gm =>
            gm.PersistGitOpsConfiguration(It.IsAny<AltinnOrgEditingContext>(), It.IsAny<AltinnEnvironment>())
        );

        _deploymentRepository
            .Setup(r => r.GetLastDeployed(org, app, env))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        _azureDevOpsBuildClient
            .Setup(b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        var azureDevOpsSettings = GetAzureDevOpsSettings();

        DeploymentService deploymentService = new(
            azureDevOpsSettings,
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.UndeployAsync(authenticatedContext, env);

        // Assert

        _gitOpsConfigurationManager.Verify(
            gm => gm.GitOpsConfigurationExistsAsync(It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org)),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnRepoName>(repo => repo.Name == app),
                    It.Is<AltinnEnvironment>(e => e.Name == env)
                ),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.RemoveAppFromGitOpsEnvironmentConfigurationAsync(
                    It.Is<AltinnRepoEditingContext>(ctx => ctx.Org == org && ctx.Repo == app),
                    It.Is<AltinnEnvironment>(e => e.Name == env)
                ),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.PersistGitOpsConfiguration(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnEnvironment>(e => e.Name == env)
                ),
            Times.Once
        );

        // Should use GitOpsManagerDefinitionId
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    azureDevOpsSettings.GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        _mediatrMock.Verify(
            m =>
                m.Publish(
                    It.Is<DeploymentPipelineQueued>(n =>
                        n.EditingContext.Org == org
                        && n.EditingContext.Repo == app
                        && n.Environment == env
                        && n.PipelineType == PipelineType.Undeploy
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ttd", "test-app", "at23")]
    public async Task UndeployAsync_AppDoesNotExistInGitOps_ShouldUseGitOpsManagerDefinitionId(
        string org,
        string app,
        string env
    )
    {
        // Arrange
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, "testUser");

        _gitOpsConfigurationManager
            .Setup(gm => gm.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()))
            .ReturnsAsync(true);

        // App does NOT exist in GitOps configuration
        _gitOpsConfigurationManager
            .Setup(gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnRepoName>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .ReturnsAsync(false);

        _deploymentRepository
            .Setup(r => r.GetLastDeployed(org, app, env))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        _azureDevOpsBuildClient
            .Setup(b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        var azureDevOpsSettings = GetAzureDevOpsSettings();

        DeploymentService deploymentService = new(
            azureDevOpsSettings,
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.UndeployAsync(authenticatedContext, env);

        // Assert

        _gitOpsConfigurationManager.Verify(
            gm => gm.GitOpsConfigurationExistsAsync(It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org)),
            Times.Once
        );

        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.AppExistsInGitOpsConfigurationAsync(
                    It.Is<AltinnOrgEditingContext>(ctx => ctx.Org == org),
                    It.Is<AltinnRepoName>(repo => repo.Name == app),
                    It.Is<AltinnEnvironment>(e => e.Name == env)
                ),
            Times.Once
        );

        // Should NOT remove app since it doesn't exist
        _gitOpsConfigurationManager.Verify(
            gm =>
                gm.RemoveAppFromGitOpsEnvironmentConfigurationAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                ),
            Times.Never
        );

        _gitOpsConfigurationManager.Verify(
            gm => gm.PersistGitOpsConfiguration(It.IsAny<AltinnOrgEditingContext>(), It.IsAny<AltinnEnvironment>()),
            Times.Never
        );

        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    azureDevOpsSettings.GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        _mediatrMock.Verify(
            m =>
                m.Publish(
                    It.Is<DeploymentPipelineQueued>(n =>
                        n.EditingContext.Org == org
                        && n.EditingContext.Repo == app
                        && n.Environment == env
                        && n.PipelineType == PipelineType.Undeploy
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ttd", "apps-test-tba")]
    public async Task CreateAsync_WithStudioOidcEnabled_UsesApiKeyAndAuthHeader(string org, string app)
    {
        // Arrange
        DeploymentModel deploymentModel = new() { TagName = "1", EnvName = "at23" };

        _releaseRepository
            .Setup(r => r.GetSucceededReleaseFromDb(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());

        _applicationInformationService
            .Setup(ais =>
                ais.UpdateApplicationMetadataAndPoliciesAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        _applicationInformationService
            .Setup(ais =>
                ais.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));

        _azureDevOpsBuildClient
            .Setup(b => b.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GetBuild());

        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        string expectedApiKey = "generated-api-key";
        _apiKeyService
            .Setup(s =>
                s.CreateAsync(
                    It.IsAny<string>(),
                    It.Is<string>(n => n.StartsWith("deploy-")),
                    Altinn.Studio.Designer.Models.ApiKey.ApiKeyType.System,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((expectedApiKey, new Altinn.Studio.Designer.Models.ApiKey.ApiKey()));

        DeploymentService deploymentService = new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken");

        // Act
        await deploymentService.CreateAsync(authenticatedContext, deploymentModel);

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
                    It.Is<string>(n => n.StartsWith("deploy-")),
                    Altinn.Studio.Designer.Models.ApiKey.ApiKeyType.System,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UndeploySystemAsync_ShouldUseBotTokenAndGitOpsPipeline(
        bool gitOpsConfigurationExists,
        bool appExistsInGitOps
    )
    {
        // Arrange
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper("ttd", "test-app", "gitops-bot");
        var orgContext = AltinnOrgEditingContext.FromOrgDeveloper(editingContext.Org, editingContext.Developer);
        const string environment = "at23";
        const string botToken = "bot-token";
        _gitOpsConfigurationManager
            .Setup(manager => manager.GitOpsConfigurationExistsAsync(orgContext))
            .ReturnsAsync(gitOpsConfigurationExists);
        _gitOpsConfigurationManager
            .Setup(manager =>
                manager.AppExistsInGitOpsConfigurationAsync(
                    orgContext,
                    AltinnRepoName.FromName(editingContext.Repo),
                    AltinnEnvironment.FromName(environment)
                )
            )
            .ReturnsAsync(appExistsInGitOps);
        _deploymentRepository
            .Setup(repository => repository.GetLastDeployed(editingContext.Org, editingContext.Repo, environment))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());
        _azureDevOpsBuildClient
            .Setup(client =>
                client.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    GetAzureDevOpsSettings().GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(GetBuild());
        var service = CreateDeploymentService(new GitOpsSettings { BotPersonalAccessToken = botToken });

        // Act
        await service.UndeploySystemAsync(editingContext, environment);

        // Assert
        _azureDevOpsBuildClient.Verify(
            client =>
                client.QueueAsync(
                    It.Is<GitOpsManagementBuildParameters>(parameters =>
                        parameters.AppOwner == editingContext.Org
                        && parameters.AppRepo == editingContext.Repo
                        && parameters.AppEnvironment == environment
                        && parameters.AppDeployToken == botToken
                        && parameters.AppAuthHeaderName == null
                        && parameters.PushSyncRootGitopsImage == "true"
                        && parameters.PushAppsOciImage == "false"
                    ),
                    GetAzureDevOpsSettings().GitOpsManagerDefinitionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _gitOpsConfigurationManager.Verify(
            manager =>
                manager.RemoveAppFromGitOpsEnvironmentConfigurationAsync(
                    editingContext,
                    AltinnEnvironment.FromName(environment)
                ),
            appExistsInGitOps ? Times.Once() : Times.Never()
        );
        _deployEventRepository.Verify(
            repository =>
                repository.AddAsync(
                    editingContext.Org,
                    GetBuild().Id.ToString(),
                    It.Is<DeployEvent>(deployEvent => deployEvent.EventType == DeployEventType.PipelineScheduled)
                ),
            Times.Once
        );
        _apiKeyService.VerifyNoOtherCalls();
        AssertQueued(editingContext.Org, "undeploy", environment, "inactivity");
    }

    [Fact]
    public async Task UndeployAsync_CountsAPendingUndeploysAgeFromWhenItWasQueued()
    {
        // Arrange: the pending undeploy started 10 min 15 s ago, but its pipeline was queued 9 min 45 s ago.
        const string org = "ttd";
        const string app = "test-app";
        const string env = "at23";
        var now = new DateTimeOffset(2026, 02, 17, 12, 00, 00, TimeSpan.Zero);
        _fakeTimeProvider.SetUtcNow(now);
        _deploymentRepository
            .Setup(r => r.GetPendingDecommission(org, app, env))
            .ReturnsAsync(
                new DeploymentEntity
                {
                    Org = org,
                    App = app,
                    EnvName = env,
                    DeploymentType = DeploymentType.Decommission,
                    Created = now.AddSeconds(-615).UtcDateTime,
                    Build = new BuildEntity { Id = "123" },
                    Events =
                    [
                        new DeployEvent
                        {
                            EventType = DeployEventType.PipelineScheduled,
                            Timestamp = now.AddSeconds(-585),
                        },
                    ],
                }
            );

        // Act
        await CreateService()
            .UndeployAsync(
                AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken"),
                env
            );

        // Assert: it is still within the 10 minutes, so this undeploy is skipped.
        _azureDevOpsBuildClient.Verify(
            b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.QueuedMetricName));
    }

    [Fact]
    public async Task UndeployAsync_TimesTheUndeployFromWhenItStarts()
    {
        // Arrange
        const string org = "ttd";
        const string app = "test-app";
        const string env = "at23";
        DateTime started = _fakeTimeProvider.GetUtcNow().UtcDateTime;
        DeploymentEntity created = null;
        _gitOpsConfigurationManager
            .Setup(gm => gm.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()))
            .ReturnsAsync(false);
        _deploymentRepository
            .Setup(r => r.GetLastDeployed(org, app, env))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());
        _azureDevOpsBuildClient
            .Setup(b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(() => _fakeTimeProvider.Advance(TimeSpan.FromSeconds(30)))
            .ReturnsAsync(GetBuild());
        _deploymentRepository
            .Setup(r => r.Create(It.IsAny<DeploymentEntity>()))
            .Callback<DeploymentEntity>(entity => created = entity)
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());

        // Act
        await CreateService()
            .UndeployAsync(
                AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken"),
                env
            );

        // Assert
        Assert.NotNull(created);
        Assert.Equal(started, created.Created);
        Assert.Equal(DateTimeKind.Utc, created.Created.Kind);
    }

    [Fact]
    public async Task UndeployAsync_WhenAzureDevOpsRejectsTheQueueRequest_CountsNothing()
    {
        // Arrange
        const string org = "ttd";
        const string app = "test-app";
        const string env = "at23";
        _gitOpsConfigurationManager
            .Setup(gm => gm.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()))
            .ReturnsAsync(false);
        _deploymentRepository
            .Setup(r => r.GetLastDeployed(org, app, env))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());
        _azureDevOpsBuildClient
            .Setup(b =>
                b.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new HttpRequestException("Bad Request", null, HttpStatusCode.BadRequest));

        // Act
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateService()
                .UndeployAsync(
                    AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(org, app, "testUser", "dummyToken"),
                    env
                )
        );

        // Assert
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.QueuedMetricName));
        _deploymentRepository.Verify(r => r.Create(It.IsAny<DeploymentEntity>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false, false, "true")]
    [InlineData(true, false, true, "true")]
    [InlineData(true, true, false, "true")]
    [InlineData(true, true, true, "false")]
    [InlineData(false, true, true, "true")]
    [InlineData(false, true, false, "true")]
    [InlineData(false, false, true, "true")]
    [InlineData(false, false, false, "false")]
    public async Task DeployOrUndeploy_PublishesSyncrootForMembershipChangesOrClusterMismatch(
        bool deploy,
        bool appInGitOps,
        bool helmReleaseExists,
        string expectedPublish
    )
    {
        PrepareSyncrootDeployment(appInGitOps, helmReleaseExists);

        await RunSyncrootDeployment(CreateService(), deploy);

        AssertSyncrootPublish(deploy, expectedPublish, Times.Once());
        _gitOpsConfigurationManager.Verify(
            manager =>
                manager.PersistGitOpsConfiguration(It.IsAny<AltinnOrgEditingContext>(), It.IsAny<AltinnEnvironment>()),
            appInGitOps != deploy ? Times.Once() : Times.Never()
        );
        _runtimeGatewayClient.Verify(
            client =>
                client.AppHelmReleaseExists(
                    "ttd",
                    "test-app",
                    AltinnEnvironment.FromName("at23"),
                    CancellationToken.None
                ),
            appInGitOps == deploy ? Times.Once() : Times.Never()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeployOrUndeploy_RetryAfterQueueFailure_StillPublishesSyncroot(bool deploy)
    {
        PrepareSyncrootDeployment(!deploy, !deploy);
        if (deploy)
        {
            _azureDevOpsBuildClient
                .SetupSequence(client =>
                    client.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>())
                )
                .ThrowsAsync(new HttpRequestException("Queue failed"))
                .ReturnsAsync(GetBuild());
        }
        else
        {
            _azureDevOpsBuildClient
                .SetupSequence(client =>
                    client.QueueAsync(
                        It.IsAny<GitOpsManagementBuildParameters>(),
                        It.IsAny<int>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ThrowsAsync(new HttpRequestException("Queue failed"))
                .ReturnsAsync(GetBuild());
        }
        var service = CreateService();

        await Assert.ThrowsAsync<HttpRequestException>(() => RunSyncrootDeployment(service, deploy));
        await RunSyncrootDeployment(service, deploy);

        AssertSyncrootPublish(deploy, "true", Times.Exactly(2));
        _gitOpsConfigurationManager.Verify(
            manager =>
                manager.PersistGitOpsConfiguration(It.IsAny<AltinnOrgEditingContext>(), It.IsAny<AltinnEnvironment>()),
            Times.Once()
        );
        _runtimeGatewayClient.Verify(
            client =>
                client.AppHelmReleaseExists(
                    "ttd",
                    "test-app",
                    AltinnEnvironment.FromName("at23"),
                    CancellationToken.None
                ),
            Times.Once()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeployOrUndeploy_WhenGatewayLookupFails_DoesNotQueuePipeline(bool deploy)
    {
        PrepareSyncrootDeployment(deploy, deploy);
        _runtimeGatewayClient
            .Setup(client =>
                client.AppHelmReleaseExists(
                    "ttd",
                    "test-app",
                    AltinnEnvironment.FromName("at23"),
                    CancellationToken.None
                )
            )
            .ThrowsAsync(new HttpRequestException("Gateway unavailable"));

        await Assert.ThrowsAsync<HttpRequestException>(() => RunSyncrootDeployment(CreateService(), deploy));

        _azureDevOpsBuildClient.VerifyNoOtherCalls();
        _gitOpsConfigurationManager.Verify(
            manager =>
                manager.PersistGitOpsConfiguration(It.IsAny<AltinnOrgEditingContext>(), It.IsAny<AltinnEnvironment>()),
            Times.Never()
        );
    }

    private void PrepareSyncrootDeployment(bool appInGitOps, bool helmReleaseExists)
    {
        _gitOpsConfigurationManager
            .Setup(manager => manager.GitOpsConfigurationExistsAsync(It.IsAny<AltinnOrgEditingContext>()))
            .ReturnsAsync(true);
        _gitOpsConfigurationManager
            .Setup(manager =>
                manager.AppExistsInGitOpsConfigurationAsync(
                    It.IsAny<AltinnOrgEditingContext>(),
                    It.IsAny<AltinnRepoName>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .ReturnsAsync(() => appInGitOps);
        _gitOpsConfigurationManager
            .Setup(manager =>
                manager.AddAppToGitOpsConfigurationAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .Callback(() => appInGitOps = true)
            .Returns(Task.CompletedTask);
        _gitOpsConfigurationManager
            .Setup(manager =>
                manager.RemoveAppFromGitOpsEnvironmentConfigurationAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<AltinnEnvironment>()
                )
            )
            .Callback(() => appInGitOps = false)
            .Returns(Task.CompletedTask);
        _runtimeGatewayClient
            .Setup(client =>
                client.AppHelmReleaseExists(
                    "ttd",
                    "test-app",
                    AltinnEnvironment.FromName("at23"),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(helmReleaseExists);
        _releaseRepository
            .Setup(repository => repository.GetSucceededReleaseFromDb("ttd", "test-app", "1"))
            .ReturnsAsync(GetReleases("updatedRelease.json").First());
        _applicationInformationService
            .Setup(service =>
                service.PublishToResourceRegistryAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(true));
        _deploymentRepository
            .Setup(repository => repository.Create(It.IsAny<DeploymentEntity>()))
            .ReturnsAsync((DeploymentEntity entity) => entity);
        _deploymentRepository
            .Setup(repository => repository.GetLastDeployed("ttd", "test-app", "at23"))
            .ReturnsAsync(GetDeployments("createdDeployment.json").First());
        _azureDevOpsBuildClient
            .Setup(client =>
                client.QueueAsync(It.IsAny<QueueBuildParameters>(), It.IsAny<int>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(GetBuild());
        _azureDevOpsBuildClient
            .Setup(client =>
                client.QueueAsync(
                    It.IsAny<GitOpsManagementBuildParameters>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(GetBuild());
    }

    private static Task RunSyncrootDeployment(DeploymentService service, bool deploy)
    {
        var context = AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
            "ttd",
            "test-app",
            "testUser",
            "dummyToken"
        );
        return deploy
            ? service.CreateAsync(context, new DeploymentModel { TagName = "1", EnvName = "at23" })
            : service.UndeployAsync(context, "at23");
    }

    private void AssertSyncrootPublish(bool deploy, string expectedPublish, Times times)
    {
        if (deploy)
        {
            _azureDevOpsBuildClient.Verify(
                client =>
                    client.QueueAsync(
                        It.Is<QueueBuildParameters>(parameters =>
                            parameters.PushSyncRootGitopsImage == expectedPublish
                        ),
                        GetAzureDevOpsSettings().GitOpsManagerDefinitionId,
                        It.IsAny<CancellationToken>()
                    ),
                times
            );
        }
        else
        {
            _azureDevOpsBuildClient.Verify(
                client =>
                    client.QueueAsync(
                        It.Is<GitOpsManagementBuildParameters>(parameters =>
                            parameters.PushSyncRootGitopsImage == expectedPublish
                        ),
                        GetAzureDevOpsSettings().GitOpsManagerDefinitionId,
                        It.IsAny<CancellationToken>()
                    ),
                times
            );
        }
    }

    private DeploymentService CreateService() =>
        new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object
        );

    private void AssertQueued(string serviceOwner, string pipelineType, string environment, string trigger)
    {
        RecordedAppDeployMeasurement queued = Assert.Single(_metrics.Measurements(AppDeployMetrics.QueuedMetricName));
        Assert.Equal(1, queued.Value);
        Assert.Equal(serviceOwner, queued.Tags["altinn.service_owner"]);
        Assert.Equal(pipelineType, queued.Tags["altinn.designer.app_deploy.pipeline.type"]);
        Assert.Equal(environment, queued.Tags["altinn.environment"]);
        Assert.Equal(trigger, queued.Tags["altinn.designer.app_deploy.trigger"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task UndeploySystemAsync_WithoutBotToken_ShouldFailBeforeChangingGitOpsConfiguration(string botToken)
    {
        // Arrange
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper("ttd", "test-app", "gitops-bot");
        var service = CreateDeploymentService(new GitOpsSettings { BotPersonalAccessToken = botToken });

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UndeploySystemAsync(editingContext, "at23"));

        // Assert
        _gitOpsConfigurationManager.VerifyNoOtherCalls();
        _azureDevOpsBuildClient.VerifyNoOtherCalls();
        _deploymentRepository.Verify(repository => repository.Create(It.IsAny<DeploymentEntity>()), Times.Never);
    }

    private DeploymentService CreateDeploymentService(GitOpsSettings gitOpsSettings) =>
        new(
            GetAzureDevOpsSettings(),
            _azureDevOpsBuildClient.Object,
            _httpContextAccessor.Object,
            _deploymentRepository.Object,
            _deployEventRepository.Object,
            _releaseRepository.Object,
            _environementsService.Object,
            _applicationInformationService.Object,
            _mediatrMock.Object,
            _generalSettings,
            _fakeTimeProvider,
            _gitOpsConfigurationManager.Object,
            _apiKeyService.Object,
            _notificationService.Object,
            _hostEnvironment.Object,
            _metrics.Metrics,
            _runtimeGatewayClient.Object,
            gitOpsSettings
        );

    private static AzureDevOpsSettings GetAzureDevOpsSettings()
    {
        return new AzureDevOpsSettings
        {
            BaseUri = "https://dev.azure.com/brreg/altinn-studio/_apis/",
            BuildDefinitionId = 69,
            GitOpsManagerDefinitionId = 83,
        };
    }
}
