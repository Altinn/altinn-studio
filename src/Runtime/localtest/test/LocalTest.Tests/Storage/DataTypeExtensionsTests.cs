using System.Security.Claims;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Interface.Models;
using AltinnCore.Authentication.Constants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace LocalTest.Tests.Storage;

public class DataTypeExtensionsTests
{
    private const string AppOrg = "ttd";
    private const int InstanceOwnerPartyId = 1337;
    private const string RequiredAction = "read-sensitive";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanReadOrWrite_CalledByTheOrgThatOwnsTheApp_AllowsWithoutAskingThePdp(
        bool write
    )
    {
        var pdp = new Mock<IPDP>(MockBehavior.Strict);

        bool allowed = await CanReadOrWrite(pdp, CreateOrgPrincipal(AppOrg), write);

        Assert.True(allowed);
        pdp.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CanReadOrWrite_CalledByAnotherOrgOrAUser_AsksThePdpForTheAction(
        bool write,
        bool callerIsUser
    )
    {
        var pdp = new Mock<IPDP>();
        XacmlJsonRequestRoot? asked = null;
        pdp.Setup(p =>
                p.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback((XacmlJsonRequestRoot request, CancellationToken _) => asked = request)
            .ReturnsAsync(
                new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = "Deny" }] }
            );
        ClaimsPrincipal caller = callerIsUser
            ? CreateUserPrincipal()
            : CreateOrgPrincipal("other-org");

        bool allowed = await CanReadOrWrite(pdp, caller, write);

        Assert.False(allowed);
        pdp.Verify(
            p =>
                p.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        Assert.Contains(asked!.Request.Action.SelectMany(action => action.Attribute), attribute =>
            attribute.Value == RequiredAction
        );
    }

    private static Task<bool> CanReadOrWrite(Mock<IPDP> pdp, ClaimsPrincipal caller, bool write)
    {
        IAuthorization authorization = new AuthorizationService(
            pdp.Object,
            Mock.Of<IClaimsPrincipalProvider>(provider => provider.GetUser() == caller),
            NullLogger<AuthorizationService>.Instance
        );
        Instance instance = new()
        {
            Id = $"{InstanceOwnerPartyId}/{Guid.NewGuid()}",
            Org = AppOrg,
            AppId = $"{AppOrg}/test-app",
            InstanceOwner = new InstanceOwner { PartyId = $"{InstanceOwnerPartyId}" },
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = "Task_1" },
            },
        };

        return write
            ? new DataType { Id = "model", ActionRequiredToWrite = RequiredAction }.CanWrite(
                authorization,
                instance,
                CancellationToken.None
            )
            : new DataType { Id = "model", ActionRequiredToRead = RequiredAction }.CanRead(
                authorization,
                instance,
                CancellationToken.None
            );
    }

    private static ClaimsPrincipal CreateOrgPrincipal(string org) =>
        new(new ClaimsIdentity([new Claim(AltinnCoreClaimTypes.Org, org)], "test"));

    private static ClaimsPrincipal CreateUserPrincipal() =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(AltinnCoreClaimTypes.UserId, "1337"),
                    new Claim(AltinnCoreClaimTypes.PartyID, $"{InstanceOwnerPartyId}"),
                ],
                "test"
            )
        );
}
