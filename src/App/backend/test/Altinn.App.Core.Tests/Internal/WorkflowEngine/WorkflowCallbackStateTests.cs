using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class WorkflowCallbackStateTests
{
    [Fact]
    public async Task CaptureState_PreservesStorageVersionsAndInstanceBlobVersionId()
    {
        string dataElementId = Guid.NewGuid().ToString();
        var dataElement = new DataElement
        {
            Id = dataElementId,
            DataType = "attachment",
            BlobVersionId = "blob-version-capture",
        };
        var instance = new Instance
        {
            Id = $"1337/{Guid.NewGuid()}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Data = [dataElement],
        };
        var versions = new StorageVersionMetadata(InstanceVersion: 21, ProcessStateVersion: 14);
        InstanceDataUnitOfWork unitOfWork = CreateUnitOfWork(instance, versions);
        WorkflowStateSigner stateSigner = CreateStateSigner();
        var service = new WorkflowCallbackStateService(
            null!,
            new ModelSerializationService(null!),
            null!,
            null!,
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

        string state = await service.CaptureState(unitOfWork);
        WorkflowCallbackState? deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(
            stateSigner.Verify(state, SigningDomain.CallbackState)
        );

        Assert.NotNull(deserialized);
        Assert.Equal(21, deserialized.InstanceVersion);
        Assert.Equal(14, deserialized.ProcessStateVersion);
        Assert.Equal("blob-version-capture", Assert.Single(deserialized.Instance.Data).BlobVersionId);
    }

    [Theory]
    [InlineData(ProcessStatus.Processing)]
    [InlineData(ProcessStatus.Idle)]
    public async Task CaptureRestoreRecapture_PreservesProcessStatus(ProcessStatus status)
    {
        Guid instanceGuid = Guid.NewGuid();
        var instance = new Instance
        {
            Id = $"1337/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = new ProcessState
            {
                Status = status,
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1", AltinnTaskType = "data" },
            },
            Data = [],
        };
        var versions = new StorageVersionMetadata(InstanceVersion: 21, ProcessStateVersion: 14);
        WorkflowStateSigner stateSigner = CreateStateSigner();
        var appMetadata = new Mock<IAppMetadata>();
        appMetadata
            .Setup(x => x.ApplicationMetadata)
            .Returns(new ApplicationMetadata("ttd/test-app") { DataTypes = [] });
        var service = new WorkflowCallbackStateService(
            CreateUnitOfWorkInitializer(appMetadata.Object),
            new ModelSerializationService(null!),
            appMetadata.Object,
            Mock.Of<IAppModel>(),
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );
        string captured = await service.CaptureState(CreateUnitOfWork(instance, versions));
        (InstanceDataUnitOfWork restored, _) = await service.RestoreState(
            new InstanceIdentifier(1337, instanceGuid),
            captured,
            "nb"
        );
        string recaptured = await service.CaptureState(restored);
        WorkflowCallbackState? roundTrip = JsonSerializer.Deserialize<WorkflowCallbackState>(
            stateSigner.Verify(recaptured, SigningDomain.CallbackState)
        );

        Assert.Equal(status, restored.Instance.Process?.Status);
        Assert.NotNull(roundTrip);
        Assert.Equal(status, roundTrip.Instance.Process?.Status);
        Assert.Equal(21, roundTrip.InstanceVersion);
        Assert.Equal(14, roundTrip.ProcessStateVersion);
    }

    [Theory]
    [InlineData(null, 7, "instanceVersion: missing")]
    [InlineData(11, null, "processStateVersion: missing")]
    public async Task CaptureState_WhenStorageVersionIsMissing_RejectsBeforeSigning(
        int? instanceVersion,
        int? processStateVersion,
        string expectedMissingVersion
    )
    {
        var instance = new Instance
        {
            Id = $"1337/{Guid.NewGuid()}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1", AltinnTaskType = "data" },
            },
            Data = [],
        };
        InstanceDataUnitOfWork unitOfWork = CreateUnitOfWork(
            instance,
            new StorageVersionMetadata(instanceVersion, processStateVersion)
        );
        var secretProviderMock = new Mock<IWorkflowCallbackSecretProvider>(MockBehavior.Strict);
        var service = new WorkflowCallbackStateService(
            null!,
            new ModelSerializationService(null!),
            null!,
            null!,
            new WorkflowStateSigner(secretProviderMock.Object),
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CaptureState(unitOfWork)
        );

        Assert.Contains($"instance '{instance.Id}'", exception.Message);
        Assert.Contains(expectedMissingVersion, exception.Message);
        secretProviderMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RestoreState_TargetsRouteInstanceAndCarriesStorageVersions()
    {
        Guid instanceGuid = Guid.NewGuid();
        string dataElementId = Guid.NewGuid().ToString();
        var instance = new Instance
        {
            Id = $"1337/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Data =
            [
                new DataElement
                {
                    Id = dataElementId,
                    DataType = "attachment",
                    BlobVersionId = "blob-version-restore",
                },
            ],
        };
        WorkflowStateSigner stateSigner = CreateStateSigner();
        string state = stateSigner.Sign(
            JsonSerializer.Serialize(
                new WorkflowCallbackState
                {
                    Instance = instance,
                    InstanceVersion = 31,
                    ProcessStateVersion = 22,
                    FormData = [],
                }
            ),
            SigningDomain.CallbackState
        );
        var appMetadataMock = new Mock<IAppMetadata>();
        appMetadataMock
            .Setup(x => x.ApplicationMetadata)
            .Returns(new ApplicationMetadata("ttd/test-app") { DataTypes = [] });
        var initializer = CreateUnitOfWorkInitializer(appMetadataMock.Object);
        var service = new WorkflowCallbackStateService(
            initializer,
            new ModelSerializationService(null!),
            appMetadataMock.Object,
            Mock.Of<IAppModel>(),
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

        (InstanceDataUnitOfWork unitOfWork, _) = await service.RestoreState(
            new InstanceIdentifier(1337, instanceGuid),
            state,
            "nb"
        );

        Assert.Equal(31, unitOfWork.StorageVersions.InstanceVersion);
        Assert.Equal(22, unitOfWork.StorageVersions.ProcessStateVersion);
        Assert.Equal("blob-version-restore", Assert.Single(unitOfWork.Instance.Data).BlobVersionId);

        InstanceDataUnitOfWork followUpUnitOfWork = await initializer.Init(
            unitOfWork.Instance,
            unitOfWork.StorageVersions,
            null,
            "nb"
        );
        string followUpState = await service.CaptureState(followUpUnitOfWork);
        WorkflowCallbackState? followUp = JsonSerializer.Deserialize<WorkflowCallbackState>(
            stateSigner.Verify(followUpState, SigningDomain.CallbackState)
        );
        Assert.NotNull(followUp);
        Assert.Equal(31, followUp.InstanceVersion);
        Assert.Equal(22, followUp.ProcessStateVersion);
    }

    [Theory]
    [InlineData("instanceVersion", "missing")]
    [InlineData("processStateVersion", "missing")]
    [InlineData("instanceVersion", "null")]
    [InlineData("processStateVersion", "null")]
    [InlineData("instanceVersion", "wrongType")]
    [InlineData("processStateVersion", "wrongType")]
    public async Task RestoreState_WhenRequiredStorageVersionIsMalformed_RejectsAtServiceBoundary(
        string property,
        string malformedValue
    )
    {
        Guid instanceGuid = Guid.NewGuid();
        var instance = new Instance
        {
            Id = $"1337/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Data = [],
        };
        WorkflowStateSigner stateSigner = CreateStateSigner();
        JsonObject payload = JsonSerializer
            .SerializeToNode(
                new WorkflowCallbackState
                {
                    Instance = instance,
                    InstanceVersion = 31,
                    ProcessStateVersion = 22,
                    FormData = [],
                }
            )!
            .AsObject();
        switch (malformedValue)
        {
            case "missing":
                Assert.True(payload.Remove(property));
                break;
            case "null":
                payload[property] = null;
                break;
            case "wrongType":
                payload[property] = "not-an-integer";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(malformedValue), malformedValue, null);
        }
        string state = stateSigner.Sign(payload.ToJsonString(), SigningDomain.CallbackState);
        var service = new WorkflowCallbackStateService(
            null!,
            null!,
            null!,
            null!,
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

        WorkflowCallbackStateException exception = await Assert.ThrowsAsync<WorkflowCallbackStateException>(() =>
            service.RestoreState(new InstanceIdentifier(1337, instanceGuid), state, "nb")
        );

        Assert.IsType<JsonException>(exception.InnerException);
        Assert.Contains("complete workflow callback state", exception.Message);
    }

    [Fact]
    public async Task RestoreState_WithPreloadedFormData_RestoresContextAndUsesServiceOwnerForLazyBinaryRead()
    {
        const int instanceOwnerPartyId = 1337;
        const string taskId = "Task_Restore";
        const string language = "nn";
        Guid instanceGuid = Guid.NewGuid();
        Guid formDataGuid = Guid.NewGuid();
        Guid attachmentGuid = Guid.NewGuid();
        byte[] attachmentBytes = [1, 2, 3];
        var formDataType = new DataType
        {
            Id = "model",
            AllowedContentTypes = ["application/json"],
            AppLogic = new ApplicationLogic { ClassRef = typeof(CallbackForm).FullName },
        };
        var attachmentDataType = new DataType { Id = "attachment", AllowedContentTypes = ["application/octet-stream"] };
        var formDataElement = new DataElement
        {
            Id = formDataGuid.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = formDataType.Id,
            ContentType = "application/json",
            BlobVersionId = "blob-version-form",
        };
        var attachmentDataElement = new DataElement
        {
            Id = attachmentGuid.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = attachmentDataType.Id,
            ContentType = "application/octet-stream",
            BlobVersionId = "blob-version-attachment",
        };
        var instance = new Instance
        {
            Id = $"{instanceOwnerPartyId}/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerPartyId.ToString() },
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = taskId, AltinnTaskType = "data" },
            },
            Data = [formDataElement, attachmentDataElement],
        };
        WorkflowStateSigner stateSigner = CreateStateSigner();
        string state = stateSigner.Sign(
            JsonSerializer.Serialize(
                new WorkflowCallbackState
                {
                    Instance = instance,
                    InstanceVersion = 31,
                    ProcessStateVersion = 22,
                    FormData =
                    [
                        new FormDataEntry
                        {
                            Id = formDataElement.Id,
                            DataType = formDataType.Id,
                            Data = JsonSerializer.SerializeToElement(
                                new CallbackForm { Status = "restored", Amount = 42 }
                            ),
                        },
                    ],
                }
            ),
            SigningDomain.CallbackState
        );
        var applicationMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes = [formDataType, attachmentDataType],
        };
        var appMetadataMock = new Mock<IAppMetadata>(MockBehavior.Strict);
        appMetadataMock.Setup(x => x.ApplicationMetadata).Returns(applicationMetadata);
        var appModelMock = new Mock<IAppModel>(MockBehavior.Strict);
        appModelMock.Setup(x => x.GetModelType(typeof(CallbackForm).FullName!)).Returns(typeof(CallbackForm));
        var dataClientMock = new Mock<IDataClient>(MockBehavior.Strict);
        Mock<IDataClientWithStorageMetadata> metadataClientMock = dataClientMock.As<IDataClientWithStorageMetadata>();
        StorageAuthenticationMethod? capturedAuthenticationMethod = null;
        metadataClientMock
            .Setup(x =>
                x.GetBlobVersionBytes(
                    instanceOwnerPartyId,
                    instanceGuid,
                    attachmentGuid,
                    attachmentDataElement.BlobVersionId,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<int, Guid, Guid, string, StorageAuthenticationMethod?, CancellationToken>(
                (_, _, _, _, authenticationMethod, _) => capturedAuthenticationMethod = authenticationMethod
            )
            .ReturnsAsync(attachmentBytes);
        InstanceDataUnitOfWorkInitializer initializer = CreateUnitOfWorkInitializer(
            appMetadataMock.Object,
            dataClientMock
        );
        var modelSerializationService = new ModelSerializationService(appModelMock.Object);
        var service = new WorkflowCallbackStateService(
            initializer,
            modelSerializationService,
            appMetadataMock.Object,
            appModelMock.Object,
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

        (InstanceDataUnitOfWork unitOfWork, _) = await service.RestoreState(
            new InstanceIdentifier(instanceOwnerPartyId, instanceGuid),
            state,
            language
        );

        Assert.Equal(instance.Id, unitOfWork.Instance.Id);
        Assert.Equal(taskId, unitOfWork.TaskId);
        Assert.Equal(language, unitOfWork.Language);
        Assert.Equal(31, unitOfWork.StorageVersions.InstanceVersion);
        Assert.Equal(22, unitOfWork.StorageVersions.ProcessStateVersion);
        Assert.Equal("blob-version-form", unitOfWork.GetDataElement(formDataElement).BlobVersionId);
        Assert.Equal("blob-version-attachment", unitOfWork.GetDataElement(attachmentDataElement).BlobVersionId);

        var restoredFormData = Assert.IsType<CallbackForm>(await unitOfWork.GetFormData(formDataElement));
        Assert.Equal("restored", restoredFormData.Status);
        Assert.Equal(42, restoredFormData.Amount);
        metadataClientMock.Verify(
            x =>
                x.GetDataBytesWithExpectedBlobVersionId(
                    instanceOwnerPartyId,
                    instanceGuid,
                    formDataGuid,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );

        ReadOnlyMemory<byte> restoredAttachment = await unitOfWork.GetBinaryData(attachmentDataElement);

        Assert.True(restoredAttachment.Span.SequenceEqual(attachmentBytes));
        Assert.Equal(StorageAuthenticationMethod.ServiceOwner(), capturedAuthenticationMethod);
        metadataClientMock.Verify(
            x =>
                x.GetBlobVersionBytes(
                    instanceOwnerPartyId,
                    instanceGuid,
                    attachmentGuid,
                    attachmentDataElement.BlobVersionId!,
                    StorageAuthenticationMethod.ServiceOwner(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task RestoreState_ReadsAnElementByTheBlobVersionTheStateListsWithoutReadingItAsItIsNow()
    {
        byte[] capturedBytes = [1, 2, 3];
        RestoredAttachment restored = await RestoreStateWithAttachment(HttpStatusCode.NotFound, capturedBytes);

        ReadOnlyMemory<byte> bytes = await restored.UnitOfWork.GetBinaryData(restored.Attachment);

        Assert.True(bytes.Span.SequenceEqual(capturedBytes));
        restored.DataClient.Verify(
            x =>
                x.GetBlobVersionBytes(
                    restored.InstanceOwnerPartyId,
                    restored.InstanceGuid,
                    Guid.Parse(restored.Attachment.Id),
                    restored.Attachment.BlobVersionId,
                    StorageAuthenticationMethod.ServiceOwner(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        restored.DataClient.Verify(
            x =>
                x.GetDataBytesWithExpectedBlobVersionId(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task RestoreState_WhenStorageDoesNotHaveTheBlobVersion_ReadsTheElementAsItIsNow()
    {
        byte[] currentBytes = [4, 5, 6];
        RestoredAttachment restored = await RestoreStateWithAttachment(
            currentReadStatus: null,
            capturedBytes: null,
            currentBytes
        );

        ReadOnlyMemory<byte> bytes = await restored.UnitOfWork.GetBinaryData(restored.Attachment);

        Assert.True(bytes.Span.SequenceEqual(currentBytes));
        restored.DataClient.Verify(
            x =>
                x.GetDataBytesWithExpectedBlobVersionId(
                    restored.InstanceOwnerPartyId,
                    restored.InstanceGuid,
                    Guid.Parse(restored.Attachment.Id),
                    StorageAuthenticationMethod.ServiceOwner(),
                    restored.Attachment.BlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task RestoreState_WhenAnElementIsGoneAndStorageNoLongerKeepsTheCapturedBlobVersion_FailsWithTheNotFound()
    {
        RestoredAttachment restored = await RestoreStateWithAttachment(HttpStatusCode.NotFound, capturedBytes: null);

        PlatformHttpException exception = await Assert.ThrowsAsync<PlatformHttpException>(() =>
            restored.UnitOfWork.GetBinaryData(restored.Attachment)
        );

        Assert.Equal(HttpStatusCode.NotFound, exception.Response.StatusCode);
    }

    [Fact]
    public async Task RestoreState_WhenAnElementIsReplacedAndStorageNoLongerKeepsTheCapturedBlobVersion_FailsWithTheConflict()
    {
        RestoredAttachment restored = await RestoreStateWithAttachment(
            HttpStatusCode.PreconditionFailed,
            capturedBytes: null
        );

        DataElementContentConflictException exception = await Assert.ThrowsAsync<DataElementContentConflictException>(
            () =>
                restored.UnitOfWork.GetBinaryData(restored.Attachment)
        );

        Assert.Equal(Guid.Parse(restored.Attachment.Id), exception.DataElementId);
    }

    [Theory]
    [InlineData(null, "Development", true)]
    [InlineData(null, "Staging", false)]
    [InlineData(null, "Production", false)]
    [InlineData(null, "SomethingElse", false)]
    [InlineData(false, "Development", false)]
    [InlineData(true, "Staging", true)]
    [InlineData(true, "Production", true)]
    public async Task CaptureState_CarriesDataModelsOnlyInDevelopmentUnlessTheSettingSaysOtherwise(
        bool? setting,
        string environmentName,
        bool expectDataModels
    )
    {
        Guid instanceGuid = Guid.NewGuid();
        var formDataType = new DataType
        {
            Id = "model",
            AllowedContentTypes = ["application/json"],
            AppLogic = new ApplicationLogic { ClassRef = typeof(CallbackForm).FullName },
        };
        var formDataElement = new DataElement
        {
            Id = Guid.NewGuid().ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = formDataType.Id,
            ContentType = "application/json",
            BlobVersionId = "blob-version-form",
        };
        var instance = new Instance
        {
            Id = $"1337/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Data = [formDataElement],
        };
        var dataClientMock = new Mock<IDataClient>(MockBehavior.Strict);
        Mock<IDataClientWithStorageMetadata> metadataClientMock = dataClientMock.As<IDataClientWithStorageMetadata>();
        Mock<IInstanceMutationClient> mutationClientMock = dataClientMock.As<IInstanceMutationClient>();
        InstanceDataUnitOfWork unitOfWork = new(
            instance,
            new StorageVersionMetadata(InstanceVersion: 3, ProcessStateVersion: 2),
            metadataClientMock.Object,
            mutationClientMock.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new ApplicationMetadata("ttd/test-app") { DataTypes = [formDataType] },
            Mock.Of<ITranslationService>(),
            new ModelSerializationService(null!),
            Mock.Of<IAppResources>(),
            Options.Create(new FrontEndSettings()),
            taskId: null,
            language: null
        );
        unitOfWork.PreloadFormData(
            formDataElement,
            FormDataWrapperFactory.Create(
                new CallbackForm { Status = "cached", Amount = 3 },
                formDataType,
                formDataElement
            )
        );
        WorkflowStateSigner stateSigner = CreateStateSigner();
        var service = new WorkflowCallbackStateService(
            null!,
            new ModelSerializationService(null!),
            null!,
            null!,
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings { CacheFormDataInWorkflowState = setting }),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == environmentName)
        );

        string state = await service.CaptureState(unitOfWork);
        WorkflowCallbackState? deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(
            stateSigner.Verify(state, SigningDomain.CallbackState)
        );

        Assert.NotNull(deserialized);
        Assert.Equal("blob-version-form", Assert.Single(deserialized.Instance.Data).BlobVersionId);
        if (expectDataModels)
        {
            FormDataEntry entry = Assert.Single(deserialized.FormData);
            Assert.Equal("cached", entry.Data.GetProperty("status").GetString());
        }
        else
        {
            Assert.Empty(deserialized.FormData);
        }
    }

    [Fact]
    public async Task CaptureState_WithoutCachedFormData_KeepsADataModelThatHasNoBlobVersion()
    {
        Guid instanceGuid = Guid.NewGuid();
        var formDataType = new DataType
        {
            Id = "model",
            AllowedContentTypes = ["application/json"],
            AppLogic = new ApplicationLogic { ClassRef = typeof(CallbackForm).FullName },
        };
        var versioned = new DataElement
        {
            Id = Guid.NewGuid().ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = formDataType.Id,
            ContentType = "application/json",
            BlobVersionId = "blob-version-form",
        };
        var versionless = new DataElement
        {
            Id = Guid.NewGuid().ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = formDataType.Id,
            ContentType = "application/json",
        };
        var instance = new Instance
        {
            Id = $"1337/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Data = [versioned, versionless],
        };
        var dataClientMock = new Mock<IDataClient>(MockBehavior.Strict);
        Mock<IDataClientWithStorageMetadata> metadataClientMock = dataClientMock.As<IDataClientWithStorageMetadata>();
        Mock<IInstanceMutationClient> mutationClientMock = dataClientMock.As<IInstanceMutationClient>();
        InstanceDataUnitOfWork unitOfWork = new(
            instance,
            new StorageVersionMetadata(InstanceVersion: 3, ProcessStateVersion: 2),
            metadataClientMock.Object,
            mutationClientMock.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new ApplicationMetadata("ttd/test-app") { DataTypes = [formDataType] },
            Mock.Of<ITranslationService>(),
            new ModelSerializationService(null!),
            Mock.Of<IAppResources>(),
            Options.Create(new FrontEndSettings()),
            taskId: null,
            language: null
        );
        unitOfWork.PreloadFormData(
            versionless,
            FormDataWrapperFactory.Create(
                new CallbackForm { Status = "versionless", Amount = 1 },
                formDataType,
                versionless
            )
        );
        WorkflowStateSigner stateSigner = CreateStateSigner();
        var service = new WorkflowCallbackStateService(
            null!,
            new ModelSerializationService(null!),
            null!,
            null!,
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings { CacheFormDataInWorkflowState = false }),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

        string state = await service.CaptureState(unitOfWork);
        WorkflowCallbackState? deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(
            stateSigner.Verify(state, SigningDomain.CallbackState)
        );

        Assert.NotNull(deserialized);
        FormDataEntry entry = Assert.Single(deserialized.FormData);
        Assert.Equal(versionless.Id, entry.Id);
        Assert.Equal("versionless", entry.Data.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreState_WithoutCachedFormData_ReadsTheDataModelAtTheBlobVersionTheStateLists(bool encrypt)
    {
        (InstanceDataUnitOfWork unitOfWork, DataElement formDataElement) = await RestoreStateWithoutCachedFormData(
            JsonSerializer.SerializeToUtf8Bytes(new CallbackForm { Status = "stored", Amount = 7 }),
            encrypt
        );

        var formData = Assert.IsType<CallbackForm>(await unitOfWork.GetFormData(formDataElement));
        Assert.Equal("stored", formData.Status);
        Assert.Equal(7, formData.Amount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreState_WithoutCachedFormData_ADataModelStoredInAnotherFormatIsNotChangedByReadingIt(
        bool encrypt
    )
    {
        (InstanceDataUnitOfWork unitOfWork, DataElement formDataElement) = await RestoreStateWithoutCachedFormData(
            JsonSerializer.SerializeToUtf8Bytes(
                new CallbackForm { Status = "stored", Amount = 7 },
                new JsonSerializerOptions { WriteIndented = true }
            ),
            encrypt
        );

        var formData = Assert.IsType<CallbackForm>(await unitOfWork.GetFormData(formDataElement));

        Assert.Empty(unitOfWork.GetDataElementChanges(false).AllChanges);

        formData.Amount = 8;

        Assert.Single(unitOfWork.GetDataElementChanges(false).FormDataChanges);
    }

    [Fact]
    public async Task RestoreState_WithoutCachedFormData_ADataModelHasTheSameBytesWhicheverIsReadFirst()
    {
        byte[] storedBytes = JsonSerializer.SerializeToUtf8Bytes(
            new CallbackForm { Status = "stored", Amount = 7 },
            new JsonSerializerOptions { WriteIndented = true }
        );
        (InstanceDataUnitOfWork bytesFirst, DataElement bytesFirstElement) = await RestoreStateWithoutCachedFormData(
            storedBytes
        );
        (InstanceDataUnitOfWork modelFirst, DataElement modelFirstElement) = await RestoreStateWithoutCachedFormData(
            storedBytes
        );

        byte[] readBeforeTheModel = (await bytesFirst.GetBinaryData(bytesFirstElement)).ToArray();
        await bytesFirst.GetFormData(bytesFirstElement);
        await modelFirst.GetFormData(modelFirstElement);
        byte[] readAfterTheModel = (await modelFirst.GetBinaryData(modelFirstElement)).ToArray();

        Assert.Equal(readAfterTheModel, readBeforeTheModel);
        Assert.Equal(readBeforeTheModel, (await bytesFirst.GetBinaryData(bytesFirstElement)).ToArray());
        Assert.Empty(bytesFirst.GetDataElementChanges(false).AllChanges);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreState_WithoutCachedFormData_ReadingAnXmlDataModelThatDoesNotRoundTripIsNotAnEdit(
        bool readBytesFirst
    )
    {
        // XmlSerializer adds the stored item to the list the model starts with, so each read adds one more.
        byte[] storedBytes = Encoding.UTF8.GetBytes(
            "<CallbackXmlForm><Items><string>preset</string></Items></CallbackXmlForm>"
        );
        (InstanceDataUnitOfWork unitOfWork, DataElement formDataElement) = await RestoreStateWithoutCachedFormData(
            storedBytes,
            modelType: typeof(CallbackXmlForm),
            contentType: "application/xml"
        );

        if (readBytesFirst)
        {
            await unitOfWork.GetBinaryData(formDataElement);
        }
        await unitOfWork.GetFormData(formDataElement);

        Assert.Empty(unitOfWork.GetDataElementChanges(false).AllChanges);
    }

    private static async Task<(
        InstanceDataUnitOfWork UnitOfWork,
        DataElement FormDataElement
    )> RestoreStateWithoutCachedFormData(
        byte[] storedBytes,
        bool encrypt = false,
        Type? modelType = null,
        string contentType = "application/json"
    )
    {
        modelType ??= typeof(CallbackForm);
        const int instanceOwnerPartyId = 1337;
        Guid instanceGuid = Guid.NewGuid();
        Guid formDataGuid = Guid.NewGuid();
        var formDataType = new DataType
        {
            Id = "model",
            AllowedContentTypes = [contentType],
            AppLogic = new ApplicationLogic { ClassRef = modelType.FullName },
        };
        var formDataElement = new DataElement
        {
            Id = formDataGuid.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = formDataType.Id,
            ContentType = contentType,
            BlobVersionId = "blob-version-form",
        };
        var instance = new Instance
        {
            Id = $"{instanceOwnerPartyId}/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerPartyId.ToString() },
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1", AltinnTaskType = "data" },
            },
            Data = [formDataElement],
        };
        WorkflowStateSigner stateSigner = CreateStateSigner();
        var appMetadataMock = new Mock<IAppMetadata>(MockBehavior.Strict);
        appMetadataMock
            .Setup(x => x.ApplicationMetadata)
            .Returns(new ApplicationMetadata("ttd/test-app") { DataTypes = [formDataType] });
        var appModelMock = new Mock<IAppModel>(MockBehavior.Strict);
        appModelMock.Setup(x => x.GetModelType(modelType.FullName!)).Returns(modelType);
        var dataClientMock = new Mock<IDataClient>(MockBehavior.Strict);
        Mock<IDataClientWithStorageMetadata> metadataClientMock = dataClientMock.As<IDataClientWithStorageMetadata>();
        metadataClientMock
            .Setup(x =>
                x.GetBlobVersionBytes(
                    instanceOwnerPartyId,
                    instanceGuid,
                    formDataGuid,
                    "blob-version-form",
                    StorageAuthenticationMethod.ServiceOwner(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(storedBytes);
        var service = new WorkflowCallbackStateService(
            CreateUnitOfWorkInitializer(appMetadataMock.Object, dataClientMock, appModelMock.Object),
            new ModelSerializationService(appModelMock.Object),
            appMetadataMock.Object,
            appModelMock.Object,
            stateSigner,
            TestWorkflowDataEncryptor.Create(encrypt),
            Options.Create(new AppSettings { CacheFormDataInWorkflowState = false }),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );
        string state = service.SealState(
            new WorkflowCallbackState
            {
                Instance = instance,
                InstanceVersion = 5,
                ProcessStateVersion = 4,
                FormData = [],
            }
        );
        Assert.Equal(
            encrypt,
            WorkflowDataEncryptor.IsEncrypted(stateSigner.Verify(state, SigningDomain.CallbackState))
        );

        (InstanceDataUnitOfWork unitOfWork, _) = await service.RestoreState(
            new InstanceIdentifier(instanceOwnerPartyId, instanceGuid),
            state,
            "nb"
        );

        return (unitOfWork, formDataElement);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task RestoreState_WhenStorageRefusesTheBlobVersion_ReadsTheElementAsItIsNow(
        HttpStatusCode versionReadStatus
    )
    {
        byte[] currentBytes = [4, 5, 6];
        RestoredAttachment restored = await RestoreStateWithAttachment(
            currentReadStatus: null,
            capturedBytes: null,
            currentBytes,
            versionReadStatus
        );

        ReadOnlyMemory<byte> bytes = await restored.UnitOfWork.GetBinaryData(restored.Attachment);

        Assert.True(bytes.Span.SequenceEqual(currentBytes));
    }

    [Fact]
    public async Task RestoreState_WhenStorageRefusesTheBlobVersionOfAReplacedElement_FailsWithTheConflict()
    {
        RestoredAttachment restored = await RestoreStateWithAttachment(
            HttpStatusCode.PreconditionFailed,
            capturedBytes: null,
            versionReadStatus: HttpStatusCode.Forbidden
        );

        DataElementContentConflictException exception = await Assert.ThrowsAsync<DataElementContentConflictException>(
            () =>
                restored.UnitOfWork.GetBinaryData(restored.Attachment)
        );

        Assert.Equal(Guid.Parse(restored.Attachment.Id), exception.DataElementId);
    }

    private sealed record RestoredAttachment(
        InstanceDataUnitOfWork UnitOfWork,
        DataElement Attachment,
        Mock<IDataClientWithStorageMetadata> DataClient,
        int InstanceOwnerPartyId,
        Guid InstanceGuid
    );

    private static async Task<RestoredAttachment> RestoreStateWithAttachment(
        HttpStatusCode? currentReadStatus,
        byte[]? capturedBytes,
        byte[]? currentBytes = null,
        HttpStatusCode? versionReadStatus = null
    )
    {
        const int instanceOwnerPartyId = 1337;
        Guid instanceGuid = Guid.NewGuid();
        Guid attachmentGuid = Guid.NewGuid();
        var attachmentDataType = new DataType { Id = "attachment", AllowedContentTypes = ["application/octet-stream"] };
        var attachment = new DataElement
        {
            Id = attachmentGuid.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = attachmentDataType.Id,
            ContentType = "application/octet-stream",
            BlobVersionId = "blob-version-captured",
        };
        var instance = new Instance
        {
            Id = $"{instanceOwnerPartyId}/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerPartyId.ToString() },
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1", AltinnTaskType = "data" },
            },
            Data = [attachment],
        };
        WorkflowStateSigner stateSigner = CreateStateSigner();
        string state = stateSigner.Sign(
            JsonSerializer.Serialize(
                new WorkflowCallbackState
                {
                    Instance = instance,
                    InstanceVersion = 31,
                    ProcessStateVersion = 22,
                    FormData = [],
                }
            ),
            SigningDomain.CallbackState
        );
        var appMetadataMock = new Mock<IAppMetadata>(MockBehavior.Strict);
        appMetadataMock
            .Setup(x => x.ApplicationMetadata)
            .Returns(new ApplicationMetadata("ttd/test-app") { DataTypes = [attachmentDataType] });
        var dataClientMock = new Mock<IDataClient>(MockBehavior.Strict);
        Mock<IDataClientWithStorageMetadata> metadataClientMock = dataClientMock.As<IDataClientWithStorageMetadata>();
        var currentRead = metadataClientMock.Setup(x =>
            x.GetDataBytesWithExpectedBlobVersionId(
                instanceOwnerPartyId,
                instanceGuid,
                attachmentGuid,
                It.IsAny<StorageAuthenticationMethod?>(),
                attachment.BlobVersionId,
                It.IsAny<CancellationToken>()
            )
        );
        if (currentReadStatus is { } status)
        {
            currentRead.ThrowsAsync(await PlatformHttpException.Create(new HttpResponseMessage(status)));
        }
        else
        {
            currentRead.ReturnsAsync(currentBytes ?? []);
        }
        var versionRead = metadataClientMock.Setup(x =>
            x.GetBlobVersionBytes(
                instanceOwnerPartyId,
                instanceGuid,
                attachmentGuid,
                attachment.BlobVersionId,
                It.IsAny<StorageAuthenticationMethod?>(),
                It.IsAny<CancellationToken>()
            )
        );
        if (versionReadStatus is { } versionStatus)
        {
            versionRead.ThrowsAsync(await PlatformHttpException.Create(new HttpResponseMessage(versionStatus)));
        }
        else
        {
            versionRead.ReturnsAsync(capturedBytes);
        }
        var service = new WorkflowCallbackStateService(
            CreateUnitOfWorkInitializer(appMetadataMock.Object, dataClientMock),
            new ModelSerializationService(Mock.Of<IAppModel>()),
            appMetadataMock.Object,
            Mock.Of<IAppModel>(),
            stateSigner,
            TestWorkflowDataEncryptor.Create(),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

        (InstanceDataUnitOfWork unitOfWork, _) = await service.RestoreState(
            new InstanceIdentifier(instanceOwnerPartyId, instanceGuid),
            state,
            language: "nb"
        );

        return new RestoredAttachment(unitOfWork, attachment, metadataClientMock, instanceOwnerPartyId, instanceGuid);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ReadState_ReadsStateSealedWithOrWithoutEncryption(bool writerEncrypts, bool readerEncrypts)
    {
        Guid instanceGuid = Guid.NewGuid();
        var instance = new Instance
        {
            Id = $"1337/{instanceGuid}",
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337", PersonNumber = "01017012345" },
            Data = [],
        };
        WorkflowStateSigner stateSigner = CreateStateSigner();
        WorkflowCallbackStateService writer = CreateStateService(stateSigner, writerEncrypts);
        WorkflowCallbackStateService reader = CreateStateService(stateSigner, readerEncrypts);

        string state = writer.SealState(
            new WorkflowCallbackState
            {
                Instance = instance,
                InstanceVersion = 3,
                ProcessStateVersion = 2,
                FormData = [],
            }
        );
        WorkflowCallbackState read = reader.ReadState(new InstanceIdentifier(1337, instanceGuid), state);

        string signedPayload = stateSigner.Verify(state, SigningDomain.CallbackState);
        Assert.Equal(writerEncrypts, WorkflowDataEncryptor.IsEncrypted(signedPayload));
        if (writerEncrypts)
        {
            Assert.DoesNotContain("01017012345", state, StringComparison.Ordinal);
            Assert.DoesNotContain(instanceGuid.ToString(), state, StringComparison.Ordinal);
        }
        Assert.Equal(instance.Id, read.Instance.Id);
        Assert.Equal("01017012345", read.Instance.InstanceOwner.PersonNumber);
        Assert.Equal(3, read.InstanceVersion);
        Assert.Equal(2, read.ProcessStateVersion);
    }

    [Fact]
    public void ReadState_WhenTheEncryptedStateCannotBeDecrypted_Rejects()
    {
        WorkflowStateSigner stateSigner = CreateStateSigner();
        WorkflowCallbackStateService service = CreateStateService(stateSigner, encrypt: true);
        string state = stateSigner.Sign(
            WorkflowDataEncryptor.Marker + "dGVzdC1zZWNyZXQ.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            SigningDomain.CallbackState
        );

        Assert.Throws<WorkflowCallbackStateException>(() =>
            service.ReadState(new InstanceIdentifier(1337, Guid.NewGuid()), state)
        );
    }

    private static WorkflowCallbackStateService CreateStateService(WorkflowStateSigner stateSigner, bool encrypt) =>
        new(
            null!,
            new ModelSerializationService(null!),
            null!,
            null!,
            stateSigner,
            TestWorkflowDataEncryptor.Create(
                encrypt,
                secretId: "test-secret",
                code: "test-secret-code-long-enough-for-hmac"
            ),
            Options.Create(new AppSettings()),
            Mock.Of<IHostEnvironment>(x => x.EnvironmentName == Environments.Development)
        );

    [Fact]
    public void WorkflowCallbackState_SerializeDeserialize_PreservesInstance()
    {
        // Arrange
        var instanceState = new WorkflowCallbackState
        {
            Instance = new Instance
            {
                Org = "ttd",
                AppId = "ttd/test-app",
                InstanceOwner = new InstanceOwner { PartyId = "501337" },
                Process = new ProcessState
                {
                    CurrentTask = new ProcessElementInfo { ElementId = "Task_1", AltinnTaskType = "data" },
                },
            },
            InstanceVersion = 1,
            ProcessStateVersion = 1,
            FormData = new List<FormDataEntry>(),
        };

        // Act
        string json = JsonSerializer.Serialize(instanceState);
        var deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.Equal("ttd", deserialized.Instance.Org);
        Assert.Equal("ttd/test-app", deserialized.Instance.AppId);
        Assert.NotNull(deserialized.Instance.InstanceOwner);
        Assert.Equal("501337", deserialized.Instance.InstanceOwner.PartyId);
        Assert.NotNull(deserialized.Instance.Process);
        Assert.NotNull(deserialized.Instance.Process.CurrentTask);
        Assert.Equal("Task_1", deserialized.Instance.Process.CurrentTask.ElementId);
        Assert.Equal("data", deserialized.Instance.Process.CurrentTask.AltinnTaskType);
    }

    [Fact]
    public void WorkflowCallbackState_SerializeDeserialize_PreservesFormData()
    {
        // Arrange
        var formDataObject = new
        {
            Name = "John Doe",
            Age = 42,
            Active = true,
        };
        var dataElement = JsonSerializer.SerializeToElement(formDataObject);

        var instanceState = new WorkflowCallbackState
        {
            Instance = new Instance { Org = "ttd", AppId = "ttd/test-app" },
            InstanceVersion = 1,
            ProcessStateVersion = 1,
            FormData = new List<FormDataEntry>
            {
                new FormDataEntry
                {
                    Id = "data-guid-1",
                    DataType = "model",
                    Data = dataElement,
                },
            },
        };

        // Act
        string json = JsonSerializer.Serialize(instanceState);
        var deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.Single(deserialized.FormData);

        var entry = deserialized.FormData[0];
        Assert.Equal("data-guid-1", entry.Id);
        Assert.Equal("model", entry.DataType);
        Assert.Equal("John Doe", entry.Data.GetProperty("Name").GetString());
        Assert.Equal(42, entry.Data.GetProperty("Age").GetInt32());
        Assert.True(entry.Data.GetProperty("Active").GetBoolean());
    }

    [Fact]
    public void WorkflowCallbackState_SerializeDeserialize_PreservesExplicitStorageVersionsAndInstanceBlobVersionId()
    {
        var instanceState = new WorkflowCallbackState
        {
            Instance = new Instance
            {
                Org = "ttd",
                AppId = "ttd/test-app",
                Data = [new DataElement { Id = "data-guid-1", BlobVersionId = "blob-version-1" }],
            },
            InstanceVersion = 13,
            ProcessStateVersion = 8,
            FormData = new List<FormDataEntry>(),
        };

        string json = JsonSerializer.Serialize(instanceState);
        var deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(json);

        Assert.NotNull(deserialized);
        Assert.Equal(13, deserialized.InstanceVersion);
        Assert.Equal(8, deserialized.ProcessStateVersion);
        Assert.Equal("blob-version-1", Assert.Single(deserialized.Instance.Data).BlobVersionId);
    }

    [Fact]
    public void WorkflowCallbackState_SerializeDeserialize_MultipleDataElements()
    {
        // Arrange
        var data1 = JsonSerializer.SerializeToElement(new { Field1 = "value1" });
        var data2 = JsonSerializer.SerializeToElement(new { Field2 = 100, Nested = new { Inner = "deep" } });
        var data3 = JsonSerializer.SerializeToElement(new int[] { 1, 2, 3 });

        var instanceState = new WorkflowCallbackState
        {
            Instance = new Instance { Org = "ttd", AppId = "ttd/test-app" },
            InstanceVersion = 1,
            ProcessStateVersion = 1,
            FormData = new List<FormDataEntry>
            {
                new FormDataEntry
                {
                    Id = "guid-1",
                    DataType = "mainModel",
                    Data = data1,
                },
                new FormDataEntry
                {
                    Id = "guid-2",
                    DataType = "subform",
                    Data = data2,
                },
                new FormDataEntry
                {
                    Id = "guid-3",
                    DataType = "arrayModel",
                    Data = data3,
                },
            },
        };

        // Act
        string json = JsonSerializer.Serialize(instanceState);
        var deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.Equal(3, deserialized.FormData.Count);

        Assert.Equal("guid-1", deserialized.FormData[0].Id);
        Assert.Equal("mainModel", deserialized.FormData[0].DataType);
        Assert.Equal("value1", deserialized.FormData[0].Data.GetProperty("Field1").GetString());

        Assert.Equal("guid-2", deserialized.FormData[1].Id);
        Assert.Equal("subform", deserialized.FormData[1].DataType);
        Assert.Equal(100, deserialized.FormData[1].Data.GetProperty("Field2").GetInt32());
        Assert.Equal("deep", deserialized.FormData[1].Data.GetProperty("Nested").GetProperty("Inner").GetString());

        Assert.Equal("guid-3", deserialized.FormData[2].Id);
        Assert.Equal("arrayModel", deserialized.FormData[2].DataType);
        Assert.Equal(JsonValueKind.Array, deserialized.FormData[2].Data.ValueKind);
        Assert.Equal(3, deserialized.FormData[2].Data.GetArrayLength());
        Assert.Equal(1, deserialized.FormData[2].Data[0].GetInt32());
        Assert.Equal(2, deserialized.FormData[2].Data[1].GetInt32());
        Assert.Equal(3, deserialized.FormData[2].Data[2].GetInt32());
    }

    [Fact]
    public void WorkflowCallbackState_SerializeDeserialize_EmptyFormData()
    {
        // Arrange
        var instanceState = new WorkflowCallbackState
        {
            Instance = new Instance
            {
                Org = "ttd",
                AppId = "ttd/test-app",
                Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_2" } },
            },
            InstanceVersion = 1,
            ProcessStateVersion = 1,
            FormData = new List<FormDataEntry>(),
        };

        // Act
        string json = JsonSerializer.Serialize(instanceState);
        var deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.NotNull(deserialized.FormData);
        Assert.Empty(deserialized.FormData);
        Assert.Equal("ttd", deserialized.Instance.Org);
        Assert.Equal("ttd/test-app", deserialized.Instance.AppId);
        Assert.NotNull(deserialized.Instance.Process);
        Assert.Equal("Task_2", deserialized.Instance.Process.CurrentTask?.ElementId);
    }

    [Fact]
    public void WorkflowCallbackState_SerializeDeserialize_PreservesDataElementsOnInstance()
    {
        // Arrange
        var instanceState = new WorkflowCallbackState
        {
            Instance = new Instance
            {
                Org = "ttd",
                AppId = "ttd/test-app",
                Data = new List<DataElement>
                {
                    new DataElement
                    {
                        Id = "de-guid-1",
                        DataType = "model",
                        ContentType = "application/json",
                    },
                    new DataElement
                    {
                        Id = "de-guid-2",
                        DataType = "attachment",
                        ContentType = "application/pdf",
                    },
                },
            },
            InstanceVersion = 1,
            ProcessStateVersion = 1,
            FormData = new List<FormDataEntry>(),
        };

        // Act
        string json = JsonSerializer.Serialize(instanceState);
        var deserialized = JsonSerializer.Deserialize<WorkflowCallbackState>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.NotNull(deserialized.Instance.Data);
        Assert.Equal(2, deserialized.Instance.Data.Count);

        Assert.Equal("de-guid-1", deserialized.Instance.Data[0].Id);
        Assert.Equal("model", deserialized.Instance.Data[0].DataType);
        Assert.Equal("application/json", deserialized.Instance.Data[0].ContentType);

        Assert.Equal("de-guid-2", deserialized.Instance.Data[1].Id);
        Assert.Equal("attachment", deserialized.Instance.Data[1].DataType);
        Assert.Equal("application/pdf", deserialized.Instance.Data[1].ContentType);
    }

    private static WorkflowStateSigner CreateStateSigner()
    {
        var code = new AppCode
        {
            Id = "test-secret",
            Code = "test-secret-code-long-enough-for-hmac",
            IssuedAt = DateTimeOffset.UtcNow.AddDays(-1),
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(186),
        };
        var secretProviderMock = new Mock<IWorkflowCallbackSecretProvider>();
        secretProviderMock.Setup(x => x.GetSigningSecret()).Returns(code);
        secretProviderMock.Setup(x => x.GetValidationSecrets()).Returns([code]);
        return new WorkflowStateSigner(secretProviderMock.Object);
    }

    public sealed class CallbackXmlForm
    {
        public List<string> Items { get; set; } = ["preset"];
    }

    private sealed class CallbackForm
    {
        public string? Status { get; set; }

        public int Amount { get; set; }
    }

    private static InstanceDataUnitOfWork CreateUnitOfWork(Instance instance, StorageVersionMetadata? versions = null)
    {
        var dataClient = new Mock<IDataClient>();
        Mock<IDataClientWithStorageMetadata> metadataClient = dataClient.As<IDataClientWithStorageMetadata>();
        Mock<IInstanceMutationClient> mutationClient = dataClient.As<IInstanceMutationClient>();
        return new InstanceDataUnitOfWork(
            instance,
            versions ?? StorageVersionMetadata.Empty,
            metadataClient.Object,
            mutationClient.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new ApplicationMetadata("ttd/test-app") { DataTypes = [] },
            Mock.Of<ITranslationService>(),
            new ModelSerializationService(null!),
            Mock.Of<IAppResources>(),
            Options.Create(new FrontEndSettings()),
            taskId: null,
            language: null
        );
    }

    private static InstanceDataUnitOfWorkInitializer CreateUnitOfWorkInitializer(
        IAppMetadata appMetadata,
        Mock<IDataClient>? dataClient = null,
        IAppModel? appModel = null
    )
    {
        dataClient ??= new Mock<IDataClient>();
        Mock<IDataClientWithStorageMetadata> metadataClient = dataClient.As<IDataClientWithStorageMetadata>();
        Mock<IInstanceMutationClient> mutationClient = dataClient.As<IInstanceMutationClient>();
        return new InstanceDataUnitOfWorkInitializer(
            metadataClient.Object,
            mutationClient.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            appMetadata,
            Mock.Of<ITranslationService>(),
            new ModelSerializationService(appModel ?? Mock.Of<IAppModel>()),
            Mock.Of<IAppResources>(),
            Options.Create(new FrontEndSettings())
        );
    }
}
