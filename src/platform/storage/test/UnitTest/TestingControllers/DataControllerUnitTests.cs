#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Clients;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Controllers;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using Altinn.Platform.Storage.UnitTest.Mocks;
using Altinn.Platform.Storage.UnitTest.Utils;
using AltinnCore.Authentication.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Moq;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.TestingControllers;

public class DataControllerUnitTests
{
    public enum DataWriteEndpoint
    {
        Overwrite,
        CreateAndUpload,
        Delete,
        UpdateMetadata,
    }

    public enum LateFailureDependency
    {
        FileScan,
        EventDispatch,
    }

    private static List<string> _forbiddenUpdateProps =
    [
        "/created",
        "/createdBy",
        "/id",
        "/instanceGuid",
        "/blobStoragePath",
        "/dataType",
    ];
    private static readonly List<string> _expectedPropertiesForOverwrite =
    [
        "/contentType",
        "/filename",
        "/lastChangedBy",
        "/lastChanged",
        "/refs",
        "/size",
        "/fileScanResult",
        "/references",
        "/blobStoragePath",
        "/currentBlobVersion",
    ];
    private static readonly List<string> _expectedPropertiesForUpdate =
    [
        "/locked",
        "/refs",
        "/references",
        "/tags",
        "/userDefinedMetadata",
        "/metadata",
        "/deleteStatus",
        "/lastChanged",
        "/lastChangedBy",
    ];
    private static readonly JsonSerializerOptions _options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly int _instanceOwnerPartyId = 1337;
    private readonly string _org = "ttd";
    private readonly string _appId = "ttd/apps-test";
    private readonly string _dataType = "attachment";

    [Fact]
    public async Task Delete_ImmediateDelete_AppliesMetadataDeleteAndDeletedEventBeforeBlobCleanup()
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        InstanceMutationCommit capturedMutation = null;
        int order = 0;
        int buildEventOrder = 0;
        int applyOrder = 0;
        int cleanupOrder = 0;

        fixture.OnBuildDeletedEvent = () => buildEventOrder = ++order;
        fixture
            .MutationRepository.Setup(repository =>
                repository.Apply(
                    fixture.InstanceGuid,
                    fixture.InstanceInternalId,
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, long, InstanceMutationCommit, CancellationToken>(
                (_, _, mutation, _) =>
                {
                    applyOrder = ++order;
                    capturedMutation = mutation;
                }
            )
            .ReturnsAsync(
                new InstanceMutationApplyResult(
                    false,
                    [],
                    new InstanceInternal { Versions = new StorageVersions(8, 6) }
                )
            );
        fixture
            .DataService.Setup(service =>
                service.CleanupDeletedDataElementBlobs(
                    fixture.InstanceInternal,
                    fixture.DataElementInternal,
                    7,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(() => cleanupOrder = ++order)
            .Returns(Task.CompletedTask);

        ActionResult<DataElement> result = await fixture.Sut.Delete(
            fixture.InstanceOwnerPartyId,
            fixture.InstanceGuid,
            fixture.DataElementId,
            false,
            CancellationToken.None,
            ifInstanceVersionMatch: "4",
            ifProcessStateVersionMatch: "2"
        );

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result.Result);
        DataElement response = Assert.IsType<DataElement>(ok.Value);
        Assert.NotSame(fixture.DataElement, response);
        Assert.Equal(fixture.DataElement.Id, response.Id);
        Assert.True(buildEventOrder < applyOrder);
        Assert.True(applyOrder < cleanupOrder);
        Assert.Contains(capturedMutation.DeleteDataElements, delete =>
            delete.DataElement == fixture.DataElementInternal && delete.IgnoreLock
        );
        InstanceEvent deletedEvent = Assert.Single(capturedMutation.InstanceEvents);
        Assert.Equal(InstanceEventType.Deleted.ToString(), deletedEvent.EventType);
        Assert.Equal(fixture.DataElementId.ToString(), deletedEvent.DataId);
        Assert.Equal(4, capturedMutation.ExpectedInstanceVersion);
        Assert.Equal(2, capturedMutation.ExpectedProcessStateVersion);
        Assert.Equal(
            "8",
            fixture.HttpContext.Response.Headers[StorageHeaders.InstanceVersion].Single()
        );
        Assert.Equal(
            "6",
            fixture.HttpContext.Response.Headers[StorageHeaders.ProcessStateVersion].Single()
        );
        fixture.InstanceEventService.Verify(
            service =>
                service.DispatchEvent(
                    It.IsAny<InstanceEventType>(),
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataElementInternal>()
                ),
            Times.Never
        );
        fixture.InstanceRepository.Verify(
            repository =>
                repository.GetOne(fixture.InstanceGuid, false, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Delete_ImmediateDelete_WhenDeletedEventBuildFails_DoesNotApplyOrCleanup()
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        fixture
            .InstanceEventService.Setup(service =>
                service.BuildInstanceEvent(
                    InstanceEventType.Deleted,
                    fixture.InstanceInternal,
                    It.Is<DataElementInternal>(dataElement =>
                        dataElement.Id == fixture.DataElementId
                    )
                )
            )
            .Throws(new InvalidOperationException("missing user"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Sut.Delete(
                fixture.InstanceOwnerPartyId,
                fixture.InstanceGuid,
                fixture.DataElementId,
                false,
                CancellationToken.None,
                ifInstanceVersionMatch: "4",
                ifProcessStateVersionMatch: "2"
            )
        );

        fixture.MutationRepository.Verify(
            repository =>
                repository.Apply(
                    It.IsAny<Guid>(),
                    It.IsAny<long>(),
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        fixture.DataService.Verify(
            service =>
                service.CleanupDeletedDataElementBlobs(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataElementInternal>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Delete_ImmediateDelete_WhenAggregateApplyFails_DoesNotRunBlobCleanup()
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        fixture
            .MutationRepository.Setup(repository =>
                repository.Apply(
                    fixture.InstanceGuid,
                    fixture.InstanceInternalId,
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InvalidOperationException("event insert failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Sut.Delete(
                fixture.InstanceOwnerPartyId,
                fixture.InstanceGuid,
                fixture.DataElementId,
                false,
                CancellationToken.None,
                ifInstanceVersionMatch: "4",
                ifProcessStateVersionMatch: "2"
            )
        );

        fixture.DataService.Verify(
            service =>
                service.CleanupDeletedDataElementBlobs(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataElementInternal>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Delete_ImmediateDelete_WhenVersionMismatch_ReturnsPreconditionFailedAndDoesNotCleanup()
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        fixture
            .MutationRepository.Setup(repository =>
                repository.Apply(
                    fixture.InstanceGuid,
                    fixture.InstanceInternalId,
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InstanceVersionMismatchException(9, 4));

        ActionResult<DataElement> result = await fixture.Sut.Delete(
            fixture.InstanceOwnerPartyId,
            fixture.InstanceGuid,
            fixture.DataElementId,
            false,
            CancellationToken.None,
            ifInstanceVersionMatch: "4",
            ifProcessStateVersionMatch: "2"
        );

        ObjectResult objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, objectResult.StatusCode);
        Assert.Equal(
            "9",
            fixture.HttpContext.Response.Headers[StorageHeaders.InstanceVersion].Single()
        );
        Assert.Equal(
            "4",
            fixture.HttpContext.Response.Headers[StorageHeaders.ProcessStateVersion].Single()
        );
        fixture.DataService.Verify(
            service =>
                service.CleanupDeletedDataElementBlobs(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataElementInternal>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Delete_ImmediateDelete_WhenRepositoryReportsConflict_ReturnsConflictAndDoesNotCleanup()
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        string errorMessage = $"Data element {fixture.DataElementId} could not be deleted.";
        fixture
            .MutationRepository.Setup(repository =>
                repository.Apply(
                    fixture.InstanceGuid,
                    fixture.InstanceInternalId,
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new RepositoryException(errorMessage, HttpStatusCode.Conflict));

        ActionResult<DataElement> result = await fixture.Sut.Delete(
            fixture.InstanceOwnerPartyId,
            fixture.InstanceGuid,
            fixture.DataElementId,
            false,
            CancellationToken.None,
            ifInstanceVersionMatch: "4",
            ifProcessStateVersionMatch: "2"
        );

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal(errorMessage, problem.Detail);
        Assert.Null(problem.Type);
        fixture.DataService.Verify(
            service =>
                service.CleanupDeletedDataElementBlobs(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataElementInternal>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_ProcessStatusAdmissionMismatch_ReturnsConflictBeforeApply(bool delay)
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        fixture.InstanceInternal.Process = new ProcessState { Status = ProcessStatus.Processing };

        ActionResult<DataElement> result = await fixture.Sut.Delete(
            fixture.InstanceOwnerPartyId,
            fixture.InstanceGuid,
            fixture.DataElementId,
            delay,
            CancellationToken.None,
            ifInstanceVersionMatch: "4",
            ifProcessStateVersionMatch: "2"
        );

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("process_status_conflict", problem.Type);
        Assert.Contains("processing", problem.Detail, StringComparison.Ordinal);
        InstanceMutationAsserts.VerifyApplyNever(fixture.MutationRepository);
        fixture.DataService.Verify(
            service =>
                service.CleanupDeletedDataElementBlobs(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataElementInternal>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Delete_DelayedDelete_UsesCallerTimestampAndReturnsApplySnapshotElement()
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        InstanceMutationCommit capturedMutation = null;
        DataElementInternal snapshotDataElement = fixture.DataElement.FromApiModel();
        snapshotDataElement.Tags = ["apply-snapshot"];
        fixture
            .MutationRepository.Setup(repository =>
                repository.Apply(
                    fixture.InstanceGuid,
                    fixture.InstanceInternalId,
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, long, InstanceMutationCommit, CancellationToken>(
                (_, _, mutation, _) => capturedMutation = mutation
            )
            .ReturnsAsync(
                new InstanceMutationApplyResult(
                    false,
                    [],
                    new InstanceInternal
                    {
                        Data = [snapshotDataElement],
                        Versions = new StorageVersions(9, 7),
                    }
                )
            );

        ActionResult<DataElement> result = await fixture.Sut.Delete(
            fixture.InstanceOwnerPartyId,
            fixture.InstanceGuid,
            fixture.DataElementId,
            true,
            CancellationToken.None,
            ifInstanceVersionMatch: "4",
            ifProcessStateVersionMatch: "2"
        );

        OkObjectResult ok = Assert.IsType<OkObjectResult>(result.Result);
        DataElement response = Assert.IsType<DataElement>(ok.Value);
        Assert.Equal(["apply-snapshot"], response.Tags);
        Assert.NotNull(capturedMutation);
        Assert.NotNull(fixture.DataElementInternal.LastChanged);
        Assert.Equal(fixture.DataElementInternal.LastChanged, capturedMutation.LastChanged);
        Assert.Equal(fixture.DataElementInternal.LastChangedBy, capturedMutation.LastChangedBy);
        InstanceMutationDataElementUpdate update = Assert.Single(
            capturedMutation.UpdateDataElements
        );
        Assert.True(update.IgnoreLock);
        Assert.Equal("9", fixture.HttpContext.Response.Headers[StorageHeaders.InstanceVersion]);
        Assert.Equal("7", fixture.HttpContext.Response.Headers[StorageHeaders.ProcessStateVersion]);
    }

    [Fact]
    public async Task Delete_DelayedDelete_WhenApplySnapshotOmitsUpdatedElement_ThrowsInvariantFailure()
    {
        ImmediateDeleteFixture fixture = CreateImmediateDeleteFixture();
        fixture
            .MutationRepository.Setup(repository =>
                repository.Apply(
                    fixture.InstanceGuid,
                    fixture.InstanceInternalId,
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new InstanceMutationApplyResult(
                    false,
                    [],
                    new InstanceInternal { Data = [], Versions = new StorageVersions(9, 7) }
                )
            );

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () =>
                fixture.Sut.Delete(
                    fixture.InstanceOwnerPartyId,
                    fixture.InstanceGuid,
                    fixture.DataElementId,
                    true,
                    CancellationToken.None,
                    ifInstanceVersionMatch: "4",
                    ifProcessStateVersionMatch: "2"
                )
        );

        Assert.Equal(
            "Delayed-delete apply result did not include the updated data element.",
            exception.Message
        );
    }

    [Fact]
    public async Task Get_VerifyDataRepositoryUpdateInput()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/isRead"];
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(expectedPropertiesForPatch);

        // Act
        var result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result is FileStreamResult);
        dataRepositoryMock.Verify(
            d =>
                d.UpdateReadStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    true,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Get_WithBlobVersionId_PassesVersionedPathToReadBlob()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/isRead"];
        const string expectedBlobVersionId = "existing-version-id";
        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();
        string expectedBlobStoragePath = DataElementHelper.GetVersionedBlobPath(
            "ttd/apps-test",
            instanceGuid,
            expectedBlobVersionId
        );
        (DataController testController, _, Mock<IBlobRepository> blobRepositoryMock) =
            GetTestController(expectedPropertiesForPatch, blobVersionId: expectedBlobVersionId);

        // Act
        var result = await testController.Get(
            12345,
            instanceGuid,
            dataGuid,
            CancellationToken.None
        );

        // Assert
        Assert.True(result is FileStreamResult);
        blobRepositoryMock.Verify(
            b =>
                b.ReadBlob(
                    It.IsAny<string>(),
                    expectedBlobStoragePath,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Get_WithBlobVersionId_EmitsETag()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/isRead"];
        const string currentBlobVersionId = "existing-version-id";
        (DataController testController, _, _) = GetTestController(
            expectedPropertiesForPatch,
            blobVersionId: currentBlobVersionId
        );

        // Act
        var result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result is FileStreamResult);
        Assert.Equal(
            $"\"{currentBlobVersionId}\"",
            testController.Response.Headers[HeaderNames.ETag]
        );
    }

    [Fact]
    public async Task GetBlobVersion_ForServiceOwner_ReadsThatVersionFromItsStorageContext()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();
        DataElementBlobVersion blobVersion = CreateBlobVersion(
            instanceGuid,
            dataGuid,
            _dataType
        ) with
        {
            AppId = "previous-org/previous-app",
            BlobStorageOrg = "blob-org",
            StorageAccountNumber = 3,
        };
        string blobVersionId = BlobVersionId.Encode(blobVersion.Id);
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid, blobVersion);

        using MemoryStream content = new(Encoding.UTF8.GetBytes("version content"));
        string blobPath = DataElementHelper.GetVersionedBlobPath(
            blobVersion.AppId,
            instanceGuid,
            blobVersionId
        );
        fixture
            .BlobRepository.Setup(b =>
                b.ReadBlob("blob-org", blobPath, 3, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(content);

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            dataGuid,
            blobVersionId,
            CancellationToken.None
        );

        // Assert
        FileStreamResult file = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("application/octet-stream", file.ContentType);
        Assert.Same(content, file.FileStream);
        fixture.BlobRepository.Verify(
            b => b.ReadBlob("blob-org", blobPath, 3, It.IsAny<CancellationToken>()),
            Times.Once
        );
        fixture.DataRepository.Verify(
            d => d.Read(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetBlobVersion_WhenDataTypeRequiresReadAction_ServesTheAppWithoutAskingThePdp(
        bool recordedOnVersion
    )
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();
        DataElementBlobVersion blobVersion = CreateBlobVersion(
            instanceGuid,
            dataGuid,
            recordedOnVersion ? _dataType : null
        );
        string blobVersionId = BlobVersionId.Encode(blobVersion.Id);
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid, blobVersion);
        fixture.Application.DataTypes.Single().ActionRequiredToRead = "sign";
        fixture.Pdp.SetupPermitAction("sign", false);
        fixture
            .DataRepository.Setup(d =>
                d.Read(instanceGuid, dataGuid, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new DataElementInternal
                {
                    Id = dataGuid,
                    InstanceGuid = instanceGuid,
                    DataType = _dataType,
                }
            );

        using MemoryStream content = new(Encoding.UTF8.GetBytes("version content"));
        string blobPath = DataElementHelper.GetVersionedBlobPath(
            "ttd/apps-test",
            instanceGuid,
            blobVersionId
        );
        fixture
            .BlobRepository.Setup(b =>
                b.ReadBlob("ttd", blobPath, null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(content);

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            dataGuid,
            blobVersionId,
            CancellationToken.None
        );

        // Assert
        fixture.Pdp.VerifyAsked(question => question.Action == "sign", Times.Never());
        fixture.DataRepository.Verify(
            d => d.Read(instanceGuid, dataGuid, It.IsAny<CancellationToken>()),
            recordedOnVersion ? Times.Never() : Times.Once()
        );
        FileStreamResult file = Assert.IsType<FileStreamResult>(result);
        Assert.Same(content, file.FileStream);
    }

    [Fact]
    public async Task GetBlobVersion_WithoutRecordedDataTypeOfDeletedElement_ReturnsNotFoundBeforeReadingBlob()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();
        DataElementBlobVersion blobVersion = CreateBlobVersion(instanceGuid, dataGuid, null);
        string blobVersionId = BlobVersionId.Encode(blobVersion.Id);
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid, blobVersion);
        fixture
            .DataRepository.Setup(d =>
                d.Read(instanceGuid, dataGuid, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync((DataElementInternal)null);

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            dataGuid,
            blobVersionId,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("data_element_not_found", problem.Type);
        Assert.Equal($"Unable to find any data element with id: {dataGuid}.", problem.Detail);
        VerifyNoContentReadSideEffects(fixture.DataRepository, fixture.BlobRepository);
    }

    [Fact]
    public async Task GetBlobVersion_WhenInstanceIsMissing_ReturnsInstanceNotFoundBeforeReadingBlob()
    {
        // Arrange
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(Guid.NewGuid());
        Guid missingInstanceGuid = Guid.NewGuid();

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            missingInstanceGuid,
            Guid.NewGuid(),
            BlobVersionId.Encode(Guid.CreateVersion7()),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("instance_not_found", problem.Type);
        Assert.Equal(
            $"Unable to find any instance with id: {missingInstanceGuid}.",
            problem.Detail
        );
        VerifyNoContentReadSideEffects(fixture.DataRepository, fixture.BlobRepository);
    }

    [Fact]
    public async Task GetBlobVersion_WhenVersionIsMissing_ReturnsNotFoundBeforeReadingBlob()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid);
        fixture
            .DataRepository.Setup(d =>
                d.ReadBlobVersion(
                    instanceGuid,
                    dataGuid,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((DataElementBlobVersion)null);

        // Act
        string blobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            dataGuid,
            blobVersionId,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal(
            $"Unable to find blob version {blobVersionId} of data element {dataGuid}.",
            problem.Detail
        );
        VerifyNoContentReadSideEffects(fixture.DataRepository, fixture.BlobRepository);
        fixture.DataRepository.Verify(
            d => d.Read(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task GetBlobVersion_WhenBlobIsMissing_ReturnsNotFound()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();
        DataElementBlobVersion blobVersion = CreateBlobVersion(instanceGuid, dataGuid, _dataType);
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid, blobVersion);
        fixture
            .BlobRepository.Setup(b =>
                b.ReadBlob(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((Stream)null);

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            dataGuid,
            BlobVersionId.Encode(blobVersion.Id),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal(
            $"Unable to read blob version {BlobVersionId.Encode(blobVersion.Id)} of data element {dataGuid}.",
            problem.Detail
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetBlobVersion_WhenDataTypeIsUnknown_ReturnsBadRequestBeforeReadingBlob(
        bool recordedOnVersion
    )
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();
        DataElementBlobVersion blobVersion = CreateBlobVersion(
            instanceGuid,
            dataGuid,
            recordedOnVersion ? "unknown-data-type" : null
        );
        string blobVersionId = BlobVersionId.Encode(blobVersion.Id);
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid, blobVersion);
        fixture
            .DataRepository.Setup(d =>
                d.Read(instanceGuid, dataGuid, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new DataElementInternal
                {
                    Id = dataGuid,
                    InstanceGuid = instanceGuid,
                    DataType = "unknown-data-type",
                }
            );

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            dataGuid,
            blobVersionId,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status400BadRequest
        );
        Assert.Equal("data_type_not_declared", problem.Type);
        Assert.Equal(
            "Requested element type is not declared in application metadata",
            problem.Detail
        );
        VerifyNoContentReadSideEffects(fixture.DataRepository, fixture.BlobRepository);
    }

    [Theory]
    [InlineData("other-org", true)]
    [InlineData(null, true)]
    [InlineData("ttd", false)]
    public async Task GetBlobVersion_ForAnyoneButAuthorizedServiceOwner_ReturnsForbiddenBeforeReadingBlob(
        string org,
        bool authorized
    )
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid);
        fixture.HttpContext.User = org is null
            ? PrincipalUtil.GetPrincipal(200001, 1337)
            : CreateOrgPrincipal(org);
        fixture.Pdp.SetupPermitAction("read", authorized);

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            Guid.NewGuid(),
            BlobVersionId.Encode(Guid.CreateVersion7()),
            CancellationToken.None
        );

        // Assert
        ProblemDetails forbiddenProblem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status403Forbidden
        );
        fixture.DataRepository.Verify(
            d =>
                d.ReadBlobVersion(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        VerifyNoContentReadSideEffects(fixture.DataRepository, fixture.BlobRepository);
    }

    [Fact]
    public async Task GetBlobVersion_SyncAdapter_ReturnsForbiddenBeforeReadingBlob()
    {
        // Arrange - the sync adapter's PDP bypass does not extend to blob versions, so the PDP's
        // refusal stands although the bypass would have let the sync adapter through.
        Guid instanceGuid = Guid.NewGuid();
        BlobVersionReadFixture fixture = CreateBlobVersionReadFixture(instanceGuid);
        fixture.HttpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(AltinnCoreClaimTypes.Org, "ttd"),
                    new Claim("scope", AuthorizationServiceFactory.SyncAdapterScope),
                ],
                "test"
            )
        );
        fixture.Pdp.SetupPermitAction("read", false);

        // Act
        ActionResult result = await fixture.Sut.GetBlobVersion(
            12345,
            instanceGuid,
            Guid.NewGuid(),
            BlobVersionId.Encode(Guid.CreateVersion7()),
            CancellationToken.None
        );

        // Assert
        ProblemDetails forbiddenProblem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status403Forbidden
        );
        fixture.DataRepository.Verify(
            d =>
                d.ReadBlobVersion(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        VerifyNoContentReadSideEffects(fixture.DataRepository, fixture.BlobRepository);
    }

    [Fact]
    public async Task Get_WhenBlobIsMissing_ReturnsNotFoundWithVersionHeaders()
    {
        (DataController testController, _, Mock<IBlobRepository> blobRepositoryMock) =
            GetTestController(
                ["/isRead"],
                blobVersionId: BlobVersionId.Encode(Guid.CreateVersion7())
            );
        blobRepositoryMock
            .Setup(b =>
                b.ReadBlob(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((Stream)null);

        ActionResult result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status404NotFound
        );
        Assert.StartsWith(
            "Unable to read data element from blob storage for ",
            problem.Detail,
            StringComparison.Ordinal
        );
        Assert.Equal("1", testController.Response.Headers[StorageHeaders.InstanceVersion]);
        Assert.Equal("1", testController.Response.Headers[StorageHeaders.ProcessStateVersion]);
    }

    [Fact]
    public async Task Get_OnDemand_UsesTheInstanceOwnersParty()
    {
        // The test instance belongs to party 555, while the route names another party.
        Mock<IOnDemandClient> onDemandClientMock = new();
        onDemandClientMock
            .Setup(c => c.GetStreamAsync(It.IsAny<string>()))
            .ReturnsAsync(new MemoryStream());
        (DataController testController, _, _) = GetTestController(
            ["/isRead"],
            blobStoragePathOverride: "ondemand/formdatapdf",
            onDemandClient: onDemandClientMock.Object
        );

        await testController.Get(12345, Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);

        onDemandClientMock.Verify(
            c =>
                c.GetStreamAsync(
                    It.Is<string>(url => url.Contains("/555/") && !url.Contains("/12345/"))
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Get_OnDemandRequestThrows_DoesNotWriteVersionHeaders()
    {
        Mock<IOnDemandClient> onDemandClientMock = new();
        onDemandClientMock
            .Setup(c => c.GetStreamAsync(It.IsAny<string>()))
            .ThrowsAsync(new HttpRequestException("on-demand request failed"));
        (DataController testController, _, _) = GetTestController(
            ["/isRead"],
            blobStoragePathOverride: "ondemand/formdatapdf",
            onDemandClient: onDemandClientMock.Object
        );

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            testController.Get(12345, Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None)
        );

        onDemandClientMock.Verify(c => c.GetStreamAsync(It.IsAny<string>()), Times.Once);
        Assert.False(testController.Response.Headers.ContainsKey(StorageHeaders.InstanceVersion));
        Assert.False(
            testController.Response.Headers.ContainsKey(StorageHeaders.ProcessStateVersion)
        );
    }

    [Fact]
    public async Task Get_WithMatchingIfMatch_ReturnsFileAndEmitsETag()
    {
        string currentBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        HeaderDictionary requestHeaders = new()
        {
            [HeaderNames.IfMatch] = $"\"{currentBlobVersionId}\"",
        };
        (DataController testController, _, _) = GetTestController(
            ["/isRead"],
            blobVersionId: currentBlobVersionId,
            requestHeaders: requestHeaders
        );

        ActionResult result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        Assert.IsType<FileStreamResult>(result);
        Assert.Equal(
            $"\"{currentBlobVersionId}\"",
            testController.Response.Headers[HeaderNames.ETag]
        );
    }

    [Fact]
    public async Task Get_WithStaleIfMatch_ReturnsPreconditionFailedBeforeReadingBlob()
    {
        string currentBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        string staleBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        HeaderDictionary requestHeaders = new()
        {
            [HeaderNames.IfMatch] = $"\"{staleBlobVersionId}\"",
        };
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            ["/isRead"],
            blobVersionId: currentBlobVersionId,
            requestHeaders: requestHeaders
        );

        ActionResult result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        StatusCodeResult preconditionFailed = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, preconditionFailed.StatusCode);
        Assert.False(testController.Response.Headers.ContainsKey(StorageHeaders.InstanceVersion));
        Assert.False(
            testController.Response.Headers.ContainsKey(StorageHeaders.ProcessStateVersion)
        );
        VerifyNoContentReadSideEffects(dataRepositoryMock, blobRepositoryMock);
    }

    [Fact]
    public async Task Get_WithIfMatchAndNoBlobVersion_ReturnsPreconditionFailedBeforeReadingBlob()
    {
        string expectedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        HeaderDictionary requestHeaders = new()
        {
            [HeaderNames.IfMatch] = $"\"{expectedBlobVersionId}\"",
        };
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(["/isRead"], blobVersionId: null, requestHeaders: requestHeaders);

        ActionResult result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        StatusCodeResult preconditionFailed = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, preconditionFailed.StatusCode);
        Assert.False(testController.Response.Headers.ContainsKey(StorageHeaders.InstanceVersion));
        Assert.False(
            testController.Response.Headers.ContainsKey(StorageHeaders.ProcessStateVersion)
        );
        VerifyNoContentReadSideEffects(dataRepositoryMock, blobRepositoryMock);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/\"weak\"")]
    [InlineData("\"first\", \"second\"")]
    [InlineData("\"not-a-blob-version\"")]
    public async Task Get_WithInvalidIfMatch_ReturnsBadRequestBeforeReadingBlob(string ifMatch)
    {
        HeaderDictionary requestHeaders = new() { [HeaderNames.IfMatch] = ifMatch };
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            ["/isRead"],
            blobVersionId: BlobVersionId.Encode(Guid.CreateVersion7()),
            requestHeaders: requestHeaders
        );

        ActionResult result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status400BadRequest
        );
        Assert.Equal(
            ifMatch == "\"not-a-blob-version\""
                ? "If-Match ETag value must be a blob version id."
                : "If-Match must contain exactly one strong ETag.",
            problem.Detail
        );
        VerifyNoContentReadSideEffects(dataRepositoryMock, blobRepositoryMock);
    }

    [Theory]
    [InlineData("\"EREREREREREREREREREREQ\"")]
    [InlineData("*")]
    public async Task Get_HiddenHardDeletedElement_WithIfMatch_ReturnsNotFound(string ifMatch)
    {
        HeaderDictionary requestHeaders = new() { [HeaderNames.IfMatch] = ifMatch };
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            ["/isRead"],
            blobVersionId: BlobVersionId.Encode(Guid.CreateVersion7()),
            requestHeaders: requestHeaders,
            isHardDeleted: true
        );

        ActionResult result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        Assert.IsType<NotFoundResult>(result);
        Assert.Equal("1", testController.Response.Headers[StorageHeaders.InstanceVersion]);
        Assert.Equal("1", testController.Response.Headers[StorageHeaders.ProcessStateVersion]);
        VerifyNoContentReadSideEffects(dataRepositoryMock, blobRepositoryMock);
    }

    [Fact]
    public async Task Get_WhenInstanceReadAuthorizationFails_IgnoresMalformedIfMatch()
    {
        HeaderDictionary requestHeaders = new() { [HeaderNames.IfMatch] = "*" };
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(["/isRead"], requestHeaders: requestHeaders, authorized: false);

        ActionResult result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        ProblemDetails forbiddenProblem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status403Forbidden
        );
        dataRepositoryMock.Verify(
            repository =>
                repository.Read(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Get_WithoutBlobVersionId_OmitsETag()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/isRead"];
        (DataController testController, _, _) = GetTestController(
            expectedPropertiesForPatch,
            blobVersionId: null
        );

        // Act
        var result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result is FileStreamResult);
        Assert.False(testController.Response.Headers.ContainsKey(HeaderNames.ETag));
    }

    [Fact]
    public async Task OverwriteData_LinksUseTheInstanceOwnersParty()
    {
        // The test instance belongs to party 555, while the route names another party.
        (DataController testController, _, _) = GetTestController(
            _expectedPropertiesForOverwrite,
            true,
            blobVersionId: "existing-version-id"
        );

        ActionResult<DataElement> result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        DataElement element = Assert.IsType<DataElement>(
            Assert.IsType<OkObjectResult>(result.Result).Value
        );
        Assert.Contains("/instances/555/", element.SelfLinks.Platform, StringComparison.Ordinal);
        Assert.DoesNotContain(
            $"/instances/{_instanceOwnerPartyId}/",
            element.SelfLinks.Platform,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task OverwriteData_VerifyDataRepositoryUpdateInput()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(
                expectedPropertiesForPatch,
                true,
                blobVersionId: "existing-version-id"
            );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.Is<Dictionary<string, object>>(p =>
                        VerifyPropertyListInput(
                            expectedPropertiesForPatch.Count,
                            expectedPropertiesForPatch,
                            p
                        )
                    ),
                    It.Is<DataElementUpdateContext>(o => !o.IgnoreLock),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_WithoutIfMatch_UsesReadBlobVersionAsExpectedCurrentBlobVersion()
    {
        // Arrange
        string currentBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(
                expectedPropertiesForPatch,
                includeRequestBody: true,
                blobVersionId: currentBlobVersionId
            );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.Is<DataElementUpdateContext>(o =>
                        !o.IgnoreLock && o.ExpectedCurrentBlobVersion == null
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_WithIfMatch_UsesHeaderBlobVersionAsExpectedCurrentBlobVersion()
    {
        // Arrange
        string currentBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        string ifMatchBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        HeaderDictionary headers = new()
        {
            { HeaderNames.IfMatch, new StringValues($"\"{ifMatchBlobVersionId}\"") },
        };

        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(
                expectedPropertiesForPatch,
                includeRequestBody: true,
                blobVersionId: currentBlobVersionId,
                requestHeaders: headers
            );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.Is<DataElementUpdateContext>(o =>
                        !o.IgnoreLock && o.ExpectedCurrentBlobVersion == ifMatchBlobVersionId
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_InvalidIfMatch_ReturnsBadRequestBeforeUpload()
    {
        // Arrange
        string currentBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = [];
        HeaderDictionary headers = new()
        {
            { HeaderNames.IfMatch, new StringValues("\"not-a-blob-version\"") },
        };

        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            blobVersionId: currentBlobVersionId,
            requestHeaders: headers
        );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status400BadRequest
        );
        Assert.Equal("If-Match ETag value must be a blob version id.", problem.Detail);
        blobRepositoryMock.Verify(
            b =>
                b.WriteBlob(
                    It.IsAny<string>(),
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>()
                ),
            Times.Never
        );
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task OverwriteData_Success_EmitsAllocatedBlobVersionETag()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        (DataController testController, _, _) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            blobVersionId: BlobVersionId.Encode(Guid.CreateVersion7()),
            allocatedBlobVersionId: allocatedBlobVersionId
        );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });
        Assert.Equal(
            $"\"{allocatedBlobVersionId}\"",
            testController.Response.Headers[HeaderNames.ETag]
        );
    }

    [Theory]
    [InlineData(DataWriteEndpoint.Overwrite, LateFailureDependency.FileScan)]
    [InlineData(DataWriteEndpoint.Overwrite, LateFailureDependency.EventDispatch)]
    [InlineData(DataWriteEndpoint.CreateAndUpload, LateFailureDependency.FileScan)]
    [InlineData(DataWriteEndpoint.CreateAndUpload, LateFailureDependency.EventDispatch)]
    public async Task DataWrite_LateFailure_DoesNotWriteVersionHeadersOrETag(
        DataWriteEndpoint endpoint,
        LateFailureDependency dependency
    )
    {
        Action<Mock<IDataService>> configureDataService = null;
        Action<Mock<IInstanceEventService>> configureInstanceEventService = null;

        if (dependency == LateFailureDependency.FileScan)
        {
            configureDataService = mock =>
                mock.Setup(d =>
                        d.StartFileScan(
                            It.IsAny<InstanceInternal>(),
                            It.IsAny<DataType>(),
                            It.IsAny<DataElementInternal>(),
                            It.IsAny<DateTimeOffset>(),
                            It.IsAny<int?>(),
                            It.IsAny<CancellationToken>()
                        )
                    )
                    .ThrowsAsync(new InvalidOperationException("file scan failed"));
        }
        else
        {
            InstanceEventType eventType =
                endpoint == DataWriteEndpoint.Overwrite
                    ? InstanceEventType.Saved
                    : InstanceEventType.Created;
            configureInstanceEventService = mock =>
                mock.Setup(e =>
                        e.DispatchEvent(
                            eventType,
                            It.IsAny<InstanceInternal>(),
                            It.IsAny<DataElementInternal>()
                        )
                    )
                    .ThrowsAsync(new InvalidOperationException("event dispatch failed"));
        }

        (DataController testController, _, _) = GetTestController(
            endpoint == DataWriteEndpoint.Overwrite ? _expectedPropertiesForOverwrite : [],
            includeRequestBody: true,
            blobVersionId: endpoint == DataWriteEndpoint.Overwrite
                ? BlobVersionId.Encode(Guid.CreateVersion7())
                : null,
            configureDataService: configureDataService,
            configureInstanceEventService: configureInstanceEventService
        );

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (endpoint == DataWriteEndpoint.Overwrite)
            {
                await testController.OverwriteData(
                    _instanceOwnerPartyId,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    CancellationToken.None
                );
            }
            else
            {
                await testController.CreateAndUploadData(
                    _instanceOwnerPartyId,
                    Guid.NewGuid(),
                    _dataType,
                    CancellationToken.None
                );
            }
        });

        if (endpoint == DataWriteEndpoint.Overwrite)
        {
            Assert.False(testController.Response.Headers.ContainsKey(HeaderNames.ETag));
        }
        Assert.False(testController.Response.Headers.ContainsKey(StorageHeaders.InstanceVersion));
        Assert.False(
            testController.Response.Headers.ContainsKey(StorageHeaders.ProcessStateVersion)
        );
    }

    [Fact]
    public async Task OverwriteData_UsesUpdatedBlobVersionForFileScan()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        Mock<IDataService> dataServiceMock = null;
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(
                expectedPropertiesForPatch,
                includeRequestBody: true,
                blobVersionId: "existing-version-id",
                configureDataService: mock => dataServiceMock = mock,
                allocatedBlobVersionId: allocatedBlobVersionId
            );

        dataRepositoryMock
            .Setup(d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new DataElementInternal { BlobVersionId = allocatedBlobVersionId });

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });
        dataServiceMock.Verify(
            d =>
                d.StartFileScan(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataType>(),
                    It.Is<DataElementInternal>(de => de.BlobVersionId == allocatedBlobVersionId),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Get_BlobStoragePathOutsideInstance_ReturnsNotFound()
    {
        // Arrange
        string blobVersionId = "AZfQZ9nHc0eLm4Xv2R1qAA";
        (DataController testController, _, Mock<IBlobRepository> blobRepositoryMock) =
            GetTestController(
                ["/isRead"],
                blobStoragePathOverride: $"{_appId}/{Guid.NewGuid()}/data-elements/{blobVersionId}"
            );

        // Act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            testController.Get(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                CancellationToken.None
            )
        );

        blobRepositoryMock.Verify(
            b =>
                b.ReadBlob(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task OverwriteData_BlobStoragePathOutsideInstance_ReturnsInternalServerError()
    {
        // Arrange
        string blobVersionId = "AZfQZ9nHc0eLm4Xv2R1qAA";
        (DataController testController, _, Mock<IBlobRepository> blobRepositoryMock) =
            GetTestController(
                [],
                includeRequestBody: true,
                blobStoragePathOverride: $"{_appId}/{Guid.NewGuid()}/data-elements/{blobVersionId}"
            );

        // Act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            testController.OverwriteData(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                CancellationToken.None
            )
        );

        blobRepositoryMock.Verify(
            b =>
                b.WriteBlob(
                    It.IsAny<string>(),
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>()
                ),
            Times.Never
        );
    }

    public enum ApplicationLookupEndpoint
    {
        Delete,
        Get,
        CreateAndUpload,
        Overwrite,
        Update,
    }

    [Theory]
    [InlineData(ApplicationLookupEndpoint.Delete)]
    [InlineData(ApplicationLookupEndpoint.Get)]
    [InlineData(ApplicationLookupEndpoint.CreateAndUpload)]
    [InlineData(ApplicationLookupEndpoint.Overwrite)]
    [InlineData(ApplicationLookupEndpoint.Update)]
    public async Task ApplicationNotFound_ReturnsNotFound(ApplicationLookupEndpoint endpoint)
    {
        // Arrange
        (DataController testController, _, _) = GetTestController(
            _expectedPropertiesForOverwrite,
            includeRequestBody: true,
            blobVersionId: "existing-version-id",
            applicationExists: false
        );

        Guid instanceGuid = Guid.NewGuid();
        Guid dataGuid = Guid.NewGuid();

        // Act
        ActionResult result = endpoint switch
        {
            ApplicationLookupEndpoint.Delete => (
                await testController.Delete(
                    _instanceOwnerPartyId,
                    instanceGuid,
                    dataGuid,
                    false,
                    CancellationToken.None
                )
            ).Result,
            ApplicationLookupEndpoint.Get => await testController.Get(
                _instanceOwnerPartyId,
                instanceGuid,
                dataGuid,
                CancellationToken.None
            ),
            ApplicationLookupEndpoint.CreateAndUpload => (
                await testController.CreateAndUploadData(
                    _instanceOwnerPartyId,
                    instanceGuid,
                    _dataType,
                    CancellationToken.None
                )
            ).Result,
            ApplicationLookupEndpoint.Overwrite => (
                await testController.OverwriteData(
                    _instanceOwnerPartyId,
                    instanceGuid,
                    dataGuid,
                    CancellationToken.None
                )
            ).Result,
            ApplicationLookupEndpoint.Update => (
                await testController.Update(
                    _instanceOwnerPartyId,
                    instanceGuid,
                    dataGuid,
                    new DataElement
                    {
                        Id = $"{dataGuid}",
                        InstanceGuid = $"{instanceGuid}",
                        DataType = _dataType,
                    },
                    CancellationToken.None
                )
            ).Result,
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint)),
        };

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("application_not_found", problem.Type);
        Assert.Equal($"Cannot find application {_appId} in storage", problem.Detail);
    }

    [Fact]
    public async Task Update_VerifyDataRepositoryUpdateInput()
    {
        // Arrange
        List<string> expectedPropertiesForPatch =
        [
            "/locked",
            "/refs",
            "/references",
            "/tags",
            "/userDefinedMetadata",
            "/metadata",
            "/deleteStatus",
            "/lastChanged",
            "/lastChangedBy",
        ];

        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(expectedPropertiesForPatch, true);

        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        var input = new DataElement
        {
            Id = $"{dataElementId}",
            InstanceGuid = $"{instanceGuid}",
            DataType = _dataType,
        };

        // Act
        var result = await testController.Update(
            _instanceOwnerPartyId,
            instanceGuid,
            dataElementId,
            input,
            CancellationToken.None
        );

        // Assert
        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.Is<Dictionary<string, object>>(p =>
                        VerifyPropertyListInput(
                            expectedPropertiesForPatch.Count,
                            expectedPropertiesForPatch,
                            p
                        )
                    ),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Update_MetadataNotFound_ReturnsNotFound()
    {
        // Arrange
        List<string> expectedPropertiesForPatch =
        [
            "/locked",
            "/refs",
            "/references",
            "/tags",
            "/userDefinedMetadata",
            "/metadata",
            "/deleteStatus",
            "/lastChanged",
            "/lastChangedBy",
        ];

        (DataController testController, _, _) = GetTestController(
            expectedPropertiesForPatch,
            true,
            repositoryExceptionOnUpdate: new RepositoryException(
                "Data element was not found.",
                HttpStatusCode.NotFound
            )
        );

        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        var input = new DataElement
        {
            Id = dataElementId.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = _dataType,
        };

        // Act
        var result = await testController.Update(
            _instanceOwnerPartyId,
            instanceGuid,
            dataElementId,
            input,
            CancellationToken.None
        );

        // Assert
        var objectResult = Assert.IsType<ObjectResult>(result.Result, exactMatch: false);
        Assert.Equal(StatusCodes.Status404NotFound, objectResult.StatusCode);
    }

    [Fact]
    public async Task Update_ProcessStatusConflict_ReturnsConflictWithCurrentStatus()
    {
        // Arrange
        List<string> expectedPropertiesForPatch =
        [
            "/locked",
            "/refs",
            "/references",
            "/tags",
            "/userDefinedMetadata",
            "/metadata",
            "/deleteStatus",
            "/lastChanged",
            "/lastChangedBy",
        ];

        (DataController testController, _, _) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            repositoryExceptionOnUpdate: new ProcessStatusConflictException(
                ProcessStatus.Processing
            )
        );
        Guid instanceGuid = Guid.NewGuid();
        Guid dataElementId = Guid.NewGuid();
        DataElement input = new()
        {
            Id = dataElementId.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = _dataType,
        };

        // Act
        ActionResult<DataElement> result = await testController.Update(
            _instanceOwnerPartyId,
            instanceGuid,
            dataElementId,
            input,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("process_status_conflict", problem.Type);
        Assert.Contains("processing", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_Delayed_DoesNotUseLegacyRepositoryUpdate()
    {
        // Arrange
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController([]);

        // Act
        var result = await testController.Delete(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            true,
            CancellationToken.None
        );

        // Assert
        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Delete_DelayedMarkNotFound_ReturnsNotFound()
    {
        // Arrange
        List<string> expectedPropertiesForPatch =
        [
            "/deleteStatus",
            "/lastChanged",
            "/lastChangedBy",
        ];
        (DataController testController, _, _) = GetTestController(
            expectedPropertiesForPatch,
            repositoryExceptionOnUpdate: new RepositoryException(
                "Data element was not found.",
                HttpStatusCode.NotFound
            )
        );

        // Act
        var result = await testController.Delete(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            true,
            CancellationToken.None
        );

        // Assert
        var objectResult = Assert.IsType<ObjectResult>(result.Result, exactMatch: false);
        Assert.Equal(StatusCodes.Status404NotFound, objectResult.StatusCode);
    }

    [Fact]
    public async Task SetFileScanStatus_WithoutBlobVersion_DelegatesToRepository()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/fileScanResult"];
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(expectedPropertiesForPatch);

        // Act
        var result = await testController.SetFileScanStatus(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new FileScanStatus { FileScanResult = FileScanResult.Infected }
        );

        // Assert
        OkObjectResult okResult = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(new FileScanStatusResponse(FileScanStatusOutcome.Updated), okResult.Value);
        dataRepositoryMock.Verify(
            d =>
                d.UpdateFileScanStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.Is<FileScanStatus>(s =>
                        s.FileScanResult == FileScanResult.Infected
                        && string.IsNullOrEmpty(s.BlobVersionId)
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task SetFileScanStatus_WithBlobVersion_DelegatesToRepository()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/fileScanResult"];
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(expectedPropertiesForPatch, blobVersionId: "current-version-id");
        StorageVersions expectedVersions = new(12, 7);
        dataRepositoryMock
            .Setup(d =>
                d.UpdateFileScanStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<FileScanStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                Task.FromResult(
                    new FileScanStatusUpdateResult(
                        FileScanStatusOutcome.Updated,
                        new DataElementWriteResult(new DataElementInternal(), expectedVersions)
                    )
                )
            );

        // Act
        var result = await testController.SetFileScanStatus(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new FileScanStatus
            {
                FileScanResult = FileScanResult.Infected,
                BlobVersionId = "current-version-id",
            }
        );

        // Assert
        OkObjectResult okResult = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(new FileScanStatusResponse(FileScanStatusOutcome.Updated), okResult.Value);
        Assert.Equal(
            "12",
            testController.Response.Headers[StorageHeaders.InstanceVersion].Single()
        );
        Assert.Equal(
            "7",
            testController.Response.Headers[StorageHeaders.ProcessStateVersion].Single()
        );
        dataRepositoryMock.Verify(
            d =>
                d.UpdateFileScanStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.Is<FileScanStatus>(s =>
                        s.FileScanResult == FileScanResult.Infected
                        && s.BlobVersionId == "current-version-id"
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(FileScanStatusOutcome.Deleted)]
    [InlineData(FileScanStatusOutcome.Superseded)]
    public async Task SetFileScanStatus_NotSet_ReturnsOutcomeWithoutVersionHeaders(
        FileScanStatusOutcome outcome
    )
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/fileScanResult"];
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(expectedPropertiesForPatch);
        dataRepositoryMock
            .Setup(d =>
                d.UpdateFileScanStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<FileScanStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.FromResult(new FileScanStatusUpdateResult(outcome)));

        // Act
        ActionResult<FileScanStatusResponse> result = await testController.SetFileScanStatus(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new FileScanStatus { FileScanResult = FileScanResult.Infected }
        );

        // Assert
        OkObjectResult okResult = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(new FileScanStatusResponse(outcome), okResult.Value);
        Assert.False(testController.Response.Headers.ContainsKey(StorageHeaders.InstanceVersion));
        Assert.False(
            testController.Response.Headers.ContainsKey(StorageHeaders.ProcessStateVersion)
        );
    }

    [Fact]
    public async Task SetFileScanStatus_InvalidBlobVersion_ReturnsBadRequest()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/fileScanResult"];
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(expectedPropertiesForPatch);
        dataRepositoryMock
            .Setup(d =>
                d.UpdateFileScanStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<FileScanStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(
                new RepositoryException("Invalid blob version", HttpStatusCode.BadRequest)
            );

        // Act
        ActionResult<FileScanStatusResponse> result = await testController.SetFileScanStatus(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new FileScanStatus
            {
                FileScanResult = FileScanResult.Infected,
                BlobVersionId = "not-a-valid-version",
            }
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status400BadRequest
        );
        Assert.Equal("Invalid blob version", problem.Detail);
    }

    [Fact]
    public async Task Get_IsReadUpdateNotFound_ReturnsNotFound()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/isRead"];
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            repositoryExceptionOnUpdate: new RepositoryException(
                "Data element was not found.",
                HttpStatusCode.NotFound
            )
        );

        // Act
        var result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("data_element_not_found", problem.Type);
        dataRepositoryMock.Verify(
            d =>
                d.UpdateReadStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    true,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        blobRepositoryMock.Verify(
            b =>
                b.ReadBlob(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Get_AlreadyReadDataElement_ReturnsFile_WithoutUpdate()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/isRead"];
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(expectedPropertiesForPatch, isRead: true);

        // Act
        var result = await testController.Get(
            12345,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        Assert.True(result is FileStreamResult);
        dataRepositoryMock.Verify(
            d =>
                d.UpdateReadStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task CreateAndUploadData_CreateMetadataThrows_DoesNotDeleteExplicitVersionBlob()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = ["/isRead"];
        Mock<IDataService> dataServiceMock = null;
        (DataController testController, _, Mock<IBlobRepository> blobRepositoryMock) =
            GetTestController(
                expectedPropertiesForPatch,
                includeRequestBody: true,
                throwOnCreate: true,
                configureDataService: mock => dataServiceMock = mock
            );

        // Act/assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            testController.CreateAndUploadData(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                _dataType,
                CancellationToken.None
            )
        );

        dataServiceMock.Verify(
            d =>
                d.UploadDataAndCreateDataElement(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<Stream>(),
                    It.IsAny<DataElementCreateOptions>(),
                    It.IsAny<long>(),
                    It.IsAny<int?>(),
                    null,
                    null,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Never
        );
    }

    [Fact]
    public async Task CreateAndUploadData_LinksUseTheInstanceOwnersParty()
    {
        // The test instance belongs to party 555, while the route names another party.
        (DataController testController, _, _) = GetTestController(
            ["/isRead"],
            includeRequestBody: true
        );

        ActionResult<DataElement> result = await testController.CreateAndUploadData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            _dataType,
            CancellationToken.None
        );

        DataElement createdElement = Assert.IsType<DataElement>(
            Assert.IsType<CreatedResult>(result.Result).Value
        );
        Assert.Contains(
            "/instances/555/",
            createdElement.SelfLinks.Platform,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            $"/instances/{_instanceOwnerPartyId}/",
            createdElement.SelfLinks.Platform,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task CreateAndUploadData_Success_PersistsAndQueuesBlobVersionId()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = ["/isRead"];
        Mock<IDataService> dataServiceMock = null;
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(
                expectedPropertiesForPatch,
                includeRequestBody: true,
                configureDataService: mock => dataServiceMock = mock,
                allocatedBlobVersionId: allocatedBlobVersionId
            );

        // Act
        ActionResult<DataElement> result = await testController.CreateAndUploadData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            _dataType,
            CancellationToken.None
        );

        // Assert
        var createdResult = Assert.IsType<CreatedResult>(result.Result);
        var createdElement = Assert.IsType<DataElement>(createdResult.Value);
        Assert.Equal(allocatedBlobVersionId, createdElement.BlobVersionId);
        Assert.EndsWith(
            $"/data-elements/{allocatedBlobVersionId}",
            createdElement.BlobStoragePath,
            StringComparison.Ordinal
        );

        dataServiceMock.Verify(
            d =>
                d.UploadDataAndCreateDataElement(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<Stream>(),
                    It.Is<DataElementCreateOptions>(options =>
                        options.DataElementId != Guid.Empty
                        && options.DataType == _dataType
                        && options.ContentType == "application/pdf"
                        && options.Filename == "filename.jpg"
                    ),
                    It.IsAny<long>(),
                    It.IsAny<int?>(),
                    null,
                    null,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        dataServiceMock.Verify(
            d =>
                d.StartFileScan(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<DataType>(),
                    It.Is<DataElementInternal>(de => de.BlobVersionId == allocatedBlobVersionId),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateAndUploadData_ProcessStatusConflict_ReturnsConflictWithCurrentStatus()
    {
        // Arrange
        (DataController testController, _, _) = GetTestController(
            [],
            includeRequestBody: true,
            configureDataService: dataService =>
                dataService
                    .Setup(service =>
                        service.UploadDataAndCreateDataElement(
                            It.IsAny<InstanceInternal>(),
                            It.IsAny<Stream>(),
                            It.IsAny<DataElementCreateOptions>(),
                            It.IsAny<long>(),
                            It.IsAny<int?>(),
                            It.IsAny<int?>(),
                            It.IsAny<int?>(),
                            It.IsAny<CancellationToken>()
                        )
                    )
                    .ThrowsAsync(new ProcessStatusConflictException(ProcessStatus.Processing))
        );

        // Act
        ActionResult<DataElement> result = await testController.CreateAndUploadData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            _dataType,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("process_status_conflict", problem.Type);
        Assert.Contains("processing", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OverwriteData_UpdateMetadataThrows_DoesNotDeleteExplicitVersionBlob()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            throwOnUpdate: true,
            blobVersionId: "existing-version-id",
            allocatedBlobVersionId: allocatedBlobVersionId
        );

        // Act/assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            testController.OverwriteData(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                CancellationToken.None
            )
        );

        blobRepositoryMock.Verify(
            b =>
                b.WriteBlob(
                    It.IsAny<string>(),
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>()
                ),
            Times.Once
        );
        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Never
        );
        dataRepositoryMock.Verify(
            d =>
                d.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    allocatedBlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task OverwriteData_UpdateMetadataConflict_DeletesExplicitVersionBlob()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            repositoryExceptionOnUpdate: new RepositoryException(
                "Data element is locked and cannot be updated.",
                HttpStatusCode.Conflict
            ),
            blobVersionId: "existing-version-id",
            allocatedBlobVersionId: allocatedBlobVersionId
        );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("Data element is locked and cannot be updated.", problem.Detail);
        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Once
        );
        dataRepositoryMock.Verify(
            d =>
                d.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    allocatedBlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_ProcessStatusConflict_ReturnsCurrentStatusAndDeletesAllocatedBlob()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            _expectedPropertiesForOverwrite,
            includeRequestBody: true,
            repositoryExceptionOnUpdate: new ProcessStatusConflictException(
                ProcessStatus.Processing
            ),
            blobVersionId: "existing-version-id",
            allocatedBlobVersionId: allocatedBlobVersionId
        );

        // Act
        ActionResult<DataElement> result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("process_status_conflict", problem.Type);
        Assert.Contains("processing", problem.Detail, StringComparison.Ordinal);
        blobRepositoryMock.Verify(
            repository =>
                repository.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Once
        );
        dataRepositoryMock.Verify(
            repository =>
                repository.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    allocatedBlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_UpdateMetadataConflictWithIfMatch_ReturnsPreconditionFailedAndDeletesExplicitVersionBlob()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        string currentBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        string ifMatchBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;
        HeaderDictionary headers = new()
        {
            { HeaderNames.IfMatch, new StringValues($"\"{ifMatchBlobVersionId}\"") },
        };

        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            repositoryExceptionOnUpdate: new DataElementBlobVersionMismatchException(
                "Data element current blob version did not match expected version.",
                1,
                1
            ),
            blobVersionId: currentBlobVersionId,
            allocatedBlobVersionId: allocatedBlobVersionId,
            requestHeaders: headers
        );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status412PreconditionFailed
        );
        Assert.Equal("data_element_blob_version_mismatch", problem.Type);
        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Once
        );
        dataRepositoryMock.Verify(
            d =>
                d.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    allocatedBlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_UpdateMetadataNotFound_DeletesExplicitVersionBlob()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            repositoryExceptionOnUpdate: new RepositoryException(
                "Data element was not found.",
                HttpStatusCode.NotFound
            ),
            blobVersionId: "existing-version-id",
            allocatedBlobVersionId: allocatedBlobVersionId
        );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("Data element was not found.", problem.Detail);
        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Once
        );
        dataRepositoryMock.Verify(
            d =>
                d.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    allocatedBlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_WriteBlobThrows_DeletesExplicitVersionBlobAllocation()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = [];
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            throwOnWriteBlob: true,
            blobVersionId: "existing-version-id",
            allocatedBlobVersionId: allocatedBlobVersionId
        );

        // Act/assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            testController.OverwriteData(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                CancellationToken.None
            )
        );

        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Once
        );
        dataRepositoryMock.Verify(
            d =>
                d.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    allocatedBlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task OverwriteData_ZeroLengthBlob_DeletesExplicitVersionBlobAllocation()
    {
        // Arrange
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = [];
        (
            DataController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: true,
            blobWriteSize: 0,
            blobVersionId: "existing-version-id",
            allocatedBlobVersionId: allocatedBlobVersionId
        );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status422UnprocessableEntity
        );
        Assert.Equal("empty_file", problem.Type);
        Assert.Equal("Could not process attached file", problem.Detail);
        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Once
        );
        dataRepositoryMock.Verify(
            d =>
                d.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    allocatedBlobVersionId,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task CreateAndUploadData_ZeroLengthBlob_DoesNotDeleteExplicitVersionBlob()
    {
        List<string> expectedPropertiesForPatch = ["/isRead"];
        Mock<IDataService> dataServiceMock = null;
        (DataController testController, _, Mock<IBlobRepository> blobRepositoryMock) =
            GetTestController(
                expectedPropertiesForPatch,
                includeRequestBody: true,
                configureDataService: mock =>
                {
                    dataServiceMock = mock;
                    mock.Setup(d =>
                            d.UploadDataAndCreateDataElement(
                                It.IsAny<InstanceInternal>(),
                                It.IsAny<Stream>(),
                                It.IsAny<DataElementCreateOptions>(),
                                It.IsAny<long>(),
                                It.IsAny<int?>(),
                                null,
                                null,
                                It.IsAny<CancellationToken>()
                            )
                        )
                        .ThrowsAsync(
                            new InvalidDataException("Empty stream provided. Cannot persist data.")
                        );
                }
            );

        var result = await testController.CreateAndUploadData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            _dataType,
            CancellationToken.None
        );

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status400BadRequest
        );
        Assert.Equal("Empty stream provided. Cannot persist data.", problem.Detail);
        dataServiceMock.Verify(
            d =>
                d.UploadDataAndCreateDataElement(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<Stream>(),
                    It.IsAny<DataElementCreateOptions>(),
                    It.IsAny<long>(),
                    It.IsAny<int?>(),
                    null,
                    null,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        blobRepositoryMock.Verify(
            b => b.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Never
        );
    }

    [Fact]
    public async Task OverwriteData_NullExistingBlobVersionId_StoresNewBlobVersionId()
    {
        string allocatedBlobVersionId = BlobVersionId.Encode(Guid.CreateVersion7());
        List<string> expectedPropertiesForPatch = _expectedPropertiesForOverwrite;

        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(
                expectedPropertiesForPatch,
                includeRequestBody: true,
                blobVersionId: null,
                allocatedBlobVersionId: allocatedBlobVersionId
            );

        // Act
        var result = await testController.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None
        );

        Assert.True(result.Result is OkObjectResult { StatusCode: StatusCodes.Status200OK });

        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.Is<Dictionary<string, object>>(p =>
                        p.ContainsKey("/currentBlobVersion")
                        && (string)p["/currentBlobVersion"] == allocatedBlobVersionId
                        && p.ContainsKey("/blobStoragePath")
                        && ((string)p["/blobStoragePath"]).EndsWith(
                            $"/data-elements/{allocatedBlobVersionId}",
                            StringComparison.Ordinal
                        )
                    ),
                    It.Is<DataElementUpdateContext>(o => !o.IgnoreLock),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(DataWriteEndpoint.CreateAndUpload)]
    [InlineData(DataWriteEndpoint.Overwrite)]
    [InlineData(DataWriteEndpoint.Delete)]
    [InlineData(DataWriteEndpoint.UpdateMetadata)]
    public async Task DataWrite_TaskBoundDataTypeOutsideItsTasks_ReturnsConflictWithoutWriting(
        DataWriteEndpoint endpoint
    )
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(endpoint, ["Task_2"]);

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            endpoint
        );

        // Assert
        ObjectResult conflict = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal("task_binding_conflict", Assert.IsType<ProblemDetails>(conflict.Value).Type);
        VerifyNothingWritten(fixture);
    }

    [Fact]
    public async Task Delete_AutoDeleteOnProcessEndDataAfterProcessEnd_Succeeds()
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(
            DataWriteEndpoint.Delete,
            ["Task_2"],
            currentTask: null,
            processEnded: true,
            autoDeleteOnProcessEnd: true
        );

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            DataWriteEndpoint.Delete
        );

        // Assert
        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Theory]
    [InlineData(DataWriteEndpoint.CreateAndUpload)]
    [InlineData(DataWriteEndpoint.Overwrite)]
    [InlineData(DataWriteEndpoint.UpdateMetadata)]
    public async Task DataWrite_AutoDeleteOnProcessEndDataAfterProcessEnd_ReturnsConflictWithoutWriting(
        DataWriteEndpoint endpoint
    )
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(
            endpoint,
            ["Task_2"],
            currentTask: null,
            processEnded: true,
            autoDeleteOnProcessEnd: true
        );

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            endpoint
        );

        // Assert
        ObjectResult conflict = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal("task_binding_conflict", Assert.IsType<ProblemDetails>(conflict.Value).Type);
        VerifyNothingWritten(fixture);
    }

    [Theory]
    [InlineData(DataWriteEndpoint.CreateAndUpload)]
    [InlineData(DataWriteEndpoint.Overwrite)]
    [InlineData(DataWriteEndpoint.Delete)]
    [InlineData(DataWriteEndpoint.UpdateMetadata)]
    public async Task DataWrite_TaskBoundDataTypeWriteNotAuthorized_ReturnsForbidBeforeTaskBinding(
        DataWriteEndpoint endpoint
    )
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(
            endpoint,
            ["Task_2"],
            writeAuthorized: false
        );

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            endpoint
        );

        // Assert
        await ProblemAsserts.AssertProblemAsync(result.Result, StatusCodes.Status403Forbidden);
    }

    [Theory]
    [InlineData(DataWriteEndpoint.CreateAndUpload)]
    [InlineData(DataWriteEndpoint.Overwrite)]
    [InlineData(DataWriteEndpoint.Delete)]
    [InlineData(DataWriteEndpoint.UpdateMetadata)]
    public async Task DataWrite_TaskBoundDataTypeInItsTasks_Succeeds(DataWriteEndpoint endpoint)
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(endpoint, ["Task_2", "Task_1"]);

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            endpoint
        );

        // Assert
        Assert.IsType(
            endpoint == DataWriteEndpoint.CreateAndUpload
                ? typeof(CreatedResult)
                : typeof(OkObjectResult),
            result.Result
        );
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, null)]
    public async Task OverwriteData_WithoutProcessStateVersionHeader_ExpectsSnapshotVersionOnlyForTaskBoundDataType(
        bool taskBound,
        int? expectedProcessStateVersion
    )
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(
            DataWriteEndpoint.Overwrite,
            taskBound ? ["Task_1"] : null
        );

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            DataWriteEndpoint.Overwrite
        );

        // Assert
        Assert.IsType<OkObjectResult>(result.Result);
        fixture.DataRepository.Verify(
            repository =>
                repository.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.Is<DataElementUpdateContext>(context =>
                        context.ExpectedProcessStateVersion == expectedProcessStateVersion
                    ),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_ProcessStateVersionHeaderDiffersFromSnapshot_ReturnsPreconditionFailedBeforeUpload()
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(
            DataWriteEndpoint.Overwrite,
            ["Task_1"]
        );

        // Act
        ActionResult<DataElement> result = await fixture.Controller.OverwriteData(
            _instanceOwnerPartyId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CancellationToken.None,
            ifProcessStateVersionMatch: "2"
        );

        // Assert
        ObjectResult preconditionFailed = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, preconditionFailed.StatusCode);
        VerifyNothingWritten(fixture);
    }

    [Fact]
    public async Task OverwriteData_LockedElementOfTaskBoundDataType_IgnoresLock()
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(
            DataWriteEndpoint.Overwrite,
            ["Task_1"],
            dataElementLocked: true
        );

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            DataWriteEndpoint.Overwrite
        );

        // Assert
        Assert.IsType<OkObjectResult>(result.Result);
        fixture.DataRepository.Verify(
            repository =>
                repository.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.Is<DataElementUpdateContext>(context => context.IgnoreLock),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task OverwriteData_LockedElementOfUnboundDataType_ReturnsConflictWithoutWriting()
    {
        // Arrange
        TaskBoundTestFixture fixture = GetTaskBoundTestController(
            DataWriteEndpoint.Overwrite,
            taskIds: null,
            dataElementLocked: true
        );

        // Act
        ActionResult<DataElement> result = await CallDataWriteEndpoint(
            fixture.Controller,
            DataWriteEndpoint.Overwrite
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("data_element_locked", problem.Type);
        Assert.EndsWith(
            " is locked and cannot be updated",
            problem.Detail,
            StringComparison.Ordinal
        );
        VerifyNothingWritten(fixture);
    }

    [Fact]
    public async Task Update_DataTypeDiffersFromStoredElement_ReturnsBadRequest()
    {
        // Arrange
        (DataController testController, Mock<IDataRepository> dataRepositoryMock, _) =
            GetTestController(_expectedPropertiesForUpdate);

        // Act
        ActionResult<DataElement> result = await UpdateDataElementMetadata(
            testController,
            "other-type"
        );

        // Assert
        ObjectResult badRequest = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status400BadRequest, badRequest.StatusCode);
        ProblemDetails problem = Assert.IsType<ProblemDetails>(badRequest.Value);
        Assert.Equal("You can't change dataElement.DataType in an update request", problem.Detail);
        dataRepositoryMock.Verify(
            d =>
                d.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    private static ClaimsPrincipal CreateOrgPrincipal(string org) =>
        new(new ClaimsIdentity([new Claim(AltinnCoreClaimTypes.Org, org)], "test"));

    private sealed record TaskBoundTestFixture(
        DataController Controller,
        Mock<IDataRepository> DataRepository,
        Mock<IBlobRepository> BlobRepository,
        Mock<IDataService> DataService,
        Mock<IInstanceMutationRepository> InstanceMutationRepository
    );

    private TaskBoundTestFixture GetTaskBoundTestController(
        DataWriteEndpoint endpoint,
        List<string> taskIds,
        string currentTask = "Task_1",
        bool processEnded = false,
        bool autoDeleteOnProcessEnd = false,
        bool writeAuthorized = true,
        bool dataElementLocked = false
    )
    {
        List<string> expectedPropertiesForPatch = endpoint switch
        {
            DataWriteEndpoint.Overwrite => _expectedPropertiesForOverwrite,
            DataWriteEndpoint.UpdateMetadata => _expectedPropertiesForUpdate,
            _ => [],
        };
        Mock<IDataService> dataServiceMock = new();
        Mock<IInstanceMutationRepository> instanceMutationRepositoryMock = new();

        (
            DataController controller,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IBlobRepository> blobRepositoryMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            includeRequestBody: endpoint
                is DataWriteEndpoint.CreateAndUpload
                    or DataWriteEndpoint.Overwrite,
            blobVersionId: endpoint == DataWriteEndpoint.Overwrite ? "existing-version-id" : null,
            dataServiceMock: dataServiceMock,
            instanceMutationRepositoryMock: instanceMutationRepositoryMock,
            dataTypeTaskIds: taskIds,
            dataTypeAutoDeleteOnProcessEnd: autoDeleteOnProcessEnd,
            dataTypeWriteAuthorized: writeAuthorized,
            currentTask: currentTask,
            processEnded: processEnded,
            dataElementLocked: dataElementLocked
        );

        return new TaskBoundTestFixture(
            controller,
            dataRepositoryMock,
            blobRepositoryMock,
            dataServiceMock,
            instanceMutationRepositoryMock
        );
    }

    private static void VerifyNothingWritten(TaskBoundTestFixture fixture)
    {
        fixture.DataService.Verify(
            service =>
                service.UploadDataAndCreateDataElement(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<Stream>(),
                    It.IsAny<DataElementCreateOptions>(),
                    It.IsAny<long>(),
                    It.IsAny<int?>(),
                    It.IsAny<int?>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        fixture.BlobRepository.Verify(
            repository =>
                repository.WriteBlob(
                    It.IsAny<string>(),
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>()
                ),
            Times.Never
        );
        fixture.DataRepository.Verify(
            repository =>
                repository.Update(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<DataElementUpdateContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        fixture.InstanceMutationRepository.Verify(
            repository =>
                repository.Apply(
                    It.IsAny<Guid>(),
                    It.IsAny<long>(),
                    It.IsAny<InstanceMutationCommit>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    private async Task<ActionResult<DataElement>> CallDataWriteEndpoint(
        DataController testController,
        DataWriteEndpoint endpoint
    ) =>
        endpoint switch
        {
            DataWriteEndpoint.CreateAndUpload => await testController.CreateAndUploadData(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                _dataType,
                CancellationToken.None
            ),
            DataWriteEndpoint.Overwrite => await testController.OverwriteData(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                CancellationToken.None
            ),
            DataWriteEndpoint.Delete => await testController.Delete(
                _instanceOwnerPartyId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                false,
                CancellationToken.None
            ),
            DataWriteEndpoint.UpdateMetadata => await UpdateDataElementMetadata(
                testController,
                _dataType
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint)),
        };

    private async Task<ActionResult<DataElement>> UpdateDataElementMetadata(
        DataController testController,
        string dataType
    )
    {
        Guid instanceGuid = Guid.NewGuid();
        Guid dataElementId = Guid.NewGuid();
        return await testController.Update(
            _instanceOwnerPartyId,
            instanceGuid,
            dataElementId,
            new DataElement
            {
                Id = dataElementId.ToString(),
                InstanceGuid = instanceGuid.ToString(),
                DataType = dataType,
            },
            CancellationToken.None
        );
    }

    private static void VerifyNoContentReadSideEffects(
        Mock<IDataRepository> dataRepositoryMock,
        Mock<IBlobRepository> blobRepositoryMock
    )
    {
        dataRepositoryMock.Verify(
            repository =>
                repository.UpdateReadStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    true,
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        blobRepositoryMock.Verify(
            repository =>
                repository.ReadBlob(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    private static bool VerifyPropertyListInput(
        int expectedPropCount,
        List<string> expectedProperties,
        Dictionary<string, object> propertyList
    )
    {
        if (propertyList.Count != expectedPropCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(propertyList),
                "Property list does not contain expected number of properties"
            );
        }

        foreach (string expectedProp in expectedProperties)
        {
            if (!propertyList.ContainsKey(expectedProp))
            {
                return false;
            }
        }

        if (propertyList.Keys.Except(expectedProperties).Intersect(_forbiddenUpdateProps).Any())
        {
            throw new ArgumentException(
                "Forbidden property attempted updated in dataElement. Check `_forbiddenUpdateProps` for reference",
                nameof(propertyList)
            );
        }

        return true;
    }

    private (
        DataController TestController,
        Mock<IDataRepository> DataRepositoryMock,
        Mock<IBlobRepository> BlobRepositoryMock
    ) GetTestController(
        List<string> expectedPropertiesForPatch,
        bool includeRequestBody = false,
        bool isRead = false,
        string blobVersionId = null,
        bool throwOnUpdate = false,
        bool throwOnCreate = false,
        RepositoryException repositoryExceptionOnUpdate = null,
        bool throwOnWriteBlob = false,
        long blobWriteSize = 123145864564,
        Action<Mock<IDataService>> configureDataService = null,
        string allocatedBlobVersionId = null,
        HeaderDictionary requestHeaders = null,
        bool isHardDeleted = false,
        bool authorized = true,
        bool applicationExists = true,
        Action<Mock<IInstanceEventService>> configureInstanceEventService = null,
        string blobStoragePathOverride = null,
        IOnDemandClient onDemandClient = null,
        Mock<IDataService> dataServiceMock = null,
        Mock<IInstanceMutationRepository> instanceMutationRepositoryMock = null,
        List<string> dataTypeTaskIds = null,
        bool dataTypeAutoDeleteOnProcessEnd = true,
        bool dataTypeWriteAuthorized = true,
        string currentTask = null,
        bool processEnded = false,
        bool dataElementLocked = false
    )
    {
        allocatedBlobVersionId ??= BlobVersionId.Encode(Guid.CreateVersion7());
        requestHeaders ??= [];

        Mock<IDataRepository> dataRepositoryMock = new();
        Mock<IBlobRepository> blobRepositoryMock = new();
        Mock<IInstanceRepository> instanceRepositoryMock = new();
        Mock<IApplicationRepository> applicationRepositoryMock = new();
        Mock<IInstanceEventService> instanceEventServiceMock = new();
        dataServiceMock ??= new();

        // A data type that the user may not write requires "sign", which the PDP denies.
        Mock<IPDP> pdpMock = new Mock<IPDP>().SetupDecisions(question =>
            authorized && question.Action != "sign"
                ? PdpMockExtensions.Permit
                : PdpMockExtensions.Deny
        );

        var updateSetup = dataRepositoryMock.Setup(d =>
            d.Update(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.Is<Dictionary<string, object>>(propertyList =>
                    VerifyPropertyListInput(
                        expectedPropertiesForPatch.Count,
                        expectedPropertiesForPatch,
                        propertyList
                    )
                ),
                It.IsAny<DataElementUpdateContext>(),
                It.IsAny<CancellationToken>()
            )
        );

        if (repositoryExceptionOnUpdate != null)
        {
            updateSetup.ThrowsAsync(repositoryExceptionOnUpdate);
        }
        else if (throwOnUpdate)
        {
            updateSetup.ThrowsAsync(new InvalidOperationException("metadata update failed"));
        }
        else
        {
            updateSetup.ReturnsAsync(new DataElement());
        }

        var readStatusSetup = dataRepositoryMock.Setup(d =>
            d.UpdateReadStatus(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                true,
                It.IsAny<CancellationToken>()
            )
        );

        if (repositoryExceptionOnUpdate != null)
        {
            readStatusSetup.ThrowsAsync(repositoryExceptionOnUpdate);
        }
        else if (throwOnUpdate)
        {
            readStatusSetup.ThrowsAsync(new InvalidOperationException("metadata update failed"));
        }
        else
        {
            readStatusSetup.ReturnsAsync(new DataElement());
        }

        dataRepositoryMock
            .Setup(d =>
                d.CreateBlobVersionId(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(allocatedBlobVersionId);
        dataRepositoryMock
            .Setup(d =>
                d.DeleteBlobVersion(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);

        dataRepositoryMock
            .Setup(d => d.Read(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (Guid instanceGuid, Guid dataElementId, CancellationToken cancellationToken) =>
                {
                    string legacyBlobStoragePath =
                        $"ttd/apps-test/{instanceGuid}/data/{dataElementId}";
                    string blobStoragePath = blobStoragePathOverride
                        ?? (
                            string.IsNullOrEmpty(blobVersionId)
                                ? legacyBlobStoragePath
                                : DataElementHelper.GetVersionedBlobPath(
                                    "ttd/apps-test",
                                    instanceGuid,
                                    blobVersionId
                                )
                        );

                    return new DataElement
                    {
                        Id = dataElementId.ToString(),
                        InstanceGuid = instanceGuid.ToString(),
                        DataType = _dataType,
                        IsRead = isRead,
                        Locked = dataElementLocked,
                        ContentType = "application/octet-stream",
                        BlobStoragePath = blobStoragePath,
                        DeleteStatus = isHardDeleted
                            ? new DeleteStatus { IsHardDeleted = true }
                            : null,
                    }.FromApiModel(blobVersionId);
                }
            );

        dataRepositoryMock
            .Setup(d =>
                d.UpdateFileScanStatus(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<FileScanStatus>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (instanceGuid, dataElementId, fileScanStatus, _) =>
                    new DataElement
                    {
                        Id = dataElementId.ToString(),
                        InstanceGuid = instanceGuid.ToString(),
                        FileScanResult = fileScanStatus.FileScanResult,
                    }
            );

        blobRepositoryMock
            .Setup(d =>
                d.ReadBlob(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes("whatever")));

        var writeBlobSetup = blobRepositoryMock.Setup(d =>
            d.WriteBlob(
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<int?>()
            )
        );

        if (throwOnWriteBlob)
        {
            writeBlobSetup.ThrowsAsync(new InvalidOperationException("blob write failed"));
        }
        else
        {
            writeBlobSetup.ReturnsAsync((blobWriteSize, DateTimeOffset.Now));
        }

        blobRepositoryMock
            .Setup(d => d.DeleteBlob(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()))
            .ReturnsAsync(true);

        instanceRepositoryMock
            .Setup(ir =>
                ir.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (
                    Guid instanceGuid,
                    bool includeDataElements,
                    CancellationToken cancellationToken
                ) =>
                {
                    InstanceInternal instance = CreateInstanceInternal(
                        instanceGuid,
                        includeDataElements
                    );
                    if (currentTask is not null || processEnded)
                    {
                        instance.Process = new ProcessState
                        {
                            CurrentTask = currentTask is null
                                ? null
                                : new ProcessElementInfo { ElementId = currentTask },
                            Ended = processEnded ? DateTime.UtcNow : null,
                        };
                    }

                    return instance;
                }
            );

        applicationRepositoryMock
            .Setup(ar =>
                ar.FindOne(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                applicationExists
                    ? new Application
                    {
                        DataTypes =
                        [
                            new DataType
                            {
                                Id = _dataType,
                                AppLogic = new ApplicationLogic
                                {
                                    AutoDeleteOnProcessEnd = dataTypeAutoDeleteOnProcessEnd,
                                },
                                TaskIds = dataTypeTaskIds,
                                ActionRequiredToWrite = dataTypeWriteAuthorized ? null : "sign",
                            },
                        ],
                    }
                    : null
            );

        instanceEventServiceMock.Setup(ier =>
            ier.DispatchEvent(
                It.IsAny<InstanceEventType>(),
                It.IsAny<InstanceInternal>(),
                It.IsAny<DataElementInternal>()
            )
        );
        configureInstanceEventService?.Invoke(instanceEventServiceMock);

        dataServiceMock.Setup(d =>
            d.StartFileScan(
                It.IsAny<InstanceInternal>(),
                It.IsAny<DataType>(),
                It.IsAny<DataElementInternal>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()
            )
        );
        var uploadSetup = dataServiceMock.Setup(d =>
            d.UploadDataAndCreateDataElement(
                It.IsAny<InstanceInternal>(),
                It.IsAny<Stream>(),
                It.IsAny<DataElementCreateOptions>(),
                It.IsAny<long>(),
                It.IsAny<int?>(),
                null,
                null,
                It.IsAny<CancellationToken>()
            )
        );
        if (throwOnCreate)
        {
            uploadSetup.ThrowsAsync(new InvalidOperationException("metadata create failed"));
        }
        else
        {
            uploadSetup.ReturnsAsync(
                (
                    instanceInternal,
                    stream,
                    options,
                    instanceInternalId,
                    storageAccountNumber,
                    cancellationToken
                ) =>
                {
                    string instanceGuid = instanceInternal.Id.ToString();
                    DataElement dataElement = new()
                    {
                        Id = options.DataElementId.ToString(),
                        InstanceGuid = instanceGuid,
                        DataType = options.DataType,
                        ContentType = options.ContentType,
                        Filename = options.Filename,
                        Created = options.Created,
                        CreatedBy = options.CreatedBy,
                        LastChanged = options.Created,
                        LastChangedBy = options.CreatedBy,
                        Refs = options.Refs,
                        Size = 123145864564,
                        BlobStoragePath = DataElementHelper.GetVersionedBlobPath(
                            instanceInternal.AppId,
                            new Guid(instanceGuid),
                            allocatedBlobVersionId
                        ),
                        FileScanResult = options.FileScanResult,
                        IsRead = options.IsRead,
                    };

                    return (dataElement.FromApiModel(allocatedBlobVersionId), DateTimeOffset.Now);
                }
            );
        }
        configureDataService?.Invoke(dataServiceMock);

        Mock<HttpContext> httpContextMock = new();
        httpContextMock.Setup(c => c.User).Returns(PrincipalUtil.GetPrincipal(200001, 1337));

        Mock<HttpRequest> requestMock = new();
        requestMock.Setup(r => r.Headers).Returns(requestHeaders);
        requestMock.Setup(r => r.Cookies).Returns(Mock.Of<IRequestCookieCollection>());

        if (includeRequestBody)
        {
            requestMock.Setup(r => r.ContentType).Returns("application/pdf");
            requestHeaders["Content-Disposition"] = new StringValues(
                "attachment; filename=\"filename.jpg\"; size=12348"
            );
            requestMock
                .Setup(r => r.Body)
                .Returns(new MemoryStream(Encoding.UTF8.GetBytes("whatever")));
        }

        httpContextMock.Setup(c => c.Request).Returns(requestMock.Object);
        Mock<HttpResponse> responseMock = new();
        responseMock.Setup(r => r.Headers).Returns(new HeaderDictionary());
        httpContextMock.Setup(c => c.Response).Returns(responseMock.Object);

        ControllerContext controllerContext = new ControllerContext
        {
            HttpContext = httpContextMock.Object,
        };

        IOptions<GeneralSettings> generalSettings = Options.Create(
            new GeneralSettings { Hostname = "https://altinn.no/" }
        );
        instanceMutationRepositoryMock ??= new();
        var applySetup = instanceMutationRepositoryMock.Setup(repository =>
            repository.Apply(
                It.IsAny<Guid>(),
                It.IsAny<long>(),
                It.IsAny<InstanceMutationCommit>(),
                It.IsAny<CancellationToken>()
            )
        );
        if (repositoryExceptionOnUpdate != null)
        {
            applySetup.ThrowsAsync(repositoryExceptionOnUpdate);
        }
        else if (throwOnUpdate)
        {
            applySetup.ThrowsAsync(new InvalidOperationException("metadata update failed"));
        }
        else
        {
            applySetup.ReturnsAsync(
                (
                    Guid mutatedInstanceGuid,
                    long _,
                    InstanceMutationCommit mutation,
                    CancellationToken _
                ) =>
                {
                    InstanceInternal snapshot = CreateInstanceInternal(mutatedInstanceGuid, true);
                    foreach (
                        InstanceMutationDataElementUpdate update in mutation.UpdateDataElements
                    )
                    {
                        if (
                            snapshot.Data.All(dataElement => dataElement.Id != update.DataElementId)
                        )
                        {
                            snapshot.Data.Add(
                                new DataElementInternal
                                {
                                    Id = update.DataElementId,
                                    InstanceGuid = mutatedInstanceGuid,
                                    DataType = _dataType,
                                }
                            );
                        }
                    }

                    return new InstanceMutationApplyResult(false, [], snapshot);
                }
            );
        }

        var sut = new DataController(
            dataRepositoryMock.Object,
            blobRepositoryMock.Object,
            instanceRepositoryMock.Object,
            instanceMutationRepositoryMock.Object,
            applicationRepositoryMock.Object,
            dataServiceMock.Object,
            instanceEventServiceMock.Object,
            generalSettings,
            onDemandClient,
            AuthorizationServiceFactory.Create(
                pdpMock,
                instanceRepositoryMock,
                httpContextMock.Object
            )
        )
        {
            ControllerContext = controllerContext,
        };

        return (sut, dataRepositoryMock, blobRepositoryMock);
    }

    private DataElementBlobVersion CreateBlobVersion(
        Guid instanceGuid,
        Guid dataElementId,
        string dataType
    ) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            InstanceGuid = instanceGuid,
            DataElementId = dataElementId,
            AppId = _appId,
            BlobStorageOrg = _org,
            DataType = dataType,
        };

    private BlobVersionReadFixture CreateBlobVersionReadFixture(
        Guid instanceGuid,
        DataElementBlobVersion blobVersion = null
    )
    {
        InstanceInternal instance = CreateInstanceInternal(instanceGuid, false);
        Application application = new()
        {
            Id = _appId,
            Org = _org,
            DataTypes = [new DataType { Id = _dataType }],
        };
        Mock<IDataRepository> dataRepository = new();
        Mock<IBlobRepository> blobRepository = new();
        Mock<IInstanceRepository> instanceRepository = new();
        Mock<IApplicationRepository> applicationRepository = new();
        Mock<IPDP> pdp = new Mock<IPDP>().SetupPermit();

        if (blobVersion is not null)
        {
            string blobVersionId = BlobVersionId.Encode(blobVersion.Id);
            dataRepository
                .Setup(repository =>
                    repository.ReadBlobVersion(
                        instanceGuid,
                        blobVersion.DataElementId,
                        blobVersionId,
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(blobVersion);
        }

        instanceRepository
            .Setup(repository =>
                repository.GetOne(instanceGuid, false, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(instance);
        applicationRepository
            .Setup(repository => repository.FindOne(_appId, _org, It.IsAny<CancellationToken>()))
            .ReturnsAsync(application);
        DefaultHttpContext httpContext = new() { User = CreateOrgPrincipal(_org) };
        DataController sut = new(
            dataRepository.Object,
            blobRepository.Object,
            instanceRepository.Object,
            Mock.Of<IInstanceMutationRepository>(),
            applicationRepository.Object,
            Mock.Of<IDataService>(),
            Mock.Of<IInstanceEventService>(),
            Options.Create(new GeneralSettings { Hostname = "https://altinn.no/" }),
            null,
            AuthorizationServiceFactory.Create(pdp, instanceRepository, httpContext)
        )
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };

        return new BlobVersionReadFixture(
            sut,
            httpContext,
            application,
            dataRepository,
            blobRepository,
            pdp
        );
    }

    private sealed record BlobVersionReadFixture(
        DataController Sut,
        DefaultHttpContext HttpContext,
        Application Application,
        Mock<IDataRepository> DataRepository,
        Mock<IBlobRepository> BlobRepository,
        Mock<IPDP> Pdp
    );

    private ImmediateDeleteFixture CreateImmediateDeleteFixture()
    {
        const int instanceOwnerPartyId = 555;
        Guid instanceGuid = Guid.NewGuid();
        Guid dataElementId = Guid.NewGuid();
        DataElement dataElement = new()
        {
            Id = dataElementId.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = _dataType,
            LastChangedBy = "previous-user",
        };
        DataElementInternal dataElementInternal = dataElement.FromApiModel();
        Instance instance = new()
        {
            Id = $"{instanceOwnerPartyId}/{instanceGuid}",
            InstanceOwner = new InstanceOwner { PartyId = instanceOwnerPartyId.ToString() },
            Org = _org,
            AppId = _appId,
            Data = [dataElement],
        };
        InstanceInternal instanceInternal = InstanceInternalTestFactory.Create(
            instance,
            [dataElementInternal],
            InternalId: 123L,
            versions: new StorageVersions(5, 3)
        );

        Mock<IDataRepository> dataRepositoryMock = new();
        Mock<IBlobRepository> blobRepositoryMock = new();
        Mock<IInstanceRepository> instanceRepositoryMock = new();
        Mock<IInstanceMutationRepository> mutationRepositoryMock = new();
        Mock<IApplicationRepository> applicationRepositoryMock = new();
        Mock<IDataService> dataServiceMock = new();
        Mock<IInstanceEventService> instanceEventServiceMock = new();
        dataRepositoryMock
            .Setup(repository =>
                repository.Read(instanceGuid, dataElementId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(dataElementInternal);
        instanceRepositoryMock
            .Setup(repository =>
                repository.GetOne(instanceGuid, false, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(instanceInternal);
        applicationRepositoryMock
            .Setup(repository => repository.FindOne(_appId, _org, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new Application
                {
                    Id = _appId,
                    Org = _org,
                    StorageAccountNumber = 7,
                    DataTypes =
                    [
                        new DataType
                        {
                            Id = _dataType,
                            AppLogic = new ApplicationLogic { AutoDeleteOnProcessEnd = true },
                        },
                    ],
                }
            );

        DefaultHttpContext httpContext = new()
        {
            User = PrincipalUtil.GetPrincipal(200001, instanceOwnerPartyId),
        };
        DataController sut = new(
            dataRepositoryMock.Object,
            blobRepositoryMock.Object,
            instanceRepositoryMock.Object,
            mutationRepositoryMock.Object,
            applicationRepositoryMock.Object,
            dataServiceMock.Object,
            instanceEventServiceMock.Object,
            Options.Create(new GeneralSettings { Hostname = "https://altinn.no/" }),
            null,
            AuthorizationServiceFactory.Create(
                new Mock<IPDP>().SetupPermit(),
                instanceRepositoryMock,
                httpContext
            )
        )
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };

        InstanceEvent deletedEvent = new()
        {
            EventType = InstanceEventType.Deleted.ToString(),
            DataId = dataElementId.ToString(),
        };
        ImmediateDeleteFixture fixture = new(
            sut,
            httpContext,
            instanceOwnerPartyId,
            instanceGuid,
            123L,
            dataElementId,
            instanceInternal,
            instance,
            dataElement,
            dataElementInternal,
            dataRepositoryMock,
            instanceRepositoryMock,
            mutationRepositoryMock,
            dataServiceMock,
            instanceEventServiceMock,
            deletedEvent
        );
        instanceEventServiceMock
            .Setup(service =>
                service.BuildInstanceEvent(
                    InstanceEventType.Deleted,
                    instanceInternal,
                    dataElementInternal
                )
            )
            .Callback(() => fixture.OnBuildDeletedEvent())
            .Returns(deletedEvent);
        return fixture;
    }

    private sealed class ImmediateDeleteFixture(
        DataController sut,
        DefaultHttpContext httpContext,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        long instanceInternalId,
        Guid dataElementId,
        InstanceInternal instanceInternal,
        Instance instance,
        DataElement dataElement,
        DataElementInternal dataElementInternal,
        Mock<IDataRepository> dataRepository,
        Mock<IInstanceRepository> instanceRepository,
        Mock<IInstanceMutationRepository> mutationRepository,
        Mock<IDataService> dataService,
        Mock<IInstanceEventService> instanceEventService,
        InstanceEvent deletedEvent
    )
    {
        public DataController Sut { get; } = sut;

        public DefaultHttpContext HttpContext { get; } = httpContext;

        public int InstanceOwnerPartyId { get; } = instanceOwnerPartyId;

        public Guid InstanceGuid { get; } = instanceGuid;

        public long InstanceInternalId { get; } = instanceInternalId;

        public Guid DataElementId { get; } = dataElementId;

        public InstanceInternal InstanceInternal { get; } = instanceInternal;

        public Instance Instance { get; } = instance;

        public DataElement DataElement { get; } = dataElement;

        public DataElementInternal DataElementInternal { get; } = dataElementInternal;

        public Mock<IDataRepository> DataRepository { get; } = dataRepository;

        public Mock<IInstanceRepository> InstanceRepository { get; } = instanceRepository;

        public Mock<IInstanceMutationRepository> MutationRepository { get; } = mutationRepository;

        public Mock<IDataService> DataService { get; } = dataService;

        public Mock<IInstanceEventService> InstanceEventService { get; } = instanceEventService;

        public InstanceEvent DeletedEvent { get; } = deletedEvent;

        public Action OnBuildDeletedEvent { get; set; } = () => { };
    }

    private InstanceInternal CreateInstanceInternal(Guid instanceGuid, bool includeDataElements)
    {
        Instance instance = new()
        {
            Id = $"555/{instanceGuid}",
            InstanceOwner = new InstanceOwner { PartyId = "555" },
            Org = _org,
            AppId = _appId,
            Data = includeDataElements ? GetDataElements(instanceGuid) : null,
        };

        List<DataElementInternal> dataElements = instance
            .Data?.Select(dataElement => dataElement.FromApiModel())
            .ToList()
            ?? [];

        return InstanceInternalTestFactory.Create(instance, dataElements, InternalId: 123L);
    }

    private static List<DataElement> GetDataElements(Guid instanceGuid)
    {
        List<DataElement> dataElements = [];
        string dataElementsPath = GetDataElementsPath();

        string[] dataElementPaths = Directory.GetFiles(dataElementsPath);
        foreach (string elementPath in dataElementPaths)
        {
            string content = File.ReadAllText(elementPath);
            DataElement dataElement = JsonSerializer.Deserialize<DataElement>(content, _options);
            if (dataElement.InstanceGuid == instanceGuid.ToString())
            {
                dataElements.Add(dataElement);
            }
        }

        return dataElements;
    }

    private static string GetDataElementsPath()
    {
        string unitTestFolder = Path.GetDirectoryName(
            new Uri(typeof(DataControllerUnitTests).Assembly.Location).LocalPath
        );
        return Path.Combine(
            unitTestFolder,
            "..",
            "..",
            "..",
            "data",
            "postgresdata",
            "dataelements"
        );
    }
}
