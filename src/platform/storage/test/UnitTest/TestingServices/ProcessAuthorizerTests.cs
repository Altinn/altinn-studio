using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.UnitTest.Mocks;
using AltinnCore.Authentication.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.TestingServices;

public class ProcessAuthorizerTests
{
    private const string AppOrg = "ttd";

    private readonly Mock<IPDP> _pdp = new();
    private readonly DefaultHttpContext _httpContext = new();

    // The PDP's decision per action and task. Every other question is denied.
    private readonly Dictionary<(string Action, string? Task), string> _decisions = [];

    public ProcessAuthorizerTests()
    {
        _pdp.SetupDecisions(question =>
            _decisions.GetValueOrDefault((question.Action, question.Task), PdpMockExtensions.Deny)
        );
    }

    private ProcessAuthorizer CreateSut() =>
        new(
            AuthorizationServiceFactory.Create(_pdp, new Mock<IInstanceRepository>(), _httpContext),
            new ClaimsPrincipalProvider(new HttpContextAccessor { HttpContext = _httpContext })
        );

    private static InstanceInternal CreateInstance(
        string taskId = "Task_1",
        string altinnTaskType = "data"
    ) =>
        CreateInstance(
            new ProcessState
            {
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = taskId,
                    AltinnTaskType = altinnTaskType,
                },
            }
        );

    private static InstanceInternal CreateInstance(ProcessState? process) =>
        new()
        {
            Id = Guid.NewGuid(),
            Org = AppOrg,
            AppId = $"{AppOrg}/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = process,
        };

    private void SetupCallerOrg(string org) =>
        _httpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(AltinnCoreClaimTypes.Org, org)])
        );

    private void VerifyPdpNeverAsked() => _pdp.VerifyNotAsked();

    private void SetupAuthorizeAction(string action, string? taskId, bool returns) =>
        _decisions[(action, taskId)] = returns ? PdpMockExtensions.Permit : PdpMockExtensions.Deny;

    #region AuthorizeProcessNext

    [Theory]
    [InlineData("data", "write")]
    [InlineData("signing", "sign")]
    [InlineData("signing", "write")]
    [InlineData("confirmation", "confirm")]
    [InlineData("payment", "pay")]
    [InlineData("payment", "write")]
    public async Task AuthorizeProcessNext_UserHasAllowedAction_ReturnsTrue(
        string taskType,
        string authorizedAction
    )
    {
        var instance = CreateInstance(altinnTaskType: taskType);
        SetupAuthorizeAction(authorizedAction, "Task_1", true);

        var result = await CreateSut().AuthorizeProcessNext(instance, new ProcessState());

        Assert.Null(result);
    }

    // On a signing task, sign is tried before write. One permitted action is enough, and 503 wins over
    // 403 when none is permitted, because the unavailable decision might have been a permit.
    [Theory]
    [InlineData(StatusCodes.Status503ServiceUnavailable, null, null)]
    [InlineData(StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable, 503)]
    [InlineData(StatusCodes.Status503ServiceUnavailable, StatusCodes.Status403Forbidden, 503)]
    [InlineData(StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden, 403)]
    public async Task AuthorizeProcessNext_SigningTask_CombinesUnavailableAndForbidden(
        int? signStatus,
        int? writeStatus,
        int? expectedStatus
    )
    {
        var instance = CreateInstance(altinnTaskType: "signing");
        SetupActionProblem("sign", signStatus);
        SetupActionProblem("write", writeStatus);

        var result = await CreateSut().AuthorizeProcessNext(instance, new ProcessState());

        if (expectedStatus is null)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.Equal(expectedStatus, result?.Status);
        }
    }

    private void SetupActionProblem(string action, int? status) =>
        _decisions[(action, "Task_1")] = status switch
        {
            null => PdpMockExtensions.Permit,
            StatusCodes.Status503ServiceUnavailable => PdpMockExtensions.Indeterminate,
            _ => PdpMockExtensions.Deny,
        };

    [Theory]
    [InlineData("data")]
    [InlineData("signing")]
    [InlineData("confirmation")]
    [InlineData("payment")]
    public async Task AuthorizeProcessNext_UserLacksAllActions_ReturnsFalse(string taskType)
    {
        var instance = CreateInstance(altinnTaskType: taskType);

        var result = await CreateSut().AuthorizeProcessNext(instance, new ProcessState());

        Assert.Equal(StatusCodes.Status403Forbidden, (result)?.Status);
    }

    [Fact]
    public async Task AuthorizeProcessNext_NoCurrentTask_ReturnsFalse()
    {
        // Unlike a lock, process next without a current task is refused even with write access.
        var instance = CreateInstance(new ProcessState { CurrentTask = null });
        SetupAuthorizeAction("write", null, true);
        SetupAuthorizeAction("reject", null, true);

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeProcessNext(instance, new ProcessState()))?.Status
        );
        VerifyPdpNeverAsked();
    }

    [Fact]
    public async Task AuthorizeProcessNext_NullProcess_ReturnsFalse()
    {
        // Unlike a lock, process next without a current task is refused even with write access.
        var instance = CreateInstance(process: null);
        SetupAuthorizeAction("write", null, true);
        SetupAuthorizeAction("reject", null, true);

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeProcessNext(instance, new ProcessState()))?.Status
        );
        VerifyPdpNeverAsked();
    }

    [Fact]
    public async Task AuthorizeProcessNext_AbandonFlow_OnlyChecksReject()
    {
        var instance = CreateInstance(altinnTaskType: "data");
        var nextState = new ProcessState
        {
            CurrentTask = new ProcessElementInfo { FlowType = "AbandonCurrentMoveToNext" },
        };
        SetupAuthorizeAction("reject", "Task_1", true);

        Assert.Null(await CreateSut().AuthorizeProcessNext(instance, nextState));
        _pdp.VerifyAsked(AuthorizationActions.Write, Times.Never());
    }

    [Fact]
    public async Task AuthorizeProcessNext_NonStandardFlowType_UsesNextProcessStateTaskType()
    {
        var instance = CreateInstance(taskId: "Task_1", altinnTaskType: "data");
        var nextState = new ProcessState
        {
            CurrentTask = new ProcessElementInfo
            {
                ElementId = "Task_2",
                AltinnTaskType = "signing",
                FlowType = "SomeGatewayFlow",
            },
        };
        SetupAuthorizeAction("sign", "Task_2", true);

        Assert.Null(await CreateSut().AuthorizeProcessNext(instance, nextState));
    }

    [Fact]
    public async Task AuthorizeProcessNext_CompleteCurrentMoveToNext_UsesCurrentInstanceTask()
    {
        var instance = CreateInstance(taskId: "Task_1", altinnTaskType: "signing");
        var nextState = new ProcessState
        {
            CurrentTask = new ProcessElementInfo
            {
                ElementId = "Task_2",
                AltinnTaskType = "data",
                FlowType = "CompleteCurrentMoveToNext",
            },
        };
        SetupAuthorizeAction("sign", "Task_1", true);

        Assert.Null(await CreateSut().AuthorizeProcessNext(instance, nextState));
    }

    [Theory]
    [InlineData("confirmation")]
    [InlineData("customServiceTask")]
    public async Task AuthorizeProcessNext_UserHasWrite_ReturnsFalse(string taskType)
    {
        var instance = CreateInstance(altinnTaskType: taskType);
        SetupAuthorizeAction("write", "Task_1", true);

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeProcessNext(instance, new ProcessState()))?.Status
        );
    }

    #endregion

    #region App

    [Theory]
    [InlineData("data")]
    [InlineData("confirmation")]
    [InlineData("customServiceTask")]
    public async Task AuthorizeProcessNext_App_ReturnsTrueWithoutAskingThePdp(string taskType)
    {
        var instance = CreateInstance(altinnTaskType: taskType);
        SetupCallerOrg(AppOrg);

        Assert.Null(await CreateSut().AuthorizeProcessNext(instance, new ProcessState()));
        VerifyPdpNeverAsked();
    }

    [Fact]
    public async Task AuthorizeProcessNext_AppAbandonFlow_ReturnsTrueWithoutAskingThePdp()
    {
        var instance = CreateInstance(altinnTaskType: "data");
        var nextState = new ProcessState
        {
            CurrentTask = new ProcessElementInfo { FlowType = "AbandonCurrentMoveToNext" },
        };
        SetupCallerOrg(AppOrg);

        Assert.Null(await CreateSut().AuthorizeProcessNext(instance, nextState));
        VerifyPdpNeverAsked();
    }

    [Fact]
    public async Task AuthorizeProcessNext_AppNoCurrentTask_ReturnsTrueWithoutAskingThePdp()
    {
        var instance = CreateInstance(new ProcessState { CurrentTask = null });
        SetupCallerOrg(AppOrg);

        Assert.Null(await CreateSut().AuthorizeProcessNext(instance, new ProcessState()));
        VerifyPdpNeverAsked();
    }

    [Theory]
    [InlineData("confirmation")]
    [InlineData("customServiceTask")]
    [InlineData(null)]
    public async Task AuthorizeLockAndUpdate_App_ReturnsTrueWithoutAskingThePdp(string? taskType)
    {
        var instance = taskType is null
            ? CreateInstance(new ProcessState { CurrentTask = null })
            : CreateInstance(altinnTaskType: taskType);
        SetupCallerOrg(AppOrg);
        var sut = CreateSut();

        Assert.Null(await sut.AuthorizeInstanceLock(instance));
        Assert.Null(await sut.AuthorizeDataElementLock(instance));
        Assert.Null(await sut.AuthorizePresentationTextsUpdate(instance));
        Assert.Null(await sut.AuthorizeDataValuesUpdate(instance));
        VerifyPdpNeverAsked();
    }

    [Fact]
    public async Task AllChecks_OtherOrgWithWrite_AreAskedOfThePdp()
    {
        var instance = CreateInstance(altinnTaskType: "data");
        SetupCallerOrg("other-org");
        SetupAuthorizeAction("write", "Task_1", true);
        var sut = CreateSut();

        Assert.Null(await sut.AuthorizeProcessNext(instance, new ProcessState()));
        Assert.Null(await sut.AuthorizeInstanceLock(instance));
        Assert.Null(await sut.AuthorizeDataElementLock(instance));
        Assert.Null(await sut.AuthorizePresentationTextsUpdate(instance));
        Assert.Null(await sut.AuthorizeDataValuesUpdate(instance));
        _pdp.VerifyAsked("write", Times.Exactly(5));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("confirmation")]
    [InlineData("customServiceTask")]
    public async Task AllChecks_OtherOrgWithoutGrants_ReturnFalse(string taskType)
    {
        var instance = CreateInstance(altinnTaskType: taskType);
        SetupCallerOrg("other-org");
        var sut = CreateSut();

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await sut.AuthorizeProcessNext(instance, new ProcessState()))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await sut.AuthorizeInstanceLock(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await sut.AuthorizeDataElementLock(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await sut.AuthorizePresentationTextsUpdate(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await sut.AuthorizeDataValuesUpdate(instance))?.Status
        );
    }

    #endregion

    #region AuthorizeLock

    [Theory]
    [InlineData("data", "write")]
    [InlineData("data", "reject")]
    [InlineData("signing", "sign")]
    [InlineData("signing", "reject")]
    [InlineData("confirmation", "confirm")]
    [InlineData("confirmation", "reject")]
    public async Task AuthorizeLock_UserHasAllowedAction_ReturnsTrue(
        string taskType,
        string authorizedAction
    )
    {
        var instance = CreateInstance(altinnTaskType: taskType);
        SetupAuthorizeAction(authorizedAction, "Task_1", true);

        Assert.Null(await CreateSut().AuthorizeDataElementLock(instance));
        Assert.Null(await CreateSut().AuthorizeInstanceLock(instance));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("signing")]
    [InlineData("confirmation")]
    public async Task AuthorizeLock_UserLacksAllActions_ReturnsFalse(string taskType)
    {
        var instance = CreateInstance(altinnTaskType: taskType);

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeDataElementLock(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeInstanceLock(instance))?.Status
        );
    }

    [Fact]
    public async Task AuthorizeLock_NoCurrentTask_ReturnsFalse()
    {
        var instance = CreateInstance(new ProcessState { CurrentTask = null });

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeDataElementLock(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeInstanceLock(instance))?.Status
        );
    }

    [Fact]
    public async Task AuthorizeLock_NoCurrentTask_UserHasWriteAccess_ReturnsTrue()
    {
        var instance = CreateInstance(new ProcessState { CurrentTask = null });
        SetupAuthorizeAction("write", null, true);

        var sut = CreateSut();

        Assert.Null(await sut.AuthorizeInstanceLock(instance));
        Assert.Null(await sut.AuthorizeDataElementLock(instance));
    }

    [Fact]
    public async Task AuthorizeLock_NoProcess_ReturnsFalse()
    {
        var instance = CreateInstance(process: null);

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeDataElementLock(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeInstanceLock(instance))?.Status
        );
    }

    #endregion

    #region AuthorizePresentationTextsUpdate and AuthorizeDataValuesUpdate

    [Theory]
    [InlineData("data", "write")]
    [InlineData("data", "reject")]
    [InlineData("signing", "sign")]
    [InlineData("signing", "reject")]
    [InlineData("confirmation", "confirm")]
    [InlineData("confirmation", "reject")]
    public async Task AuthorizeUpdate_UserHasAllowedAction_ReturnsTrue(
        string taskType,
        string authorizedAction
    )
    {
        var instance = CreateInstance(altinnTaskType: taskType);
        SetupAuthorizeAction(authorizedAction, "Task_1", true);

        Assert.Null(await CreateSut().AuthorizePresentationTextsUpdate(instance));
        Assert.Null(await CreateSut().AuthorizeDataValuesUpdate(instance));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("signing")]
    [InlineData("confirmation")]
    public async Task AuthorizeUpdate_UserLacksAllActions_ReturnsFalse(string taskType)
    {
        var instance = CreateInstance(altinnTaskType: taskType);

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizePresentationTextsUpdate(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeDataValuesUpdate(instance))?.Status
        );
    }

    [Fact]
    public async Task AuthorizeUpdate_NoCurrentTask_ReturnsFalse()
    {
        var instance = CreateInstance(new ProcessState { CurrentTask = null });

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizePresentationTextsUpdate(instance))?.Status
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeDataValuesUpdate(instance))?.Status
        );
    }

    [Fact]
    public async Task AuthorizeDataValuesUpdate_SyncAdapterBypass_AuthorizesSyncAdapterWithoutPdp()
    {
        var instance = CreateInstance(new ProcessState { CurrentTask = null });
        _httpContext.User = AuthorizationServiceFactory.CreateSyncAdapterUser();

        Assert.Null(await CreateSut().AuthorizeDataValuesUpdate(instance, syncAdapterBypass: true));
        VerifyPdpNeverAsked();
    }

    [Fact]
    public async Task AuthorizeDataValuesUpdate_NoSyncAdapterBypass_PdpDecidesForSyncAdapter()
    {
        var instance = CreateInstance(new ProcessState { CurrentTask = null });
        _httpContext.User = AuthorizationServiceFactory.CreateSyncAdapterUser();

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizeDataValuesUpdate(instance))?.Status
        );
        _pdp.VerifyAsked("write", Times.Once());
    }

    [Fact]
    public async Task AuthorizePresentationTextsUpdate_SyncAdapterScope_ReturnsFalse()
    {
        var instance = CreateInstance(new ProcessState { CurrentTask = null });
        _httpContext.User = AuthorizationServiceFactory.CreateSyncAdapterUser();

        Assert.Equal(
            StatusCodes.Status403Forbidden,
            (await CreateSut().AuthorizePresentationTextsUpdate(instance))?.Status
        );
    }

    #endregion
}
