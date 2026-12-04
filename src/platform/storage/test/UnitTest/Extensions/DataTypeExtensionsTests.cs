#nullable disable

using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.UnitTest.Mocks;
using Altinn.Platform.Storage.UnitTest.Utils;
using AltinnCore.Authentication.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.Extensions;

public class DataTypeExtensionsTests
{
    private const string AppOrg = "ttd";
    private const int InstanceOwnerPartyId = 1337;
    private const string RequiredAction = "read-sensitive";

    [Theory]
    [InlineData(null, "Task_1")]
    [InlineData(new string[0], "Task_1")]
    [InlineData(new string[0], null)]
    [InlineData(new[] { "Task_1", "Task_2" }, "Task_1")]
    [InlineData(new[] { "Task_1", "Task_2" }, "Task_2")]
    public void GetTaskBindingConflict_UnboundOrInItsTasks_ReturnsNull(
        string[] taskIds,
        string currentTask
    )
    {
        DataType dataType = new() { Id = "model", TaskIds = taskIds?.ToList() };

        Assert.Null(dataType.GetTaskBindingConflict(CreateInstance(currentTask), isDelete: false));
    }

    [Theory]
    [InlineData(
        new[] { "Task_2", "Task_3" },
        "Task_1",
        "Data element of type model can only be modified in Task_2, Task_3 (current task Task_1)"
    )]
    [InlineData(
        new[] { "Task_2" },
        null,
        "Data element of type model can only be modified in Task_2 (no current task)"
    )]
    public void GetTaskBindingConflict_OutsideItsTasks_NamesDataTypeTasksAndCurrentTask(
        string[] taskIds,
        string currentTask,
        string expected
    )
    {
        DataType dataType = new() { Id = "model", TaskIds = [.. taskIds] };

        JsonResult conflict = dataType.GetTaskBindingConflict(
            CreateInstance(currentTask),
            isDelete: false
        );

        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal("application/problem+json", conflict.ContentType);
        ProblemDetails problem = Assert.IsType<ProblemDetails>(conflict.Value);
        Assert.Equal("task_binding_conflict", problem.Type);
        Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
        Assert.Equal(expected, problem.Detail);
    }

    [Fact]
    public void GetTaskBindingConflict_DeleteOfAutoDeleteOnProcessEndDataAfterProcessEnd_ReturnsNull()
    {
        DataType dataType = CreateAutoDeleteOnProcessEndDataType();

        Assert.Null(
            dataType.GetTaskBindingConflict(
                CreateInstance(currentTask: null, ended: true),
                isDelete: true
            )
        );
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void GetTaskBindingConflict_AutoDeleteOnProcessEndExemptsOnlyDeletesAfterProcessEnd(
        bool isDelete,
        bool autoDeleteOnProcessEnd,
        bool ended
    )
    {
        DataType dataType = CreateAutoDeleteOnProcessEndDataType();
        dataType.AppLogic.AutoDeleteOnProcessEnd = autoDeleteOnProcessEnd;

        Assert.NotNull(
            dataType.GetTaskBindingConflict(CreateInstance(currentTask: null, ended), isDelete)
        );
    }

    [Fact]
    public void GetTaskBindingConflict_IgnoresTaskId()
    {
#pragma warning disable CS0618 // Type or member is obsolete
        DataType dataType = new() { Id = "model", TaskId = "Task_2" };
#pragma warning restore CS0618 // Type or member is obsolete

        Assert.Null(dataType.GetTaskBindingConflict(CreateInstance("Task_1"), isDelete: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuthorizeReadOrWrite_CalledByTheOrgThatOwnsTheApp_AllowsWithoutAskingThePdp(
        bool write
    )
    {
        Mock<IPDP> pdp = new Mock<IPDP>().SetupPermit(false);
        DefaultHttpContext httpContext = new() { User = CreateOrgPrincipal(AppOrg) };

        ProblemDetails problem = await AuthorizeReadOrWrite(pdp, httpContext, write);

        Assert.Null(problem);
        pdp.VerifyNotAsked();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AuthorizeReadOrWrite_CalledByAnotherOrgOrAUser_AsksThePdpForTheAction(
        bool write,
        bool callerIsUser
    )
    {
        Mock<IPDP> pdp = new Mock<IPDP>().SetupPermit(false);
        DefaultHttpContext httpContext = new()
        {
            User = callerIsUser
                ? PrincipalUtil.GetPrincipal(1337, InstanceOwnerPartyId)
                : CreateOrgPrincipal("other-org"),
        };

        ProblemDetails problem = await AuthorizeReadOrWrite(pdp, httpContext, write);

        Assert.Equal(StatusCodes.Status403Forbidden, problem?.Status);
        pdp.VerifyAsked(RequiredAction, Times.Once());
    }

    private static Task<ProblemDetails> AuthorizeReadOrWrite(
        Mock<IPDP> pdp,
        HttpContext httpContext,
        bool write
    )
    {
        IAuthorization authorization = AuthorizationServiceFactory.Create(
            pdp,
            new Mock<IInstanceRepository>(),
            httpContext
        );
        InstanceInternal instance = new()
        {
            Id = Guid.NewGuid(),
            Org = AppOrg,
            AppId = $"{AppOrg}/test-app",
            InstanceOwner = new InstanceOwner { PartyId = $"{InstanceOwnerPartyId}" },
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1" },
            },
        };

        return write
            ? new DataType { Id = "model", ActionRequiredToWrite = RequiredAction }.AuthorizeWrite(
                authorization,
                instance
            )
            : new DataType { Id = "model", ActionRequiredToRead = RequiredAction }.AuthorizeRead(
                authorization,
                instance
            );
    }

    private static ClaimsPrincipal CreateOrgPrincipal(string org) =>
        new(new ClaimsIdentity([new Claim(AltinnCoreClaimTypes.Org, org)], "test"));

    private static DataType CreateAutoDeleteOnProcessEndDataType() =>
        new()
        {
            Id = "model",
            TaskIds = ["Task_2"],
            AppLogic = new ApplicationLogic { AutoDeleteOnProcessEnd = true },
        };

    private static InstanceInternal CreateInstance(string currentTask, bool ended = false) =>
        new()
        {
            Process = new ProcessState
            {
                CurrentTask = currentTask is null
                    ? null
                    : new ProcessElementInfo { ElementId = currentTask },
                Ended = ended ? DateTime.UtcNow : null,
            },
        };
}
