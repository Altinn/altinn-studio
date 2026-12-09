using System.ComponentModel.DataAnnotations;
using System.Net;
using Altinn.App.Api.Helpers.Patch;
using Altinn.App.Api.Models;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using DataType = Altinn.Platform.Storage.Interface.Models.DataType;

namespace Altinn.App.Core.Tests.Internal.Patch;

public sealed class PatchServiceTests : IDisposable
{
    // Test data
    private static readonly Guid _dataGuid = new("12345678-1234-1234-1234-123456789123");

    private readonly Instance _instance = new()
    {
        Id = "1337/12345678-1234-1234-1234-12345678912a",
        AppId = "ttd/test",
        Org = "ttd",
        InstanceOwner = new() { PartyId = "1337" },
        Data = [_dataElement],
        Process = new() { CurrentTask = new() { ElementId = "Task_1" } },
    };

    // Service mocks
    private readonly Mock<ILogger<ValidationService>> _vLoggerMock = new(MockBehavior.Loose);
    private readonly Mock<IDataClient> _dataClientMock = new(MockBehavior.Strict);
    private readonly Mock<IDataClientWithStorageMetadata> _metadataDataClientMock;
    private readonly Mock<IInstanceMutationClient> _mutationClientMock;
    private readonly Mock<IInstanceClient> _instanceClientMock = new(MockBehavior.Strict);
    private readonly Mock<IInstanceClientWithStorageMetadata> _metadataInstanceClientMock;
    private readonly Mock<IDataProcessor> _dataProcessorMock = new(MockBehavior.Strict);
    private readonly Mock<IAppModel> _appModelMock = new(MockBehavior.Strict);
    private readonly Mock<IAppMetadata> _appMetadataMock = new(MockBehavior.Strict);
    private readonly Mock<ITranslationService> _translationServiceMock = new(MockBehavior.Strict);
    private readonly TelemetrySink _telemetrySink = new();
    private readonly Mock<IHostEnvironment> _hostEnvironment = new(MockBehavior.Strict);
    private readonly Mock<IWebHostEnvironment> _webHostEnvironment = new(MockBehavior.Strict);
    private readonly Mock<IAppResources> _appResourcesMock = new(MockBehavior.Strict);
    private readonly Mock<IDataElementAccessChecker> _dataElementAccessCheckerMock = new(MockBehavior.Strict);
    private readonly Mock<ILogger<InternalPatchService>> _patchLoggerMock = new(MockBehavior.Loose);

    // ValidatorMocks
    private readonly Mock<IFormDataValidator> _formDataValidator = new(MockBehavior.Strict);
    private readonly Mock<IDataElementValidator> _dataElementValidator = new(MockBehavior.Strict);

    private readonly IServiceProvider _serviceProvider;

    // System under test
    private readonly InternalPatchService _patchService;
    private readonly ModelSerializationService _modelSerializationService;

    public PatchServiceTests()
    {
        _metadataDataClientMock = _dataClientMock.As<IDataClientWithStorageMetadata>();
        _mutationClientMock = _dataClientMock.As<IInstanceMutationClient>();
        _metadataInstanceClientMock = _instanceClientMock.As<IInstanceClientWithStorageMetadata>();

        var applicationMetadata = new ApplicationMetadata("ttd/test") { DataTypes = [_dataType] };
        _appMetadataMock.Setup(a => a.ApplicationMetadata).Returns(applicationMetadata).Verifiable(Times.AtLeastOnce);
        _appModelMock
            .Setup(a => a.GetModelType("Altinn.App.Core.Tests.Internal.Patch.PatchServiceTests+MyModel"))
            .Returns(typeof(MyModel))
            .Verifiable();
        _formDataValidator.SetupGet(v => v.NoIncrementalValidation).Returns(false);
        _formDataValidator.SetupGet(v => v.ShouldRunAfterRemovingHiddenData).Returns(false);
        _formDataValidator.Setup(fdv => fdv.DataType).Returns(_dataType.Id);
        _formDataValidator.Setup(fdv => fdv.ValidationSource).Returns("formDataValidator");
        _formDataValidator.Setup(fdv => fdv.HasRelevantChanges(It.IsAny<object>(), It.IsAny<object>())).Returns(true);
        _dataElementValidator.Setup(dev => dev.DataType).Returns(_dataType.Id);
        _dataElementValidator.Setup(dev => dev.ValidationSource).Returns("dataElementValidator");
        _dataElementValidator.SetupGet(fdv => fdv.NoIncrementalValidation).Returns(true);
        _dataClientMock
            .Setup(d =>
                d.UpdateBinaryData(
                    It.IsAny<InstanceIdentifier>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Stream>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(_dataElement)
            .Verifiable();
        _mutationClientMock
            .Setup(d =>
                d.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceMutationWithStorageMetadata(_instance, StorageVersionMetadata.Empty));

        _dataElementAccessCheckerMock
            .Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .ReturnsAsync(true);

        _hostEnvironment.SetupGet(h => h.EnvironmentName).Returns("Development");
        _webHostEnvironment.SetupGet(whe => whe.EnvironmentName).Returns("Development");
        var services = new ServiceCollection();
        services.AddAppImplementationFactory();
        services.AddSingleton<IDataElementValidator>(_dataElementValidator.Object);
        services.AddSingleton<IFormDataValidator>(_formDataValidator.Object);
        services.AddSingleton<IValidatorFactory, ValidatorFactory>();
        services.AddTransient<InstanceDataUnitOfWorkInitializer>();
        services.AddSingleton(_appMetadataMock.Object);
        services.AddSingleton(_dataProcessorMock.Object);
        services.AddSingleton(_appResourcesMock.Object);
        services.AddSingleton(_translationServiceMock.Object);
        services.AddSingleton<IDataClient>(_dataClientMock.Object);
        services.AddSingleton<IDataClientWithStorageMetadata>(_metadataDataClientMock.Object);
        services.AddSingleton<IInstanceMutationClient>(_mutationClientMock.Object);
        services.AddSingleton<IInstanceClient>(_instanceClientMock.Object);
        services.AddSingleton<IInstanceClientWithStorageMetadata>(_metadataInstanceClientMock.Object);
        services.AddSingleton(_dataElementAccessCheckerMock.Object);
        services.AddSingleton(_patchLoggerMock.Object);
        _modelSerializationService = new ModelSerializationService(_appModelMock.Object);
        services.AddSingleton(_modelSerializationService);
        services.Configure<GeneralSettings>(_ => { });
        services.AddSingleton(_hostEnvironment.Object);

        _serviceProvider = services.BuildStrictServiceProvider();
        var validatorFactory = _serviceProvider.GetRequiredService<IValidatorFactory>();
        var validationService = new ValidationService(
            validatorFactory,
            _translationServiceMock.Object,
            new ValidatorStorageReadCheck(_hostEnvironment.Object, NullLogger<ValidatorStorageReadCheck>.Instance),
            _vLoggerMock.Object
        );

        _patchService = new InternalPatchService(
            validationService,
            _webHostEnvironment.Object,
            _serviceProvider,
            _telemetrySink.Object
        );
    }

    private static readonly DataType _dataType = new()
    {
        Id = "dataTypeId",
        AppLogic = new() { ClassRef = "Altinn.App.Core.Tests.Internal.Patch.PatchServiceTests+MyModel" },
        TaskIds = ["Task_1"],
    };

    private static readonly DataElement _dataElement = new()
    {
        Id = _dataGuid.ToString(),
        DataType = _dataType.Id,
        ContentType = "application/xml",
    };

    public class MyModel
    {
        [MinLength(20)]
        public string? Name { get; set; }

        public DateTime? BirthDate { get; set; }
    }

    [Fact]
    public async Task Test_Ok()
    {
        var jsonPatch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/Name", "value": "Test Testesen" }
            ]
            """
        );
        List<string> ignoredValidators = new List<string> { "required" };
        var oldModel = new MyModel { Name = "OrginaltNavn" };
        SetupDataClient(oldModel);
        var validationIssues = new List<ValidationIssue>()
        {
            new() { Severity = ValidationIssueSeverity.Error, Description = "First error" },
        };

        _dataProcessorMock
            .Setup(d =>
                d.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid>(),
                    It.IsAny<MyModel>(),
                    It.IsAny<MyModel?>(),
                    null
                )
            )
            .Returns(() => Task.CompletedTask);
        _formDataValidator
            .Setup(fdv =>
                fdv.ValidateFormData(
                    It.Is<Instance>(i => i == _instance),
                    It.Is<DataElement>(de => de == _dataElement),
                    It.IsAny<MyModel>(),
                    null
                )
            )
            .ReturnsAsync(validationIssues);

        // Act
        var patches = new Dictionary<Guid, List<JsonPatchOperation>>() { { _dataGuid, jsonPatch } };
        var response = await _patchService.ApplyPatches(_instance, patches, null, ignoredValidators);

        // Assert
        response.Should().NotBeNull();
        response.Success.Should().BeTrue();
        response.Ok.Should().NotBeNull();
        var res = response.Ok!;
        var change = res.FormDataChanges.FormDataChanges.Should().ContainSingle().Which;
        change.DataElementIdentifier.Id.Should().Be(_dataGuid.ToString());
        change.CurrentFormData.Should().BeOfType<MyModel>().Subject.Name.Should().Be("Test Testesen");
        var validator = res.ValidationIssues.Should().ContainSingle().Which;
        validator.Source.Should().Be("formDataValidator");
        var issue = validator.Issues.Should().ContainSingle().Which;
        issue.Description.Should().Be("First error");
        _dataProcessorMock.Verify(d =>
            d.ProcessDataWrite(It.IsAny<Instance>(), It.IsAny<Guid>(), It.IsAny<MyModel>(), It.IsAny<MyModel?>(), null)
        );

        await Verify(_telemetrySink.GetSnapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyPatches_WhenExpectedProcessStateVersionMatchesOrCurrentUnavailable_Succeeds(
        bool versionAvailable
    )
    {
        const int expectedVersion = 3;
        StorageVersionMetadata versions = versionAvailable
            ? new StorageVersionMetadata(InstanceVersion: 8, ProcessStateVersion: expectedVersion)
            : StorageVersionMetadata.Empty;

        var jsonPatch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/Name", "value": "Test Testesen" }
            ]
            """
        );
        var oldModel = new MyModel { Name = "OrginaltNavn" };
        SetupDataClient(oldModel);
        _dataProcessorMock
            .Setup(d =>
                d.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid>(),
                    It.IsAny<MyModel>(),
                    It.IsAny<MyModel?>(),
                    null
                )
            )
            .Returns(Task.CompletedTask);
        _formDataValidator
            .Setup(fdv =>
                fdv.ValidateFormData(
                    It.Is<Instance>(i => i == _instance),
                    It.Is<DataElement>(de => de == _dataElement),
                    It.IsAny<MyModel>(),
                    null
                )
            )
            .ReturnsAsync([]);

        var patches = new Dictionary<Guid, List<JsonPatchOperation>>() { { _dataGuid, jsonPatch } };
        var response = await _patchService.ApplyPatches(
            _instance,
            versions,
            patches,
            language: null,
            ignoredValidators: null,
            expectedProcessStateVersion: expectedVersion
        );

        response.Success.Should().BeTrue();
        _mutationClientMock.Verify(
            d =>
                d.CommitInstanceMutationWithStorageMetadata(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.Is<StorageWritePreconditions?>(preconditions =>
                        (preconditions == null ? null : preconditions.ProcessStateVersion)
                        == (versionAvailable ? expectedVersion : null)
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        _patchLoggerMock.Verify(
            logger =>
                logger.Log(
                    LogLevel.Debug,
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>((value, _) => value.ToString()!.Contains("current version is unavailable")),
                    It.IsAny<Exception?>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            versionAvailable ? Times.Never() : Times.Once()
        );
    }

    [Fact]
    public async Task ApplyPatches_WhenExpectedProcessStateVersionIsGreaterThanCurrent_ThrowsBeforeDataIsTouched()
    {
        var versions = new StorageVersionMetadata(InstanceVersion: 8, ProcessStateVersion: 3);
        var jsonPatch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "replace", "path": "/Name", "value": "Test Testesen" }
            ]
            """
        );
        var patches = new Dictionary<Guid, List<JsonPatchOperation>>() { { _dataGuid, jsonPatch } };

        var exception = await Assert.ThrowsAsync<ProcessStateStaleException>(() =>
            _patchService.ApplyPatches(
                _instance,
                versions,
                patches,
                language: null,
                ignoredValidators: null,
                expectedProcessStateVersion: 4
            )
        );

        Assert.Equal(4, exception.ExpectedVersion);
        Assert.Equal(3, exception.ActualVersion);
        Assert.Contains("Expected process-state version 4", exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
        _metadataDataClientMock.Verify(
            d =>
                d.GetDataBytesWithExpectedBlobVersionId(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        _mutationClientMock.Verify(
            d =>
                d.CommitInstanceMutationWithStorageMetadata(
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
    public async Task Test_JsonPatchTest_fail()
    {
        var jsonPatch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "test", "path": "/Name", "value": "NotOriginalName" },
                { "op": "replace", "path": "/Name", "value": "Test Testesen" }
            ]
            """
        );
        List<string> ignoredValidators = new List<string> { "required" };
        var oldModel = new MyModel { Name = "OrginaltNavn" };
        SetupDataClient(oldModel);
        var validationIssues = new List<ValidationIssue>()
        {
            new() { Severity = ValidationIssueSeverity.Error, Description = "First error" },
        };

        _dataProcessorMock
            .Setup(d =>
                d.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid>(),
                    It.IsAny<MyModel>(),
                    It.IsAny<MyModel?>(),
                    null
                )
            )
            .Returns(() => Task.CompletedTask);
        _formDataValidator
            .Setup(fdv =>
                fdv.ValidateFormData(
                    It.Is<Instance>(i => i == _instance),
                    It.Is<DataElement>(de => de == _dataElement),
                    It.IsAny<MyModel>(),
                    null
                )
            )
            .ReturnsAsync(validationIssues);

        // Act
        var patches = new Dictionary<Guid, List<JsonPatchOperation>>() { { _dataGuid, jsonPatch } };
        var response = await _patchService.ApplyPatches(_instance, patches, null, ignoredValidators);

        // Assert
        response.Should().NotBeNull();
        response.Success.Should().BeFalse();
        var err = response.Error;
        err.Should().NotBeNull();
        err!.Title.Should().Be("Precondition in patch failed");
        err.Detail.Should().Be("Test operation 0 failed: the value at `/Name` is not equal to the expected value.");
        err.Status.Should().Be(StatusCodes.Status409Conflict);
        var errType = err.Should().BeOfType<DataPatchError>().Which;
        errType.PreviousModel.Should().BeEquivalentTo(oldModel);
        errType.DataElementId.Should().Be(_dataGuid);
        errType.PatchOperationIndex.Should().Be(0);
    }

    [Fact]
    public async Task Test_JsonPatch_does_not_deserialize()
    {
        var jsonPatch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "add", "path": "/Age", "value": 1 }
            ]
            """
        );
        List<string> ignoredValidators = new List<string> { "required" };
        var oldModel = new MyModel { Name = "OrginaltNavn" };
        SetupDataClient(oldModel);
        var validationIssues = new List<ValidationIssue>()
        {
            new() { Severity = ValidationIssueSeverity.Error, Description = "First error" },
        };

        _dataProcessorMock
            .Setup(d =>
                d.ProcessDataWrite(
                    It.IsAny<Instance>(),
                    It.IsAny<Guid>(),
                    It.IsAny<MyModel>(),
                    It.IsAny<MyModel?>(),
                    null
                )
            )
            .Returns(() => Task.CompletedTask);
        _formDataValidator
            .Setup(fdv =>
                fdv.ValidateFormData(
                    It.Is<Instance>(i => i == _instance),
                    It.Is<DataElement>(de => de == _dataElement),
                    It.IsAny<MyModel>(),
                    null
                )
            )
            .ReturnsAsync(validationIssues);

        // Act
        var patches = new Dictionary<Guid, List<JsonPatchOperation>>() { { _dataGuid, jsonPatch } };
        var response = await _patchService.ApplyPatches(_instance, patches, null, ignoredValidators);

        // Assert
        response.Should().NotBeNull();
        var err = response.Error;
        err.Should().NotBeNull();
        err!.Title.Should().Be("Patch operation did not deserialize");
        err.Detail.Should()
            .Be(
                "The JSON property 'Age' could not be mapped to any .NET member contained in type 'Altinn.App.Core.Tests.Internal.Patch.PatchServiceTests+MyModel'."
            );
        err.Status.Should().Be((int)HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task ApplyPatches_WhenValueDoesNotConvertToPropertyType_ReturnsUnprocessableEntity()
    {
        var jsonPatch = JsonPatchOperation.ParseList(
            """
            [
                { "op": "add", "path": "/BirthDate", "value": "32.13.2026" }
            ]
            """
        );
        SetupDataClient(new MyModel());

        var patches = new Dictionary<Guid, List<JsonPatchOperation>>() { { _dataGuid, jsonPatch } };
        var response = await _patchService.ApplyPatches(_instance, patches, null, null);

        var err = response.Error;
        err.Should().NotBeNull();
        err!.Title.Should().Be("Patch operation did not deserialize");
        err.Detail.Should().Contain("BirthDate");
        err.Status.Should().Be((int)HttpStatusCode.UnprocessableEntity);
    }

    private void SetupDataClient(MyModel oldModel)
    {
        _metadataDataClientMock
            .Setup(d =>
                d.GetDataBytesWithExpectedBlobVersionId(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(_modelSerializationService.SerializeToXml(oldModel).ToArray())
            .Verifiable();
    }

    public void Dispose()
    {
        _telemetrySink.Dispose();
        if (_serviceProvider is IDisposable disposable)
            disposable.Dispose();
    }
}
