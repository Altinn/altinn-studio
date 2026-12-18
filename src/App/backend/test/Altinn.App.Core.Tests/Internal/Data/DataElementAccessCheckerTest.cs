using System.Security.Claims;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Data;

public class DataElementAccessCheckerTest
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task GetReaderProblem_HandlesEmptyRequiredAction(string? actionRequiredToRead)
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        var dataElement = fixture.Data.DataElementA;
        dataType.ActionRequiredToRead = actionRequiredToRead;

        // Act
        var result1 = await fixture.DataElementAccessChecker.GetReaderProblem(instance, dataType);
        var result2 = await fixture.DataElementAccessChecker.GetReaderProblem(instance, dataElement);
        var canRead = await fixture.DataElementAccessChecker.CanRead(instance, dataType);

        // Assert
        Assert.Null(result1);
        Assert.Null(result2);
        Assert.True(canRead);
    }

    [Fact]
    public async Task GetReaderProblem_HandlesAuthorizedScenario()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        var dataElement = fixture.Data.DataElementA;
        dataType.ActionRequiredToRead = "specificAuthorizedAction";

        fixture
            .Mocks.AuthorizationServiceMock.Setup(x =>
                x.AuthorizeAction(
                    It.IsAny<AppIdentifier>(),
                    It.IsAny<InstanceIdentifier>(),
                    It.IsAny<ClaimsPrincipal>(),
                    "specificAuthorizedAction",
                    It.IsAny<string>()
                )
            )
            .ReturnsAsync(true);

        // Act
        var result1 = await fixture.DataElementAccessChecker.GetReaderProblem(instance, dataType);
        var result2 = await fixture.DataElementAccessChecker.GetReaderProblem(instance, dataElement);
        var canRead = await fixture.DataElementAccessChecker.CanRead(instance, dataType);

        // Assert
        Assert.Null(result1);
        Assert.Null(result2);
        Assert.True(canRead);
    }

    [Fact]
    public async Task GetReaderProblem_HandlesUnauthorizedScenario()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        var dataElement = fixture.Data.DataElementA;
        dataType.ActionRequiredToRead = "specificAuthorizedAction";

        // Act
        var result1 = await fixture.DataElementAccessChecker.GetReaderProblem(instance, dataType);
        var result2 = await fixture.DataElementAccessChecker.GetReaderProblem(instance, dataElement);
        var canRead = await fixture.DataElementAccessChecker.CanRead(instance, dataType);

        // Assert
        Assert.NotNull(result1);
        Assert.NotNull(result2);
        Assert.False(canRead);

        Assert.Equal(result1.Status, result2.Status);
        Assert.Equal(result1.Detail, result2.Detail);
        Assert.Equal(StatusCodes.Status403Forbidden, result1.Status!.Value);
        Assert.Contains("Access denied", result1.Detail);
    }

    [Fact]
    public async Task RequiredActions_InACallback_AreAllowedWithoutAskingAuthorization()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        instance.Org = TestAuthentication.DefaultOrg;
        var dataType = fixture.Data.DataTypeA;
        dataType.ActionRequiredToRead = "read-sensitive";
        dataType.ActionRequiredToWrite = "write-sensitive";
        fixture
            .Mocks.HttpContextAccessorMock.Setup(x => x.HttpContext)
            .Returns(
                new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(WorkflowCallbackAuthentication.Scheme)),
                }
            );
        fixture
            .Mocks.AuthenticationContextMock.Setup(x => x.Current)
            .Returns(TestAuthentication.GetAppAuthentication());

        // Act
        var canRead = await fixture.DataElementAccessChecker.CanRead(instance, dataType);
        var canUpdate = await fixture.DataElementAccessChecker.CanUpdate(instance, dataType);

        // Assert
        Assert.True(canRead);
        Assert.True(canUpdate);
        fixture.Mocks.AuthorizationServiceMock.Verify(
            x =>
                x.AuthorizeAction(
                    It.IsAny<AppIdentifier>(),
                    It.IsAny<InstanceIdentifier>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<string>(),
                    It.IsAny<string>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task RequiredActions_TheOwningServiceOwnerThroughTheApi_IsAskedForAuthorization()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        instance.Org = TestAuthentication.DefaultOrg;
        var dataType = fixture.Data.DataTypeA;
        dataType.ActionRequiredToRead = "read-sensitive";
        dataType.ActionRequiredToWrite = "write-sensitive";
        fixture
            .Mocks.HttpContextAccessorMock.Setup(x => x.HttpContext)
            .Returns(
                new DefaultHttpContext
                {
                    User = TestAuthentication.GetServiceOwnerPrincipal(org: TestAuthentication.DefaultOrg),
                }
            );
        fixture
            .Mocks.AuthenticationContextMock.Setup(x => x.Current)
            .Returns(TestAuthentication.GetServiceOwnerAuthentication(org: TestAuthentication.DefaultOrg));

        // Act
        var canRead = await fixture.DataElementAccessChecker.CanRead(instance, dataType);
        var canUpdate = await fixture.DataElementAccessChecker.CanUpdate(instance, dataType);

        // Assert
        Assert.False(canRead);
        Assert.False(canUpdate);
        fixture.Mocks.AuthorizationServiceMock.Verify(
            x =>
                x.AuthorizeAction(
                    It.IsAny<AppIdentifier>(),
                    It.IsAny<InstanceIdentifier>(),
                    It.IsAny<ClaimsPrincipal>(),
                    "read-sensitive",
                    It.IsAny<string>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Mutators_HandleEmptyRequiredAction(string? actionRequiredToRead)
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        dataType.ActionRequiredToRead = actionRequiredToRead;

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType);
        var updateResult = await fixture.DataElementAccessChecker.GetUpdateProblem(instance, dataType);
        var deleteResult = await fixture.DataElementAccessChecker.GetDeleteProblem(instance, dataType, Guid.Empty);
        var canCreate = await fixture.DataElementAccessChecker.CanCreate(instance, dataType);
        var canUpdate = await fixture.DataElementAccessChecker.CanUpdate(instance, dataType);
        var canDelete = await fixture.DataElementAccessChecker.CanDelete(instance, dataType, Guid.Empty);

        // Assert
        Assert.Null(createResult);
        Assert.Null(updateResult);
        Assert.Null(deleteResult);
        Assert.True(canCreate);
        Assert.True(canUpdate);
        Assert.True(canDelete);
    }

    [Fact]
    public async Task Mutators_EnforceActiveInstance()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        instance.Status = new InstanceStatus { IsArchived = true, Archived = DateTime.Now };
        instance.Process = new ProcessState { Status = ProcessStatus.Processing };

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType);
        var updateResult = await fixture.DataElementAccessChecker.GetUpdateProblem(instance, dataType);
        var deleteResult = await fixture.DataElementAccessChecker.GetDeleteProblem(instance, dataType, Guid.Empty);
        var canCreate = await fixture.DataElementAccessChecker.CanCreate(instance, dataType);
        var canUpdate = await fixture.DataElementAccessChecker.CanUpdate(instance, dataType);
        var canDelete = await fixture.DataElementAccessChecker.CanDelete(instance, dataType, Guid.Empty);

        // Assert
        Assert.NotNull(createResult);
        Assert.NotNull(updateResult);
        Assert.NotNull(deleteResult);

        Assert.Equal(createResult.Status, updateResult.Status);
        Assert.Equal(createResult.Status, deleteResult.Status);
        Assert.Equal(StatusCodes.Status409Conflict, createResult.Status!.Value);
        Assert.Contains("archived or deleted instance", createResult.Detail);

        Assert.False(canCreate);
        Assert.False(canUpdate);
        Assert.False(canDelete);
    }

    [Theory]
    [InlineData(ProcessStatus.Processing)]
    public async Task Mutators_BlockNonIdleProcessStatusWithOneProblemContract(ProcessStatus processStatus)
    {
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        instance.Process = new ProcessState { Status = processStatus };

        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType);
        var updateResult = await fixture.DataElementAccessChecker.GetUpdateProblem(instance, dataType);
        var deleteResult = await fixture.DataElementAccessChecker.GetDeleteProblem(instance, dataType, Guid.Empty);

        foreach (var problem in new[] { createResult, updateResult, deleteResult })
        {
            Assert.NotNull(problem);
            Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
            Assert.Equal(ProcessStatusHelper.MutationBlockedProblemType, problem.Type);
            Assert.Equal(processStatus, problem.Extensions["processStatus"]);
        }
    }

    [Theory]
    [InlineData("invalidOrg", false, ExpectedTestOutcome.Failure)]
    [InlineData("invalidOrg", true, ExpectedTestOutcome.Failure)]
    [InlineData("validOrg", false, ExpectedTestOutcome.Success)]
    [InlineData("validOrg", true, ExpectedTestOutcome.Success)]
    public async Task Mutators_EnforceAllowedContributors(
        string authOrg,
        bool sendAuthArg,
        ExpectedTestOutcome expectedOutcome
    )
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        var authentication = TestAuthentication.GetServiceOwnerAuthentication(org: authOrg);
        var authArg = sendAuthArg ? authentication : null;

        dataType.AllowedContributors = ["org:validOrg"];
        if (expectedOutcome == ExpectedTestOutcome.Failure)
        {
            instance.Process = new ProcessState { Status = ProcessStatus.Processing };
        }
        fixture.Mocks.AuthenticationContextMock.Setup(x => x.Current).Returns(authentication);

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType, authArg);
        var updateResult = await fixture.DataElementAccessChecker.GetUpdateProblem(instance, dataType, authArg);
        var deleteResult = await fixture.DataElementAccessChecker.GetDeleteProblem(
            instance,
            dataType,
            Guid.Empty,
            authArg
        );
        var canCreate = await fixture.DataElementAccessChecker.CanCreate(instance, dataType, authArg);
        var canUpdate = await fixture.DataElementAccessChecker.CanUpdate(instance, dataType, authArg);
        var canDelete = await fixture.DataElementAccessChecker.CanDelete(instance, dataType, Guid.Empty, authArg);

        // Assert
        if (expectedOutcome == ExpectedTestOutcome.Success)
        {
            Assert.True(canCreate);
            Assert.True(canUpdate);
            Assert.True(canDelete);
            Assert.Null(createResult);
            Assert.Null(updateResult);
            Assert.Null(deleteResult);
        }
        else
        {
            Assert.False(canCreate);
            Assert.False(canUpdate);
            Assert.False(canDelete);
            Assert.NotNull(createResult);
            Assert.NotNull(updateResult);
            Assert.NotNull(deleteResult);

            Assert.Equal(createResult.Status, updateResult.Status);
            Assert.Equal(createResult.Status, deleteResult.Status);
            Assert.Equal("Forbidden", createResult.Title); // Doesn't have status code for some reason
            Assert.Contains("not a valid contributor", createResult.Detail);
        }
    }

    [Fact]
    public async Task GetCreateProblem_VerifiesMaxCount()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;

        dataType.MaxCount = 1;

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType);
        var canCreate = await fixture.DataElementAccessChecker.CanCreate(instance, dataType);

        // Assert
        Assert.NotNull(createResult);

        Assert.Equal(StatusCodes.Status409Conflict, createResult.Status!.Value);
        Assert.Equal("Max Count Exceeded", createResult.Title);

        Assert.False(canCreate);
    }

    [Fact]
    public async Task GetCreateProblem_VerifiesMaxSize()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;

        dataType.MaxSize = 1; // 1 MB
        long contentLength = 2 * 1024 * 1024; // 2 MB

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(
            instance,
            dataType,
            contentLength: contentLength // 2 MB
        );
        var canCreate = await fixture.DataElementAccessChecker.CanCreate(
            instance,
            dataType,
            contentLength: contentLength
        );

        // Assert
        Assert.NotNull(createResult);

        Assert.Equal(StatusCodes.Status400BadRequest, createResult.Status!.Value);
        Assert.Equal("Max Size Exceeded", createResult.Title);

        Assert.False(canCreate);
    }

    [Fact]
    public async Task GetCreateProblem_EnforcesDisallowUserCreate()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        var authentication = TestAuthentication.GetUserAuthentication();

        dataType.AppLogic = new ApplicationLogic { DisallowUserCreate = true };

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType, authentication);
        var canCreate = await fixture.DataElementAccessChecker.CanCreate(instance, dataType, authentication);

        // Assert
        Assert.NotNull(createResult);

        Assert.Equal(StatusCodes.Status400BadRequest, createResult.Status!.Value);
        Assert.Equal("User Create Disallowed", createResult.Title);

        Assert.False(canCreate);
    }

    [Fact]
    public async Task GetDeleteProblem_EnforcesDisallowUserDelete()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        var authentication = TestAuthentication.GetUserAuthentication();

        dataType.AppLogic = new ApplicationLogic { DisallowUserDelete = true };

        // Act
        var deleteResult = await fixture.DataElementAccessChecker.GetDeleteProblem(
            instance,
            dataType,
            Guid.Empty,
            authentication
        );
        var canDelete = await fixture.DataElementAccessChecker.CanDelete(
            instance,
            dataType,
            Guid.Empty,
            authentication
        );

        // Assert
        Assert.NotNull(deleteResult);

        Assert.Equal(StatusCodes.Status400BadRequest, deleteResult.Status!.Value);
        Assert.Equal("User Delete Disallowed", deleteResult.Title);

        Assert.False(canDelete);
    }

    [Theory]
    [InlineData(null, "Task_1", null)]
    [InlineData(null, null, null)]
    [InlineData(new string[0], "Task_2", null)]
    [InlineData(new[] { "Task_1" }, "Task_1", null)]
    [InlineData(new[] { "Task_1" }, "Task_2", "Task_1")]
    [InlineData(new[] { "Task_1" }, null, "Task_1")]
    [InlineData(new[] { "Task_1" }, "task_1", "Task_1")]
    [InlineData(new[] { "Task_1", "Task_2" }, "Task_2", null)]
    [InlineData(new[] { "Task_1", "Task_2" }, "Task_3", "Task_1, Task_2")]
    [InlineData(new[] { "Task_1", "Task_2" }, null, "Task_1, Task_2")]
    public async Task Mutators_AreAllowedOnlyInTheTasksTheDataTypeBelongsTo(
        string[]? taskIds,
        string? currentTaskId,
        string? expectedTasksInProblem
    )
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;
        dataType.TaskIds = taskIds?.ToList();
        instance.Process = new ProcessState
        {
            CurrentTask = currentTaskId is null ? null : new ProcessElementInfo { ElementId = currentTaskId },
        };

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType);
        var updateResult = await fixture.DataElementAccessChecker.GetUpdateProblem(instance, dataType);
        var deleteResult = await fixture.DataElementAccessChecker.GetDeleteProblem(instance, dataType, Guid.Empty);

        // Assert
        if (expectedTasksInProblem is null)
        {
            Assert.Null(createResult);
            Assert.Null(updateResult);
            Assert.Null(deleteResult);
            return;
        }

        string currentTask = currentTaskId is null ? "no current task" : $"current task {currentTaskId}";
        foreach (var problem in new[] { createResult, updateResult, deleteResult })
        {
            Assert.NotNull(problem);
            Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
            Assert.Equal(
                $"Data element of type {dataType.Id} can only be modified in {expectedTasksInProblem} ({currentTask})",
                problem.Detail
            );
        }
    }

    [Fact]
    public async Task Mutators_BlockPdfDataType()
    {
        // Arrange
        var fixture = Fixture.Create();
        var instance = fixture.Data.DefaultInstance;
        var dataType = fixture.Data.DataTypeA;

        dataType.Id = PdfService.PdfElementType;

        // Act
        var createResult = await fixture.DataElementAccessChecker.GetCreateProblem(instance, dataType);
        var updateResult = await fixture.DataElementAccessChecker.GetUpdateProblem(instance, dataType);
        var deleteResult = await fixture.DataElementAccessChecker.GetDeleteProblem(instance, dataType, Guid.Empty);
        var canCreate = await fixture.DataElementAccessChecker.CanCreate(instance, dataType);
        var canUpdate = await fixture.DataElementAccessChecker.CanUpdate(instance, dataType);
        var canDelete = await fixture.DataElementAccessChecker.CanDelete(instance, dataType, Guid.Empty);

        // Assert
        Assert.NotNull(createResult);
        Assert.NotNull(updateResult);
        Assert.NotNull(deleteResult);

        Assert.Equal(StatusCodes.Status403Forbidden, createResult.Status!.Value);
        Assert.Equal(StatusCodes.Status403Forbidden, updateResult.Status!.Value);
        Assert.Equal(StatusCodes.Status403Forbidden, deleteResult.Status!.Value);
        Assert.Contains("cannot be modified", createResult.Detail);

        Assert.False(canCreate);
        Assert.False(canUpdate);
        Assert.False(canDelete);
    }

    private sealed record Fixture
    {
        public required DataElementAccessChecker DataElementAccessChecker { get; init; }
        public required FixtureMocks Mocks { get; init; }
        public required FixtureData Data { get; init; }

        public static Fixture Create()
        {
            var data = new FixtureData();
            var mocks = new FixtureMocks();

            mocks.AppMetadataMock.Setup(x => x.ApplicationMetadata).Returns(data.AppMetadata);
            mocks.HttpContextAccessorMock.Setup(x => x.HttpContext).Returns(new DefaultHttpContext());
            mocks.AuthenticationContextMock.Setup(x => x.Current).Returns((Authenticated)null!);
            mocks
                .AuthorizationServiceMock.Setup(x =>
                    x.AuthorizeAction(
                        It.IsAny<AppIdentifier>(),
                        It.IsAny<InstanceIdentifier>(),
                        It.IsAny<ClaimsPrincipal>(),
                        It.IsAny<string>(),
                        It.IsAny<string>()
                    )
                )
                .ReturnsAsync(false);

            return new Fixture
            {
                Mocks = mocks,
                Data = data,
                DataElementAccessChecker = new DataElementAccessChecker(
                    mocks.AuthorizationServiceMock.Object,
                    mocks.HttpContextAccessorMock.Object,
                    mocks.AuthenticationContextMock.Object,
                    mocks.AppMetadataMock.Object
                ),
            };
        }

        public sealed record FixtureMocks
        {
            public Mock<IAuthorizationService> AuthorizationServiceMock { get; init; } = new(MockBehavior.Strict);
            public Mock<IHttpContextAccessor> HttpContextAccessorMock { get; init; } = new(MockBehavior.Strict);
            public Mock<IAuthenticationContext> AuthenticationContextMock { get; init; } = new(MockBehavior.Strict);
            public Mock<IAppMetadata> AppMetadataMock { get; init; } = new(MockBehavior.Strict);
        }

        public sealed record FixtureData
        {
            public Instance DefaultInstance { get; }
            public DataType DataTypeA { get; }
            public DataType DataTypeB { get; }
            public DataElement DataElementA { get; }
            public DataElement DataElementB { get; }
            public ApplicationMetadata AppMetadata { get; }

            public FixtureData()
            {
                DataTypeA = new DataType { Id = "test-a" };
                DataTypeB = new DataType { Id = "test-b" };
                DataElementA = new DataElement { Id = "498a4be1-b72c-4895-8023-498b437c00e7", DataType = DataTypeA.Id };
                DataElementB = new DataElement { Id = "2bd70b0c-57ee-4e4c-b75f-8ca4b5acd8be", DataType = DataTypeB.Id };
                AppMetadata = new ApplicationMetadata("app/org") { DataTypes = [DataTypeA, DataTypeB] };

                DefaultInstance = new Instance
                {
                    AppId = "app/org",
                    Id = "501337/b5eb6c95-e79a-4e21-93ca-7acd810f7e41",
                    Data = [DataElementA, DataElementB],
                };
            }
        }
    }

    public enum ExpectedTestOutcome
    {
        Failure,
        Success,
    }
}
