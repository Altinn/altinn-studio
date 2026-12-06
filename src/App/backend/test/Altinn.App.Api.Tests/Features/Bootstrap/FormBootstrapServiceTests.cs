using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Api.Tests.Controllers.TestResources;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Bootstrap;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Prefill;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Calculation;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace Altinn.App.Api.Tests.Features.Bootstrap;

public class FormBootstrapServiceTests
{
    private readonly Mock<IAppResources> _appResources = new();
    private readonly Mock<IAppMetadata> _appMetadata = new();
    private readonly Mock<IAppOptionsService> _appOptionsService = new();
    private readonly Mock<IAppOptionsFileHandler> _appOptionsFileHandler = new();
    private readonly Mock<IValidationService> _validationService = new();
    private readonly Mock<IFormDataReader> _formDataReader = new();
    private readonly IAppModel _appModel = new AppModelMock<DummyModel>();
    private readonly Mock<IDataClient> _dataClient = new();
    private readonly Mock<IDataClientWithStorageMetadata> _metadataDataClient;
    private readonly Mock<IInstanceMutationClient> _mutationClient;
    private readonly Mock<IInstanceClient> _instanceClient = new();
    private readonly Mock<IInstanceClientWithStorageMetadata> _metadataInstanceClient;
    private readonly Mock<ITranslationService> _translationService = new();
    private readonly Mock<IDataProcessor> _dataProcessor = new();
    private readonly Mock<IPrefill> _prefillService = new();
    private readonly Mock<IAuthenticationContext> _authenticationContext = new();
    private readonly Mock<ILogger<FormBootstrapService>> _logger = new();
    private readonly Mock<IDataElementAccessChecker> _dataElementAccessChecker = new();

    public FormBootstrapServiceTests()
    {
        _metadataDataClient = _dataClient.As<IDataClientWithStorageMetadata>();
        _mutationClient = _dataClient.As<IInstanceMutationClient>();
        _metadataInstanceClient = _instanceClient.As<IInstanceClientWithStorageMetadata>();
        _dataElementAccessChecker.Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>())).ReturnsAsync(true);
    }

    private FormBootstrapService CreateService(IAppModel? appModel = null) =>
        new(
            _appResources.Object,
            _appMetadata.Object,
            _appOptionsService.Object,
            appModel ?? _appModel,
            _prefillService.Object,
            _authenticationContext.Object,
            CreateServiceProvider(appModel),
            _logger.Object
        );

    private IServiceProvider CreateServiceProvider(IAppModel? appModel = null)
    {
        var resolvedAppModel = appModel ?? _appModel;
        var services = new ServiceCollection();
        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.AddSingleton<IDataClient>(_dataClient.Object);
        services.AddSingleton<IDataClientWithStorageMetadata>(_metadataDataClient.Object);
        services.AddSingleton<IInstanceMutationClient>(_mutationClient.Object);
        services.AddSingleton<IInstanceClient>(_instanceClient.Object);
        services.AddSingleton<IInstanceClientWithStorageMetadata>(_metadataInstanceClient.Object);
        services.AddSingleton(_translationService.Object);
        services.AddSingleton(new ModelSerializationService(resolvedAppModel));
        services.AddSingleton<IOptions<FrontEndSettings>>(Options.Create(new FrontEndSettings()));
        services.AddSingleton(_appResources.Object);
        services.AddSingleton(_appMetadata.Object);
        services.AddSingleton(
            new InstanceDataUnitOfWorkInitializer(
                _metadataDataClient.Object,
                _mutationClient.Object,
                _metadataInstanceClient.Object,
                _appMetadata.Object,
                _translationService.Object,
                new ModelSerializationService(resolvedAppModel),
                _appResources.Object,
                Options.Create(new FrontEndSettings())
            )
        );
        services.AddSingleton(_validationService.Object);
        services.AddSingleton(_formDataReader.Object);
        services.AddSingleton(_appOptionsFileHandler.Object);
        services.AddSingleton(_dataProcessor.Object);
        services.AddSingleton(_dataElementAccessChecker.Object);
        services.AddAppImplementationFactory();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_ReturnsExpectedShape()
    {
        // Arrange
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);

        var service = CreateService();

        // Act
        var result = await service.GetInstanceFormBootstrap(
            instance,
            uiFolder: "Task_1",
            dataElementIdOverride: null,
            isPdf: false,
            language: "nb"
        );

        // Assert - Response shape
        Assert.NotNull(result.Layouts);
        Assert.NotNull(result.DataModels);
        Assert.NotNull(result.StaticOptions);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_PartitionsInitialValidationIssues()
    {
        var dataElementId = Guid.NewGuid().ToString();
        var instance = CreateTestInstance("Task_1", defaultDataElementId: dataElementId);
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);
        _validationService
            .Setup(x => x.ValidateInstanceAtTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", null, true, "nb"))
            .ReturnsAsync([
                new ValidationIssueWithSource
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "required",
                    Description = "Field is required",
                    Source = "Required",
                    Field = "some.path",
                    DataElementId = dataElementId,
                },
                new ValidationIssueWithSource
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "task.error",
                    Description = "Task level error",
                    Source = "TaskValidator",
                },
            ]);

        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.Single(result.ValidationIssues!);
        Assert.Equal("task.error", result.ValidationIssues![0].Code);
        Assert.Single(result.DataModels["model"].InitialValidationIssues!);
        Assert.Equal("required", result.DataModels["model"].InitialValidationIssues![0].Code);
    }

    [Fact]
    public async Task GetStatelessFormBootstrap_ReturnsExpectedShape()
    {
        // Arrange
        var appMetadata = CreateAppMetadata("model");

        SetupStatelessMocks(appMetadata);

        var service = CreateService();

        // Act
        var result = await service.GetStatelessFormBootstrap("stateless", "nb", ["model"]);

        // Assert
        Assert.NotNull(result.Layouts);
        Assert.NotNull(result.DataModels);
        Assert.NotNull(result.StaticOptions);
        Assert.Null(result.ValidationIssues); // Stateless should not have validation
        Assert.All(result.DataModels.Values, dataModel => Assert.Null(dataModel.InitialValidationIssues));
        Assert.All(result.DataModels.Values, dataModel => Assert.True(dataModel.Writable));
    }

    [Theory]
    // A data type bound to tasks is writable only in them, locked or not. Without tasks, the lock decides.
    [InlineData(null, false, true)]
    [InlineData(null, true, false)]
    [InlineData(new string[0], false, true)]
    [InlineData(new string[0], true, false)]
    [InlineData(new[] { "Task_1" }, false, true)]
    [InlineData(new[] { "Task_2" }, false, false)]
    [InlineData(new[] { "Task_1" }, true, true)]
    public async Task GetInstanceFormBootstrap_WritableWhereStorageAcceptsAChange(
        string[]? taskIds,
        bool locked,
        bool writable
    )
    {
        var appMetadata = CreateAppMetadata("model");
        appMetadata.DataTypes.Single(dataType => dataType.Id == "model").TaskIds = taskIds?.ToList();
        SetupMocks(appMetadata);

        var result = await CreateService()
            .GetInstanceFormBootstrap(CreateTestInstance("Task_1", locked: locked), "Task_1", null, false, "nb");

        Assert.Equal(writable, result.DataModels["model"].Writable);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task GetInstanceFormBootstrap_CalculationConfig(bool isPdf, bool boundToAnotherTask, bool included)
    {
        var appMetadata = CreateAppMetadata("model");
        if (boundToAnotherTask)
        {
            appMetadata.DataTypes.Single(dataType => dataType.Id == "model").TaskIds = ["Task_2"];
        }
        SetupMocks(appMetadata);
        _appResources
            .Setup(x => x.GetCalculationConfig("model"))
            .Returns(
                ParseCalculationConfig(
                    """{ "calculations": [{ "field": "value", "expression": ["multiply", 4, 2] }] }"""
                )
            );

        var result = await CreateService()
            .GetInstanceFormBootstrap(CreateTestInstance("Task_1"), "Task_1", null, isPdf, "nb");

        Assert.Equal(included, result.DataModels["model"].CalculationConfig is not null);
        if (included)
        {
            // The frontend gets the calculations in the same list format as calculation.json
            using var config = JsonDocument.Parse(
                JsonSerializer.Serialize(result.DataModels["model"].CalculationConfig)
            );
            var calculation = Assert.Single(config.RootElement.GetProperty("calculations").EnumerateArray());
            Assert.Equal("value", calculation.GetProperty("field").GetString());
            Assert.Equal("multiply", calculation.GetProperty("expression")[0].GetString());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ \"calculations\": [{ \"field\": \"value\", \"expression\": true }] }")]
    public async Task GetStatelessFormBootstrap_CalculationConfig(string? configuration)
    {
        SetupStatelessMocks(CreateAppMetadata("model"));
        _appResources
            .Setup(x => x.GetCalculationConfig("model"))
            .Returns(configuration is null ? null : ParseCalculationConfig(configuration));

        var result = await CreateService().GetStatelessFormBootstrap("stateless", "nb", ["model"]);

        Assert.Equal(configuration is not null, result.DataModels["model"].CalculationConfig is not null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CalculationDependencies_LoadModelsNotReferencedInLayouts_AndHandleCycles(bool stateless)
    {
        if (stateless)
        {
            SetupStatelessMocks(CreateAppMetadata("model", "submodel"));
        }
        else
        {
            SetupMocks(CreateAppMetadata("model", "submodel"));
        }
        _appResources
            .Setup(x => x.GetCalculationConfig("model"))
            .Returns(
                ParseCalculationConfig(
                    """{ "calculations": [{ "field": "value", "expression": ["dataModel", "value", "submodel"] }] }"""
                )
            );
        _appResources
            .Setup(x => x.GetCalculationConfig("submodel"))
            .Returns(
                ParseCalculationConfig(
                    """{ "calculations": [{ "field": "value", "expression": ["dataModel", "value", "model"] }] }"""
                )
            );

        var service = CreateService();
        var result = stateless
            ? await service.GetStatelessFormBootstrap("stateless", "nb", ["model"])
            : await service.GetInstanceFormBootstrap(CreateTestInstance("Task_1"), "Task_1", null, false, "nb");

        Assert.Equal(2, result.DataModels.Count);
        Assert.NotNull(result.DataModels["model"].CalculationConfig);
        Assert.NotNull(result.DataModels["submodel"].CalculationConfig);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_LeavesOutDataTheCallerMayNotRead()
    {
        SetupMocks(CreateAppMetadata("model", "submodel"));
        _appResources
            .Setup(x => x.GetCalculationConfig("model"))
            .Returns(
                ParseCalculationConfig(
                    """{ "calculations": [{ "field": "value", "expression": ["dataModel", "value", "submodel"] }] }"""
                )
            );
        _dataElementAccessChecker
            .Setup(x => x.CanRead(It.IsAny<Instance>(), It.Is<DataType>(dataType => dataType.Id == "submodel")))
            .ReturnsAsync(false);

        var service = CreateService();
        var result = await service.GetInstanceFormBootstrap(CreateTestInstance("Task_1"), "Task_1", null, false, "nb");

        Assert.Equal(["model"], result.DataModels.Keys);
        // Only the readable model is fetched from Storage
        _metadataDataClient.Verify(
            x =>
                x.GetDataBytesWithExpectedBlobVersionId(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageAuthenticationMethod>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task GetStatelessFormBootstrap_RunsProcessDataRead()
    {
        var appMetadata = CreateAppMetadata("model");

        SetupStatelessMocks(appMetadata);

        var service = CreateService();
        await service.GetStatelessFormBootstrap("stateless", "nn", ["model"]);

        _formDataReader.Verify(x => x.ReadStatelessFormData(It.IsAny<object>(), "nn", null), Times.Once);
    }

    [Fact]
    public async Task GetStatelessFormBootstrap_InitializesAltinnRowIds()
    {
        var appModel = new AppModelMock<RowIdDummyModel>();
        var appMetadata = CreateAppMetadata(typeof(RowIdDummyModel), "model");

        SetupStatelessMocks(appMetadata);
        _formDataReader
            .Setup(x => x.ReadStatelessFormData(It.IsAny<object>(), It.IsAny<string?>(), It.IsAny<InstanceOwner?>()))
            .Callback<object, string?, InstanceOwner?>(
                (model, _, _) => ((RowIdDummyModel)model).Items = [new RowIdDummyItem()]
            )
            .Returns(Task.CompletedTask);

        var service = CreateService(appModel);

        var result = await service.GetStatelessFormBootstrap("stateless", "nb", ["model"]);

        var initialData = Assert.IsType<RowIdDummyModel>(result.DataModels["model"].InitialData);
        Assert.Single(initialData.Items);
        Assert.NotEqual(Guid.Empty, initialData.Items[0].AltinnRowId);
    }

    [Fact]
    public async Task GetStatelessFormBootstrap_UsesPrefillForEachReferencedDataType()
    {
        var appMetadata = CreateAppMetadata("model", "submodel");
        SetupStatelessMocks(
            appMetadata,
            layoutsJson: """
            {
                "page1": {
                    "data": {
                        "layout": [
                            {
                                "id": "field1",
                                "type": "Input",
                                "dataModelBindings": {
                                    "simpleBinding": {
                                        "field": "Name",
                                        "dataType": "submodel"
                                    }
                                }
                            }
                        ]
                    }
                }
            }
            """
        );
        _authenticationContext
            .Setup(x => x.Current)
            .Returns(TestAuthentication.GetUserAuthentication(userPartyId: 501337));

        var service = CreateService();
        await service.GetStatelessFormBootstrap(
            "stateless",
            "nb",
            ["model", "submodel"],
            new Dictionary<string, Dictionary<string, string>>
            {
                ["model"] = new() { ["first"] = "one" },
                ["submodel"] = new() { ["second"] = "two" },
            }
        );

        _prefillService.Verify(
            x =>
                x.PrefillDataModel(
                    It.IsAny<object>(),
                    It.Is<Dictionary<string, string>>(prefill =>
                        prefill.Count == 1 && prefill.ContainsKey("first") && prefill["first"] == "one"
                    ),
                    true
                ),
            Times.Once
        );
        _prefillService.Verify(x => x.PrefillDataModel("501337", "model", It.IsAny<object>(), null), Times.Once);
        _prefillService.Verify(
            x =>
                x.PrefillDataModel(
                    It.IsAny<object>(),
                    It.Is<Dictionary<string, string>>(prefill =>
                        prefill.Count == 1 && prefill.ContainsKey("second") && prefill["second"] == "two"
                    ),
                    true
                ),
            Times.Once
        );
        _prefillService.Verify(x => x.PrefillDataModel("501337", "submodel", It.IsAny<object>(), null), Times.Once);
    }

    [Fact]
    public async Task GetStatelessFormBootstrap_AnonymousUser_AppliesQueryParameterPrefill()
    {
        var appMetadata = CreateAppMetadata("model");

        SetupStatelessMocks(appMetadata);

        var service = CreateService();
        await service.GetStatelessFormBootstrap(
            "stateless",
            "nb",
            ["model"],
            new Dictionary<string, Dictionary<string, string>> { ["model"] = new() { ["first"] = "one" } }
        );

        _prefillService.Verify(
            x =>
                x.PrefillDataModel(
                    It.IsAny<object>(),
                    It.Is<Dictionary<string, string>>(prefill =>
                        prefill.Count == 1 && prefill.ContainsKey("first") && prefill["first"] == "one"
                    ),
                    true
                ),
            Times.Once
        );
        _prefillService.Verify(
            x =>
                x.PrefillDataModel(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<object>(),
                    It.IsAny<Dictionary<string, string>?>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task GetStatelessFormBootstrap_DefaultDataModelFailure_IsSurfaced()
    {
        var appMetadata = CreateAppMetadata("model");

        SetupStatelessMocks(appMetadata);
        _formDataReader
            .Setup(x => x.ReadStatelessFormData(It.IsAny<object>(), It.IsAny<string?>(), It.IsAny<InstanceOwner?>()))
            .ThrowsAsync(new InvalidOperationException("prefill failed"));

        var service = CreateService();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetStatelessFormBootstrap("stateless", "nb", ["model"])
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_PdfMode_DoesNotIncludeInitialValidationIssues()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);
        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, true, "nb");

        Assert.Null(result.ValidationIssues);
        Assert.All(result.DataModels.Values, dataModel => Assert.Null(dataModel.InitialValidationIssues));
        _validationService.Verify(
            x =>
                x.ValidateInstanceAtTask(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<string>(),
                    null,
                    true,
                    It.IsAny<string>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_PdfMode_ExcludesExpressionValidationConfig()
    {
        // Arrange
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata, hasValidationConfig: true);

        var service = CreateService();

        // Act
        var result = await service.GetInstanceFormBootstrap(
            instance,
            uiFolder: "Task_1",
            dataElementIdOverride: null,
            isPdf: true,
            language: "nb"
        );

        // Assert
        Assert.True(result.DataModels.ContainsKey("model"));
        Assert.Null(result.DataModels["model"].ExpressionValidationConfig);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_NotWritableInCurrentTask_ExcludesExpressionValidationConfig()
    {
        // Arrange
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");
        appMetadata.DataTypes.Single(dataType => dataType.Id == "model").TaskIds = ["Task_2"];

        SetupMocks(appMetadata, hasValidationConfig: true);

        var service = CreateService();

        // Act
        var result = await service.GetInstanceFormBootstrap(
            instance,
            uiFolder: "Task_1",
            dataElementIdOverride: null,
            isPdf: false,
            language: "nb"
        );

        // Assert
        Assert.True(result.DataModels.ContainsKey("model"));
        Assert.Null(result.DataModels["model"].ExpressionValidationConfig);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_IncludesStaticOptions()
    {
        // Arrange
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(
            appMetadata,
            staticOptions: new Dictionary<string, List<Dictionary<string, string>>>
            {
                ["countries"] = [new Dictionary<string, string>()],
                ["regions"] = [new Dictionary<string, string>()],
            }
        );
        _appOptionsService
            .Setup(x => x.GetOptions("countries", "nb", It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(
                new AppOptions
                {
                    Options =
                    [
                        new AppOption { Value = "NO", Label = "Norway" },
                        new AppOption { Value = "SE", Label = "Sweden" },
                    ],
                }
            );
        _appOptionsService
            .Setup(x => x.GetOptions("regions", "nb", It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new AppOptions { Options = [new AppOption { Value = "1", Label = "Region 1" }] });

        var service = CreateService();

        // Act
        var result = await service.GetInstanceFormBootstrap(
            instance,
            uiFolder: "Task_1",
            dataElementIdOverride: null,
            isPdf: false,
            language: "nb"
        );

        // Assert
        Assert.Equal(2, result.StaticOptions.Count);
        Assert.True(result.StaticOptions.ContainsKey("countries"));
        Assert.True(result.StaticOptions.ContainsKey("regions"));
        Assert.Equal(2, result.StaticOptions["countries"].Options.Count);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_PartialFailure_ReturnsRemainingValidData()
    {
        // Arrange
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(
            appMetadata,
            staticOptions: new Dictionary<string, List<Dictionary<string, string>>>
            {
                ["valid"] = [new Dictionary<string, string>()],
                ["invalid"] = [new Dictionary<string, string>()],
            }
        );
        _appOptionsService
            .Setup(x => x.GetOptions("valid", "nb", It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new AppOptions { Options = [new AppOption { Value = "1", Label = "Valid" }] });
        _appOptionsService
            .Setup(x => x.GetOptions("invalid", "nb", It.IsAny<Dictionary<string, string>>()))
            .ThrowsAsync(new Exception("Not found"));

        var service = CreateService();

        // Act
        var result = await service.GetInstanceFormBootstrap(
            instance,
            uiFolder: "Task_1",
            dataElementIdOverride: null,
            isPdf: false,
            language: "nb"
        );

        // Assert - Should return valid options, not fail entirely
        Assert.Single(result.StaticOptions);
        Assert.True(result.StaticOptions.ContainsKey("valid"));
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_WhenReferencedDataModelFailsToLoad_Throws()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model", "submodel");

        SetupMocks(
            appMetadata,
            layoutsJson: """
            {
                "page1": {
                    "data": {
                        "layout": [
                            {
                                "id": "field1",
                                "type": "Input",
                                "dataModelBindings": {
                                    "simpleBinding": {
                                        "field": "Name",
                                        "dataType": "submodel"
                                    }
                                }
                            }
                        ]
                    }
                }
            }
            """
        );
        _formDataReader
            .Setup(x =>
                x.ProcessLoadedFormData(
                    It.IsAny<Instance>(),
                    It.Is<DataElement>(d => d.DataType == "submodel"),
                    It.IsAny<object>(),
                    It.IsAny<bool>(),
                    It.IsAny<string?>(),
                    It.IsAny<Func<object, CancellationToken, Task>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ApplicationException("Failed to load submodel"));

        var service = CreateService();

        await Assert.ThrowsAsync<ApplicationException>(() =>
            service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb")
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_IncludesOptionsFromJsonFile_WhenComponentConfigIsDynamic()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        var dynamicReference = new Dictionary<string, List<Dictionary<string, string>>>
        {
            ["fileBased"] = [new Dictionary<string, string> { ["region"] = "europe" }],
        };
        SetupMocks(appMetadata, staticOptions: dynamicReference);

        _appOptionsFileHandler
            .Setup(x => x.ReadOptionsFromFile("fileBased"))
            .ReturnsAsync([new AppOption { Value = "1", Label = "From file" }]);

        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.True(result.StaticOptions.ContainsKey("fileBased"));
        Assert.Single(result.StaticOptions["fileBased"].Options);
        _appOptionsService.Verify(
            x => x.GetOptions("fileBased", It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()),
            Times.Never
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_IncludesDownstreamParametersForFetchedStaticOptions()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(
            appMetadata,
            staticOptions: new Dictionary<string, List<Dictionary<string, string>>>
            {
                ["countries"] = [new Dictionary<string, string>()],
                ["fileBased"] = [new Dictionary<string, string>()],
            }
        );

        _appOptionsFileHandler
            .Setup(x => x.ReadOptionsFromFile("fileBased"))
            .ReturnsAsync([new AppOption { Value = "1", Label = "From file" }]);
        _appOptionsService
            .Setup(x => x.GetOptions("countries", "nb", It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(
                new AppOptions
                {
                    Options = [new AppOption { Value = "NO", Label = "Norway" }],
                    Parameters = new Dictionary<string, string?> { ["version"] = "1", ["language"] = "nb" },
                }
            );

        var service = CreateService();
        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.Equal("version=1,language=nb", result.StaticOptions["countries"].DownstreamParameters);
        Assert.Null(result.StaticOptions["fileBased"].DownstreamParameters);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_DataElementIdOverride_ReturnsMatchingDataElement()
    {
        // Arrange
        var dataElementId = Guid.NewGuid().ToString();
        var instance = CreateTestInstance("Task_1", defaultDataElementId: dataElementId);
        var appMetadata = CreateAppMetadata("model", "submodel");

        SetupMocks(appMetadata, uiFolder: "subform", dataType: "submodel");

        var service = CreateService();

        // Act
        var result = await service.GetInstanceFormBootstrap(
            instance,
            uiFolder: "subform",
            dataElementIdOverride: dataElementId,
            isPdf: false,
            language: "nb"
        );

        // Assert
        Assert.True(result.DataModels.ContainsKey("submodel"));
        Assert.Equal(dataElementId, result.DataModels["submodel"].DataElementId);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_DataElementIdOverride_OnlyAppliesToDefaultDataType()
    {
        // Arrange
        var parentDataElementId = Guid.NewGuid().ToString();
        var subformDataElementId = Guid.NewGuid().ToString();
        var instance = CreateTestInstance(
            "Task_1",
            defaultDataElementId: parentDataElementId,
            submodelDataElementId: subformDataElementId
        );
        var appMetadata = CreateAppMetadata("model", "submodel");

        SetupMocks(appMetadata, uiFolder: "subform", dataType: "submodel");
        _appResources
            .Setup(x => x.GetLayoutsInFolder("subform"))
            .Returns(
                """
                {
                    "page1": {
                        "data": {
                            "layout": [
                                {
                                    "id": "field1",
                                    "type": "Input",
                                    "dataModelBindings": {
                                        "simpleBinding": {
                                            "field": "Name",
                                            "dataType": "model"
                                        }
                                    }
                                }
                            ]
                        }
                    }
                }
                """
            );

        var service = CreateService();

        // Act
        var result = await service.GetInstanceFormBootstrap(
            instance,
            uiFolder: "subform",
            dataElementIdOverride: subformDataElementId,
            isPdf: false,
            language: "nb"
        );

        // Assert
        Assert.Equal(subformDataElementId, result.DataModels["submodel"].DataElementId);
        Assert.Equal(parentDataElementId, result.DataModels["model"].DataElementId);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_FieldIssueWithoutDataElement_IsTaskIssue()
    {
        var parentDataElementId = Guid.NewGuid().ToString();
        var subformDataElementId = Guid.NewGuid().ToString();
        var instance = CreateTestInstance(
            "Task_1",
            defaultDataElementId: parentDataElementId,
            submodelDataElementId: subformDataElementId
        );
        var appMetadata = CreateAppMetadata("model", "submodel");

        SetupMocks(appMetadata, uiFolder: "subform", dataType: "submodel");
        _validationService
            .Setup(x => x.ValidateInstanceAtTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", null, true, "nb"))
            .ReturnsAsync([
                new ValidationIssueWithSource
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "required",
                    Description = "Field is required",
                    Source = "Required",
                    Field = "some.path",
                    DataElementId = null,
                },
            ]);

        var service = CreateService();
        var result = await service.GetInstanceFormBootstrap(instance, "subform", subformDataElementId, false, "nb");

        var issue = Assert.Single(result.ValidationIssues!);
        Assert.Equal("some.path", issue.Field);
        Assert.Null(issue.DataElementId);
        Assert.Null(result.DataModels["submodel"].InitialValidationIssues);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_WhenNonDefaultDataTypeHasMultipleDataElements_Throws()
    {
        var instance = CreateTestInstance("Task_1", includeExtraSubmodelElement: true);
        var appMetadata = CreateAppMetadata("model", "submodel");

        SetupMocks(appMetadata);
        _appResources
            .Setup(x => x.GetLayoutsInFolder("Task_1"))
            .Returns(
                """
                {
                    "page1": {
                        "data": {
                            "layout": [
                                {
                                    "id": "field1",
                                    "type": "Input",
                                    "dataModelBindings": {
                                        "simpleBinding": {
                                            "field": "Name",
                                            "dataType": "submodel"
                                        }
                                    }
                                }
                            ]
                        }
                    }
                }
                """
            );

        var service = CreateService();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb")
        );

        Assert.Contains("Multiple data elements found for data type 'submodel'", ex.Message);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_PassesLanguageToFormDataReader()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);

        var service = CreateService();
        await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nn");

        _formDataReader.Verify(
            x =>
                x.ProcessLoadedFormData(
                    instance,
                    It.Is<DataElement>(d => d.DataType == "model"),
                    It.IsAny<object>(),
                    true,
                    "nn",
                    null,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(ProcessStatus.Processing)]
    public async Task GetInstanceFormBootstrap_WhenNonIdle_ReturnsReadHookChangesWithoutPersisting(ProcessStatus status)
    {
        var instance = CreateTestInstance("Task_1");
        instance.Process.Status = status;
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);
        SetupMutatingReadHook();

        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.Equal("changed", Assert.IsType<DummyModel>(result.DataModels["model"].InitialData).Name);
        _mutationClient.Verify(
            x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_WhenIdle_PersistsReadHookChanges()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);
        SetupMutatingReadHook();
        _mutationClient
            .Setup(x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceMutationWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.Equal("changed", Assert.IsType<DummyModel>(result.DataModels["model"].InitialData).Name);
        _mutationClient.Verify(
            x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    // Storage refuses a change outside the data type's tasks, whoever makes it, the instance's service owner
    // included, and a change to a locked element unless its data type is bound to tasks.
    [InlineData(null, new[] { "Task_1" }, false, true)]
    [InlineData(null, new[] { "Task_2" }, false, false)]
    [InlineData("ttd", new[] { "Task_2" }, false, false)]
    [InlineData(null, null, true, false)]
    [InlineData(null, new[] { "Task_1" }, true, true)]
    public async Task GetInstanceFormBootstrap_PersistsReadHookChangesOnlyWhereStorageAcceptsThem(
        string? callerOrg,
        string[]? taskIds,
        bool locked,
        bool persisted
    )
    {
        var instance = CreateTestInstance("Task_1", locked: locked);
        instance.Org = "ttd";
        var appMetadata = CreateAppMetadata("model");
        appMetadata.DataTypes.Single(dataType => dataType.Id == "model").TaskIds = taskIds?.ToList();

        SetupMocks(appMetadata);
        SetupMutatingReadHook();
        _authenticationContext
            .Setup(x => x.Current)
            .Returns(
                callerOrg is null
                    ? TestAuthentication.GetUserAuthentication()
                    : TestAuthentication.GetServiceOwnerAuthentication(org: callerOrg)
            );
        _mutationClient
            .Setup(x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceMutationWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.Equal("changed", Assert.IsType<DummyModel>(result.DataModels["model"].InitialData).Name);
        _mutationClient.Verify(
            x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                ),
            persisted ? Times.Once() : Times.Never()
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_PersistsReadHookDataValues_WithoutAFormDataChange()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);
        SetupMutatingReadHook(hookInstance => hookInstance.DataValues = new() { ["read"] = "yes" }, changeModel: false);
        List<StorageInstanceMutationRequest> requests = CaptureMutationRequests(instance);

        await CreateService().GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        StorageInstanceMutationRequest request = Assert.Single(requests);
        Assert.Equal(new Dictionary<string, string?> { ["read"] = "yes" }, request.DataValues);
        Assert.Empty(request.UpdateDataElements);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_PersistsReadHookDataValues_AndDropsAFormDataChangeOutsideItsTasks()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");
        appMetadata.DataTypes.Single(dataType => dataType.Id == "model").TaskIds = ["Task_2"];

        SetupMocks(appMetadata);
        SetupMutatingReadHook(hookInstance => hookInstance.DataValues = new() { ["read"] = "yes" });
        List<StorageInstanceMutationRequest> requests = CaptureMutationRequests(instance);

        var result = await CreateService().GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.Equal("changed", Assert.IsType<DummyModel>(result.DataModels["model"].InitialData).Name);
        StorageInstanceMutationRequest request = Assert.Single(requests);
        Assert.Equal(new Dictionary<string, string?> { ["read"] = "yes" }, request.DataValues);
        Assert.Empty(request.UpdateDataElements);
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_WhenAcquireWinsReadHookPersistenceRace_IgnoresTypedStatusConflict()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");
        StorageProcessStatusConflictException conflict = await CreateProcessStatusConflictException();

        SetupMocks(appMetadata);
        SetupMutatingReadHook();
        _mutationClient
            .Setup(x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(conflict);

        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.Equal("changed", Assert.IsType<DummyModel>(result.DataModels["model"].InitialData).Name);
        _mutationClient.Verify(
            x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_WhenReadHookPersistenceHasUntypedConflict_Propagates()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");
        var conflict = new PlatformHttpException(HttpStatusCode.Conflict, "Conflict");

        SetupMocks(appMetadata);
        SetupMutatingReadHook();
        _mutationClient
            .Setup(x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(conflict);

        var service = CreateService();

        PlatformHttpException actual = await Assert.ThrowsAsync<PlatformHttpException>(() =>
            service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb")
        );

        Assert.Same(conflict, actual);
        _mutationClient.Verify(
            x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task GetInstanceFormBootstrap_IgnoresForbiddenWhenPersistingProcessDataReadChanges()
    {
        var instance = CreateTestInstance("Task_1");
        var appMetadata = CreateAppMetadata("model");

        SetupMocks(appMetadata);
        _formDataReader
            .Setup(x =>
                x.ProcessLoadedFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<bool>(),
                    It.IsAny<string?>(),
                    It.IsAny<Func<object, CancellationToken, Task>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    Instance _,
                    DataElement _,
                    object appModel,
                    bool _,
                    string? _,
                    Func<object, CancellationToken, Task>? _,
                    CancellationToken _
                ) =>
                {
                    ((DummyModel)appModel).Name = "changed";
                    return appModel;
                }
            );
        _mutationClient
            .Setup(x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new PlatformHttpException(HttpStatusCode.Forbidden, "Forbidden"));

        var service = CreateService();

        var result = await service.GetInstanceFormBootstrap(instance, "Task_1", null, false, "nb");

        Assert.True(result.DataModels.ContainsKey("model"));
        _mutationClient.Verify(
            x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    private List<StorageInstanceMutationRequest> CaptureMutationRequests(Instance instance)
    {
        var requests = new List<StorageInstanceMutationRequest>();
        _mutationClient
            .Setup(x =>
                x.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    int _,
                    Guid _,
                    StorageInstanceMutationRequest committed,
                    IReadOnlyDictionary<string, StorageInstanceMutationContent> _,
                    StorageAuthenticationMethod? _,
                    StorageWritePreconditions? _,
                    CancellationToken _
                ) => requests.Add(committed)
            )
            .ReturnsAsync(new InstanceMutationWithStorageMetadata(instance, StorageVersionMetadata.Empty));
        return requests;
    }

    private void SetupMutatingReadHook(Action<Instance>? changeInstance = null, bool changeModel = true)
    {
        _formDataReader
            .Setup(x =>
                x.ProcessLoadedFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<bool>(),
                    It.IsAny<string?>(),
                    It.IsAny<Func<object, CancellationToken, Task>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    Instance instance,
                    DataElement _,
                    object appModel,
                    bool _,
                    string? _,
                    Func<object, CancellationToken, Task>? _,
                    CancellationToken _
                ) =>
                {
                    if (changeModel)
                    {
                        ((DummyModel)appModel).Name = "changed";
                    }
                    changeInstance?.Invoke(instance);
                    return appModel;
                }
            );
    }

    private static async Task<StorageProcessStatusConflictException> CreateProcessStatusConflictException()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent(
                """{"type":"process_status_conflict"}""",
                Encoding.UTF8,
                "application/problem+json"
            ),
        };

        return Assert.IsType<StorageProcessStatusConflictException>(
            await StorageProcessStatusConflictException.TryCreate(response, CancellationToken.None)
        );
    }

    private static Instance CreateTestInstance(
        string taskId,
        bool locked = false,
        string? defaultDataElementId = null,
        string? submodelDataElementId = null,
        bool includeExtraSubmodelElement = false
    )
    {
        var elementId = defaultDataElementId ?? Guid.NewGuid().ToString();
        var data = new List<DataElement>
        {
            new()
            {
                Id = elementId,
                DataType = "model",
                Locked = locked,
                ContentType = "application/xml",
            },
            new()
            {
                Id = submodelDataElementId ?? Guid.NewGuid().ToString(),
                DataType = "submodel",
                Locked = false,
                ContentType = "application/xml",
            },
        };

        if (includeExtraSubmodelElement)
        {
            data.Add(
                new DataElement
                {
                    Id = Guid.NewGuid().ToString(),
                    DataType = "submodel",
                    Locked = false,
                    ContentType = "application/xml",
                }
            );
        }

        return new Instance
        {
            Id = "12345/a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = taskId } },
            Data = data,
        };
    }

    private static CalculationConfig ParseCalculationConfig(string json) =>
        JsonSerializer.Deserialize<CalculationConfig>(json)
        ?? throw new InvalidOperationException("The calculation configuration is null");

    private static ApplicationMetadata CreateAppMetadata(params string[] dataTypes) =>
        CreateAppMetadata(typeof(DummyModel), dataTypes);

    private static ApplicationMetadata CreateAppMetadata(Type modelType, params string[] dataTypes)
    {
        var allDataTypes = dataTypes.Append("submodel").Distinct().ToArray();
        return new ApplicationMetadata("ttd/test")
        {
            DataTypes = allDataTypes
                .Select(dt => new DataType
                {
                    Id = dt,
                    AppLogic = new ApplicationLogic { ClassRef = modelType.FullName! },
                    AllowedContentTypes = ["application/xml"],
                })
                .ToList(),
        };
    }

    private void SetupMocks(
        ApplicationMetadata appMetadata,
        string uiFolder = "Task_1",
        string dataType = "model",
        bool hasValidationConfig = false,
        Dictionary<string, List<Dictionary<string, string>>>? staticOptions = null,
        string? layoutsJson = null
    )
    {
        _appResources
            .Setup(x => x.GetLayoutsInFolder(It.IsAny<string>()))
            .Returns(layoutsJson ?? CreateLayoutsJson(staticOptions));
        _appResources.Setup(x => x.GetModelJsonSchema(It.IsAny<string>())).Returns("""{"type": "object"}""");
        _appResources
            .Setup(x => x.GetValidationConfiguration(It.IsAny<string>()))
            .Returns(hasValidationConfig ? """{"validations": []}""" : null);
        _appResources
            .Setup(x => x.GetLayoutSettingsForFolder(uiFolder))
            .Returns(new LayoutSettings { DefaultDataType = dataType });

        _appMetadata.Setup(x => x.ApplicationMetadata).Returns(appMetadata);
        _metadataDataClient
            .Setup(x =>
                x.GetDataBytesWithExpectedBlobVersionId(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageAuthenticationMethod>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new ModelSerializationService(_appModel).SerializeToXml(new DummyModel()).ToArray());
        _appOptionsFileHandler
            .Setup(x => x.ReadOptionsFromFile(It.IsAny<string>()))
            .ReturnsAsync((List<AppOption>?)null);

        _appOptionsService
            .Setup(x =>
                x.GetOptions(
                    It.IsAny<InstanceIdentifier>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Dictionary<string, string>>()
                )
            )
            .ReturnsAsync((AppOptions?)null);
        _appOptionsService
            .Setup(x => x.GetOptions(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new AppOptions { Options = [] });
        _validationService
            .Setup(x =>
                x.ValidateInstanceAtTask(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<string>(),
                    null,
                    true,
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync([]);
        _formDataReader
            .Setup(x => x.ReadStatelessFormData(It.IsAny<object>(), It.IsAny<string?>(), It.IsAny<InstanceOwner?>()))
            .Returns(Task.CompletedTask);

        _formDataReader
            .Setup(x =>
                x.ProcessLoadedFormData(
                    It.IsAny<Instance>(),
                    It.IsAny<DataElement>(),
                    It.IsAny<object>(),
                    It.IsAny<bool>(),
                    It.IsAny<string?>(),
                    It.IsAny<Func<object, CancellationToken, Task>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    Instance _,
                    DataElement _,
                    object appModel,
                    bool _,
                    string? _,
                    Func<object, CancellationToken, Task>? _,
                    CancellationToken _
                ) => appModel
            );
    }

    private void SetupStatelessMocks(
        ApplicationMetadata appMetadata,
        string uiFolder = "stateless",
        string dataType = "model",
        string? layoutsJson = null
    )
    {
        _appResources.Setup(x => x.GetLayoutsInFolder(It.IsAny<string>())).Returns(layoutsJson ?? CreateLayoutsJson());
        _appResources.Setup(x => x.GetModelJsonSchema(It.IsAny<string>())).Returns("""{"type": "object"}""");
        _appResources.Setup(x => x.GetValidationConfiguration(It.IsAny<string>())).Returns((string?)null);
        _appResources
            .Setup(x => x.GetLayoutSettingsForFolder(uiFolder))
            .Returns(new LayoutSettings { DefaultDataType = dataType });

        _appMetadata.Setup(x => x.ApplicationMetadata).Returns(appMetadata);
        _appOptionsFileHandler
            .Setup(x => x.ReadOptionsFromFile(It.IsAny<string>()))
            .ReturnsAsync((List<AppOption>?)null);
        _appOptionsService
            .Setup(x => x.GetOptions(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new AppOptions { Options = [] });

        // Default to unauthenticated - GetStatelessInstanceOwner returns null so only query-parameter prefill can run.
        _authenticationContext.Setup(x => x.Current).Returns(TestAuthentication.GetNoneAuthentication());
        _formDataReader
            .Setup(x => x.ReadStatelessFormData(It.IsAny<object>(), It.IsAny<string?>(), It.IsAny<InstanceOwner?>()))
            .Returns(Task.CompletedTask);
    }

    private static string CreateLayoutsJson(Dictionary<string, List<Dictionary<string, string>>>? staticOptions = null)
    {
        var components = new List<Dictionary<string, object?>>();
        if (staticOptions is not null)
        {
            foreach (var (optionsId, variants) in staticOptions)
            {
                foreach (var queryParameters in variants)
                {
                    var component = new Dictionary<string, object?>
                    {
                        ["id"] = Guid.NewGuid().ToString("N"),
                        ["type"] = "Dropdown",
                        ["optionsId"] = optionsId,
                    };

                    if (queryParameters.Count > 0)
                    {
                        component["queryParameters"] = queryParameters;
                    }

                    components.Add(component);
                }
            }
        }

        var layout = new Dictionary<string, object?>
        {
            ["page1"] = new Dictionary<string, object?>
            {
                ["data"] = new Dictionary<string, object?> { ["layout"] = components },
            },
        };

        return JsonSerializer.Serialize(layout);
    }
}

public class RowIdDummyModel
{
    public List<RowIdDummyItem> Items { get; set; } = [];
}

public class RowIdDummyItem
{
    [JsonPropertyName("altinnRowId")]
    public Guid AltinnRowId { get; set; }
}
