#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Controllers;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.UnitTest.Mocks;
using Altinn.Platform.Storage.UnitTest.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.TestingControllers;

public class DataLockControllerUnitTests
{
    private static readonly List<string> _forbiddenUpdateProps = new List<string>()
    {
        "/created",
        "/createdBy",
        "/id",
        "/instanceGuid",
        "/blobStoragePath",
        "/dataType",
        "/contentType",
        "/filename",
        "/lastChangedBy",
        "/lastChanged",
        "/refs",
        "/size",
        "/fileScanResult",
        "/tags",
        "/deleteStatus",
    };

    private readonly string _org = "ttd";
    private readonly string _appId = "ttd/apps-test";

    [Fact]
    public async Task Lock_does_not_perform_lock_when_data_on_instance_marked_as_locked()
    {
        // Arrange
        List<string> expectedPropertiesForPatch = new() { "/locked" };
        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        (
            DataLockController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IInstanceRepository> instanceRepoMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            dataElementId,
            authorized: true,
            dataLocked: true
        );

        // Act
        var result = await testController.Lock(
            12345,
            instanceGuid,
            dataElementId,
            CancellationToken.None
        );

        // Assert
        Assert.IsType<OkObjectResult>(result.Result);
        instanceRepoMock.Verify(
            i => i.GetOne(instanceGuid, true, CancellationToken.None),
            Times.Once
        );
        instanceRepoMock.VerifyNoOtherCalls();
        dataRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Lock_DataElementNotFoundInRepository_ReturnsDataElementNotFoundProblem()
    {
        // Arrange
        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        List<string> expectedPropertiesForPatch = new() { "/locked" };
        (
            DataLockController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IInstanceRepository> instanceRepoMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            dataElementId,
            true,
            new DataElementNotFoundException("Data element was not found.")
        );

        // Act
        var result = await testController.Lock(
            12345,
            instanceGuid,
            dataElementId,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("data_element_not_found", problem.Type);
        Assert.Equal("Data element was not found.", problem.Detail);
        instanceRepoMock.Verify(
            i => i.GetOne(instanceGuid, true, CancellationToken.None),
            Times.Once
        );
        instanceRepoMock.VerifyNoOtherCalls();
        dataRepositoryMock.Verify(
            d =>
                d.UpdateLockStatus(
                    instanceGuid,
                    dataElementId,
                    true,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        dataRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Lock_returns_NotFound_if_Instance_not_found()
    {
        // Arrange
        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        List<string> expectedPropertiesForPatch = new() { "/locked" };
        (
            DataLockController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IInstanceRepository> instanceRepoMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            dataElementId,
            true,
            new RepositoryException("NotFound", System.Net.HttpStatusCode.NotFound),
            false
        );

        // Act
        var result = await testController.Lock(
            12345,
            instanceGuid,
            dataElementId,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("instance_not_found", problem.Type);
        Assert.Equal($"Unable to find any instance with id: {instanceGuid}.", problem.Detail);
        instanceRepoMock.Verify(
            i => i.GetOne(instanceGuid, true, CancellationToken.None),
            Times.Once
        );
        instanceRepoMock.VerifyNoOtherCalls();
        dataRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnLock_patches_locked_property()
    {
        // Arrange
        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        List<string> expectedPropertiesForPatch = new() { "/locked" };
        (
            DataLockController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IInstanceRepository> instanceRepoMock
        ) = GetTestController(expectedPropertiesForPatch, dataElementId, true);

        // Act
        var result = await testController.Unlock(
            12345,
            instanceGuid,
            dataElementId,
            CancellationToken.None
        );

        // Assert
        Assert.IsType<OkObjectResult>(result.Result);
        dataRepositoryMock.Verify(
            d =>
                d.UpdateLockStatus(
                    instanceGuid,
                    dataElementId,
                    false,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        dataRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnLock_DataElementNotFoundInRepository_ReturnsDataElementNotFoundProblem()
    {
        // Arrange
        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        List<string> expectedPropertiesForPatch = new() { "/locked" };
        (
            DataLockController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IInstanceRepository> instanceRepoMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            dataElementId,
            true,
            new DataElementNotFoundException("Data element was not found.")
        );

        // Act
        var result = await testController.Unlock(
            12345,
            instanceGuid,
            dataElementId,
            CancellationToken.None
        );

        // Assert
        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("data_element_not_found", problem.Type);
        Assert.Equal("Data element was not found.", problem.Detail);
    }

    [Fact]
    public async Task UnLock_returns_Forbidden_if_unauthorized()
    {
        // Arrange
        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        List<string> expectedPropertiesForPatch = new() { "/locked" };
        (
            DataLockController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IInstanceRepository> instanceRepoMock
        ) = GetTestController(expectedPropertiesForPatch, dataElementId, false);

        // Act
        var result = await testController.Unlock(
            12345,
            instanceGuid,
            dataElementId,
            CancellationToken.None
        );

        // Assert
        await ProblemAsserts.AssertProblemAsync(result.Result, StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task UnLock_returns_Forbidden_if_Instance_not_found()
    {
        // Arrange
        var instanceGuid = Guid.NewGuid();
        var dataElementId = Guid.NewGuid();
        List<string> expectedPropertiesForPatch = new() { "/locked" };
        (
            DataLockController testController,
            Mock<IDataRepository> dataRepositoryMock,
            Mock<IInstanceRepository> instanceRepoMock
        ) = GetTestController(
            expectedPropertiesForPatch,
            dataElementId,
            true,
            new RepositoryException("NotFound", System.Net.HttpStatusCode.NotFound),
            false
        );

        // Act
        var result = await testController.Unlock(
            12345,
            instanceGuid,
            dataElementId,
            CancellationToken.None
        );

        // Assert
        await ProblemAsserts.AssertProblemAsync(result.Result, StatusCodes.Status403Forbidden);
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

        if (propertyList.Keys.Intersect(_forbiddenUpdateProps).Any())
        {
            throw new ArgumentException(
                "Forbidden property attempted updated in dataElement. Check `_forbiddenUpdateProps` for reference",
                nameof(propertyList)
            );
        }

        return true;
    }

    private (
        DataLockController TestController,
        Mock<IDataRepository> DataRepositoryMock,
        Mock<IInstanceRepository> InstanceRepositoryMock
    ) GetTestController(
        List<string> expectedPropertiesForPatch,
        Guid dataGuid,
        bool authorized,
        RepositoryException exception = null,
        bool instanceFound = true,
        bool dataLocked = false
    )
    {
        Mock<IDataRepository> dataRepositoryMock = new();
        Mock<IInstanceRepository> instanceRepositoryMock = new();
        Mock<IPDP> pdpMock = new();
        Mock<IProcessAuthorizer> processAuthorizerMock = new();
        HttpContext httpContext = new DefaultHttpContext
        {
            User = PrincipalUtil.GetPrincipal(200001, 1337),
        };

        if (exception == null)
        {
            dataRepositoryMock
                .Setup(d =>
                    d.UpdateLockStatus(
                        It.IsAny<Guid>(),
                        It.Is<Guid>(g => g == dataGuid),
                        It.IsAny<bool>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(new DataElement { Id = dataGuid.ToString() });
        }
        else
        {
            dataRepositoryMock
                .Setup(d =>
                    d.UpdateLockStatus(
                        It.IsAny<Guid>(),
                        It.Is<Guid>(g => g == dataGuid),
                        It.IsAny<bool>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ThrowsAsync(exception);
        }

        pdpMock.SetupPermit(authorized);
        processAuthorizerMock
            .Setup(a => a.AuthorizeDataElementLock(It.IsAny<InstanceInternal>()))
            .ReturnsAuthorization(authorized);
        if (instanceFound)
        {
            instanceRepositoryMock
                .Setup(ir => ir.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), CancellationToken.None))
                .ReturnsAsync(
                    (
                        Guid instanceGuid,
                        bool includeDataElements,
                        CancellationToken cancellationToken
                    ) =>
                    {
                        Instance instance = new()
                        {
                            Id = $"555/{instanceGuid}",
                            InstanceOwner = new() { PartyId = "555" },
                            Process = new() { CurrentTask = new() { ElementId = "Task_1" } },
                            Data = !includeDataElements
                                ? null
                                : new()
                                {
                                    new() { Id = dataGuid.ToString(), Locked = dataLocked },
                                },
                            Org = _org,
                            AppId = _appId,
                        };
                        List<DataElementInternal> dataElements = instance
                            .Data?.Select(dataElement => dataElement.FromApiModel())
                            .ToList()
                            ?? [];

                        return InstanceInternalTestFactory.Create(
                            instance,
                            dataElements,
                            InternalId: 0
                        );
                    }
                );
        }
        else
        {
            instanceRepositoryMock
                .Setup(ir =>
                    ir.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
                )
                .ReturnsAsync((InstanceInternal)null);
        }

        ControllerContext controllerContext = new() { HttpContext = httpContext };

        var sut = new DataLockController(
            instanceRepositoryMock.Object,
            dataRepositoryMock.Object,
            AuthorizationServiceFactory.Create(pdpMock, instanceRepositoryMock, httpContext),
            processAuthorizerMock.Object
        )
        {
            ControllerContext = controllerContext,
        };

        return (sut, dataRepositoryMock, instanceRepositoryMock);
    }
}
